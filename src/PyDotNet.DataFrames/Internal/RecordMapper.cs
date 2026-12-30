using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

using PyDotNet.DataFrames.Materialization;

namespace PyDotNet.DataFrames.Internal;

/// <summary>
/// Materializes the rows of an Arrow stream as instances of a .NET type through reflection,
/// for <see cref="DataFrame.ToRecords{T}"/> when the type has no generated materializer.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="RecordPlan"/>, which column feeds which constructor parameter or property,
/// is built once from the schema, so a type mismatch fails before any data is read. Each
/// batch is then read a column at a time through the typed <see cref="RecordBatch"/>
/// readers, without boxing.
/// </para>
/// <para>
/// Constructing the objects uses reflection, and boxes each value on its way into a
/// constructor argument or property setter. The members are reached through
/// <see cref="DynamicallyAccessedMembersAttribute"/>-annotated generics, and nothing here
/// generates code at run time, so it stays trim- and AOT-safe. A type marked
/// <see cref="DataFrameRecordAttribute"/> skips all of this for generated code.
/// </para>
/// </remarks>
internal static class RecordMapper
{
    internal const DynamicallyAccessedMemberTypes Members =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties;

    internal static List<T> Read<[DynamicallyAccessedMembers(Members)] T>(ArrowBatchReader reader)
    {
        var (shape, constructors, properties) = Describe(typeof(T));
        var plan = RecordPlan.Create(shape, reader.Schema);
        var constructor = plan.Constructor < 0 ? null : constructors[plan.Constructor];
        var parameterCount = constructor?.GetParameters().Length ?? 0;

        var bound = plan.Bound;
        var readers = new Func<RecordBatch, Func<int, object?>>[bound.Length];
        var allowsNull = new bool[bound.Length];
        for (var c = 0; c < bound.Length; c++)
        {
            var type = shape.Members[bound[c]].Type;
            var target = Nullable.GetUnderlyingType(type) ?? type;
            readers[c] = Readers.For(plan.Columns[bound[c]]!.Value, target)!;
            allowsNull[c] = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
        }

        var records = new List<T>();
        var rowsBefore = 0L;

        foreach (var batch in reader)
        {
            var rows = checked((int)batch.RowCount);
            var columns = new Func<int, object?>[bound.Length];
            for (var c = 0; c < columns.Length; c++)
            {
                columns[c] = readers[c](batch);
            }

            var arguments = new object?[parameterCount];
            for (var row = 0; row < rows; row++)
            {
                for (var c = 0; c < parameterCount; c++)
                {
                    arguments[c] = Value(c, row);
                }

                var record = constructor is not null
                    ? constructor.Invoke(arguments)
                    : Activator.CreateInstance<T>()!;

                for (var c = parameterCount; c < columns.Length; c++)
                {
                    properties[bound[c]]!.SetValue(record, Value(c, row));
                }

                records.Add((T)record);
            }

            rowsBefore += rows;

            object? Value(int c, int row)
            {
                object? value;
                try
                {
                    value = columns[c](row);
                }
                catch (OverflowException ex)
                {
                    throw plan.OverflowError(bound[c], rowsBefore + row, ex);
                }

                return value is null && !allowsNull[c] ? throw plan.NullError(bound[c], rowsBefore + row) : value;
            }
        }

        return records;
    }

    /// <summary>
    /// The type's public constructors and settable properties, as a <see cref="RecordShape"/>,
    /// with the reflection members behind it: the constructors by index, and each property by
    /// its member index. The generator describes a <see cref="DataFrameRecordAttribute"/> type
    /// the same way.
    /// </summary>
    private static (RecordShape Shape, ConstructorInfo[] Constructors, PropertyInfo?[] Properties) Describe(
        [DynamicallyAccessedMembers(Members)] Type type)
    {
        var constructors = type.GetConstructors()
            .Where(c => c.GetParameters().All(p => Usable(p.ParameterType)))
            .ToArray();

        var members = new List<RecordMember>();
        var properties = new List<PropertyInfo?>();
        for (var k = 0; k < constructors.Length; k++)
        {
            foreach (var parameter in constructors[k].GetParameters())
            {
                members.Add(new RecordMember(parameter.Name ?? string.Empty, parameter.ParameterType, k));
                properties.Add(null);
            }
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(p => Depth(type, p.DeclaringType)))
        {
            if (property.GetSetMethod() is not null
                && property.GetIndexParameters().Length == 0
                && Usable(property.PropertyType)
                && seen.Add(property.Name))
            {
                members.Add(new RecordMember(property.Name, property.PropertyType, -1));
                properties.Add(property);
            }
        }

        return (new RecordShape(type, constructors.Length, members), constructors, [.. properties]);
    }

    /// <summary>How many base types up <paramref name="declaring"/> is, so a hiding property wins.</summary>
    private static int Depth(Type type, Type? declaring)
    {
        var depth = 0;
        for (var t = type; t is not null && t != declaring; t = t.BaseType)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>Whether a member of this type can be filled at all: not by-reference, a pointer or a ref struct.</summary>
    private static bool Usable(Type type) => !type.IsByRef && !type.IsPointer && !type.IsByRefLike;

    /// <summary>Whether a column of this type reads into <paramref name="target"/> (nullable unwrapped).</summary>
    internal static bool CanRead(ColumnInfo column, Type target) => Readers.For(column, target) is not null;

    /// <summary>
    /// The conversions from a column's Arrow type to a member's .NET type. Null when the pair
    /// isn't supported. Every generic instantiation here is written out, so none is made at
    /// run time.
    /// </summary>
    private static class Readers
    {
        internal static Func<RecordBatch, Func<int, object?>>? For(ColumnInfo column, Type target)
        {
            var name = column.Name;

            if (target.IsEnum)
            {
                if (IsString(column))
                {
                    return batch => Strings(batch, name, s => Enum.Parse(target, s, ignoreCase: true));
                }

                return IsInteger(column.DType)
                    ? Integers(column.DType, name, typeof(long)) is { } longs
                        ? batch => Then(longs(batch), v => Enum.ToObject(target, (long)v))
                        : null
                    : null;
            }

            if (target == typeof(string))
            {
                return IsString(column) ? batch => Strings(batch, name, s => s) : null;
            }

            switch (column.DType)
            {
                case ColumnDType.Bool when target == typeof(bool):
                    return batch => Box(batch.GetNullableColumn<bool>(name));

                case ColumnDType.Timestamp when target == typeof(DateTime):
                    return batch => Box(batch.GetNullableColumn<DateTime>(name));

                case ColumnDType.Timestamp when target == typeof(DateTimeOffset) && column.TimeZone is not null:
                    return batch => Map(batch.GetNullableColumn<DateTime>(name), v => new DateTimeOffset(v));

                case ColumnDType.Date when target == typeof(DateOnly):
                    return batch => Box(batch.GetNullableColumn<DateOnly>(name));

                case ColumnDType.Date when target == typeof(DateTime):
                    return batch => Map(batch.GetNullableColumn<DateOnly>(name), v => v.ToDateTime(TimeOnly.MinValue));

                case ColumnDType.Time when target == typeof(TimeOnly):
                    return batch => Box(batch.GetNullableColumn<TimeOnly>(name));

                case ColumnDType.Time when target == typeof(TimeSpan):
                    return batch => Map(batch.GetNullableColumn<TimeOnly>(name), v => v.ToTimeSpan());

                case ColumnDType.Duration when target == typeof(TimeSpan):
                    return batch => Box(batch.GetNullableColumn<TimeSpan>(name));
            }

            if (IsInteger(column.DType))
            {
                return Integers(column.DType, name, target);
            }

            if (column.DType is ColumnDType.Float32 or ColumnDType.Float64
                && (target == typeof(float) || target == typeof(double) || target == typeof(decimal)))
            {
                return column.DType == ColumnDType.Float32
                    ? batch => Numbers<float>(batch.GetNullableColumn<float>(name), target)
                    : batch => Numbers<double>(batch.GetNullableColumn<double>(name), target);
            }

            return null;
        }

        private static bool IsString(ColumnInfo column) =>
            column.DType is ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView
            || (column.DType == ColumnDType.Dictionary
                && column.ValueType is ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView);

        private static bool IsInteger(ColumnDType dtype) => dtype
            is ColumnDType.Int8 or ColumnDType.Int16 or ColumnDType.Int32 or ColumnDType.Int64
            or ColumnDType.UInt8 or ColumnDType.UInt16 or ColumnDType.UInt32 or ColumnDType.UInt64;

        // An integer column reads into any numeric member, checked: a value that doesn't fit
        // throws. A float column doesn't read into an integer member, which would truncate.
        private static Func<RecordBatch, Func<int, object?>>? Integers(ColumnDType dtype, string name, Type target)
        {
            if (!IsNumeric(target))
            {
                return null;
            }

            return dtype switch
            {
                ColumnDType.Int8 => batch => Numbers<sbyte>(batch.GetNullableColumn<sbyte>(name), target),
                ColumnDType.Int16 => batch => Numbers<short>(batch.GetNullableColumn<short>(name), target),
                ColumnDType.Int32 => batch => Numbers<int>(batch.GetNullableColumn<int>(name), target),
                ColumnDType.Int64 => batch => Numbers<long>(batch.GetNullableColumn<long>(name), target),
                ColumnDType.UInt8 => batch => Numbers<byte>(batch.GetNullableColumn<byte>(name), target),
                ColumnDType.UInt16 => batch => Numbers<ushort>(batch.GetNullableColumn<ushort>(name), target),
                ColumnDType.UInt32 => batch => Numbers<uint>(batch.GetNullableColumn<uint>(name), target),
                ColumnDType.UInt64 => batch => Numbers<ulong>(batch.GetNullableColumn<ulong>(name), target),
                _ => null,
            };
        }

        private static bool IsNumeric(Type type) =>
            type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long)
            || type == typeof(byte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong)
            || type == typeof(float) || type == typeof(double) || type == typeof(decimal);

        private static Func<int, object?> Numbers<TSource>(TSource?[] values, Type target)
            where TSource : unmanaged, INumberBase<TSource>
        {
            if (target == typeof(sbyte)) { return Convert<TSource, sbyte>(values); }
            if (target == typeof(short)) { return Convert<TSource, short>(values); }
            if (target == typeof(int)) { return Convert<TSource, int>(values); }
            if (target == typeof(long)) { return Convert<TSource, long>(values); }
            if (target == typeof(byte)) { return Convert<TSource, byte>(values); }
            if (target == typeof(ushort)) { return Convert<TSource, ushort>(values); }
            if (target == typeof(uint)) { return Convert<TSource, uint>(values); }
            if (target == typeof(ulong)) { return Convert<TSource, ulong>(values); }
            if (target == typeof(float)) { return Convert<TSource, float>(values); }
            if (target == typeof(double)) { return Convert<TSource, double>(values); }
            return Convert<TSource, decimal>(values);
        }

        private static Func<int, object?> Convert<TSource, TTarget>(TSource?[] values)
            where TSource : unmanaged, INumberBase<TSource>
            where TTarget : INumberBase<TTarget> =>
            row => values[row] is { } value ? TTarget.CreateChecked(value) : null;

        private static Func<int, object?> Box<T>(T?[] values)
            where T : struct =>
            row => values[row];

        private static Func<int, object?> Map<TSource, TTarget>(TSource?[] values, Func<TSource, TTarget> convert)
            where TSource : struct =>
            row => values[row] is { } value ? convert(value) : null;

        private static Func<int, object?> Then(Func<int, object?> inner, Func<object, object> convert) =>
            row => inner(row) is { } value ? convert(value) : null;

        private static Func<int, object?> Strings(RecordBatch batch, string name, Func<string, object> convert)
        {
            var values = batch.GetNullableStringColumn(name);
            return row => values[row] is { } value ? convert(value) : null;
        }
    }
}
