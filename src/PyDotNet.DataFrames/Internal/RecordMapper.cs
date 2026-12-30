using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace PyDotNet.DataFrames.Internal;

/// <summary>
/// Materializes the rows of an Arrow stream as instances of a .NET type, for
/// <see cref="DataFrame.ToRecords{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// The plan, which column feeds which constructor parameter or property and how its values
/// convert, is built once from the schema, so a type mismatch fails before any data is read.
/// Each batch is then read a column at a time through the typed <see cref="RecordBatch"/>
/// readers, without boxing.
/// </para>
/// <para>
/// Constructing the objects uses reflection, and boxes each value on its way into a
/// constructor argument or property setter. The members are reached through
/// <see cref="DynamicallyAccessedMembersAttribute"/>-annotated generics, and nothing here
/// generates code at run time, so it stays trim- and AOT-safe. A source generator can replace
/// the reflection step later without changing the reading side.
/// </para>
/// </remarks>
internal static class RecordMapper
{
    internal const DynamicallyAccessedMemberTypes Members =
        DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicProperties;

    internal static List<T> Read<[DynamicallyAccessedMembers(Members)] T>(ArrowBatchReader reader)
    {
        var plan = Plan.Create(typeof(T), reader.Schema);
        var records = new List<T>();
        var rowsBefore = 0L;

        foreach (var batch in reader)
        {
            var rows = checked((int)batch.RowCount);
            var columns = new Func<int, object?>[plan.Bindings.Length];
            for (var c = 0; c < columns.Length; c++)
            {
                columns[c] = plan.Bindings[c].Read(batch);
            }

            var arguments = new object?[plan.ConstructorBindings];
            for (var row = 0; row < rows; row++)
            {
                for (var c = 0; c < plan.ConstructorBindings; c++)
                {
                    arguments[c] = plan.Bindings[c].Value(columns[c], row, rowsBefore);
                }

                var record = plan.Constructor is { } constructor
                    ? constructor.Invoke(arguments)
                    : Activator.CreateInstance<T>()!;

                for (var c = plan.ConstructorBindings; c < columns.Length; c++)
                {
                    var binding = plan.Bindings[c];
                    binding.Property!.SetValue(record, binding.Value(columns[c], row, rowsBefore));
                }

                records.Add((T)record);
            }

            rowsBefore += rows;
        }

        return records;
    }

    /// <summary>Which column feeds which member, constructor parameters first.</summary>
    private sealed class Plan
    {
        private Plan(ConstructorInfo? constructor, Binding[] bindings, int constructorBindings)
        {
            Constructor = constructor;
            Bindings = bindings;
            ConstructorBindings = constructorBindings;
        }

        /// <summary>The constructor to call, or null for a struct's default one.</summary>
        internal ConstructorInfo? Constructor { get; }

        internal Binding[] Bindings { get; }

        internal int ConstructorBindings { get; }

        internal static Plan Create(
            [DynamicallyAccessedMembers(Members)] Type type,
            IReadOnlyList<ColumnInfo> schema)
        {
            var constructor = ChooseConstructor(type, schema);
            var bindings = new List<Binding>();
            var bound = new HashSet<string>(StringComparer.Ordinal);

            foreach (var parameter in constructor?.GetParameters() ?? [])
            {
                var column = Match(schema, parameter.Name!)!.Value;
                bindings.Add(Binding.For(type, column, parameter.Name!, parameter.ParameterType, property: null));
                bound.Add(Normalize(parameter.Name!));
            }

            var constructorBindings = bindings.Count;

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (property.GetSetMethod() is null
                    || property.GetIndexParameters().Length > 0
                    || bound.Contains(Normalize(property.Name)))
                {
                    continue;
                }

                if (Match(schema, property.Name) is { } column)
                {
                    bindings.Add(Binding.For(type, column, property.Name, property.PropertyType, property));
                }
            }

            if (bindings.Count == 0 && schema.Count > 0)
            {
                throw new InvalidOperationException(
                    $"No column matches a constructor parameter or settable property of {type.Name}. "
                    + $"Columns: {string.Join(", ", schema.Select(c => c.Name))}.");
            }

            return new Plan(constructor, [.. bindings], constructorBindings);
        }

        /// <summary>
        /// The public constructor with the most parameters that all match a column. A struct
        /// with none that match uses its default constructor (null here).
        /// </summary>
        private static ConstructorInfo? ChooseConstructor(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type,
            IReadOnlyList<ColumnInfo> schema)
        {
            var constructors = type.GetConstructors()
                .OrderByDescending(c => c.GetParameters().Length)
                .ToArray();

            foreach (var constructor in constructors)
            {
                if (constructor.GetParameters().All(p => p.Name is { } name && Match(schema, name) is not null))
                {
                    return constructor;
                }
            }

            if (type.IsValueType)
            {
                return null;
            }

            var closest = constructors.FirstOrDefault();
            var missing = closest is null
                ? "it has no public constructor"
                : "no column matches "
                    + string.Join(", ", closest.GetParameters()
                        .Where(p => p.Name is null || Match(schema, p.Name) is null)
                        .Select(p => $"'{p.Name}'"));

            throw new InvalidOperationException(
                $"Can't construct {type.Name} from the columns {string.Join(", ", schema.Select(c => c.Name))}: "
                + $"{missing}.");
        }
    }

    /// <summary>
    /// The column whose name equals <paramref name="member"/>, or failing that the single one
    /// that matches it ignoring case and underscores (<c>first_name</c> for <c>FirstName</c>).
    /// </summary>
    private static ColumnInfo? Match(IReadOnlyList<ColumnInfo> schema, string member)
    {
        foreach (var column in schema)
        {
            if (string.Equals(column.Name, member, StringComparison.Ordinal))
            {
                return column;
            }
        }

        var key = Normalize(member);
        ColumnInfo? found = null;
        foreach (var column in schema)
        {
            if (Normalize(column.Name) == key)
            {
                if (found is not null)
                {
                    throw new InvalidOperationException(
                        $"Both '{found.Value.Name}' and '{column.Name}' match '{member}'. Rename one, or "
                        + "select the columns you need first.");
                }

                found = column;
            }
        }

        return found;
    }

    private static string Normalize(string name) =>
        name.Replace("_", string.Empty, StringComparison.Ordinal).ToUpperInvariant();

    /// <summary>One column feeding one constructor parameter or property.</summary>
    private sealed class Binding
    {
        private readonly Type _record;
        private readonly string _member;
        private readonly Type _type;
        private readonly bool _allowsNull;
        private readonly string _column;

        private Binding(Type record, string column, string member, Type type, PropertyInfo? property, Func<RecordBatch, Func<int, object?>> read)
        {
            _record = record;
            _column = column;
            _member = member;
            _type = type;
            _allowsNull = !type.IsValueType || Nullable.GetUnderlyingType(type) is not null;
            Property = property;
            Read = read;
        }

        internal PropertyInfo? Property { get; }

        /// <summary>Reads this binding's column from a batch, as a row-indexed accessor.</summary>
        internal Func<RecordBatch, Func<int, object?>> Read { get; }

        internal static Binding For(Type record, ColumnInfo column, string member, Type type, PropertyInfo? property)
        {
            var target = Nullable.GetUnderlyingType(type) ?? type;
            var read = Readers.For(column, target)
                ?? throw new InvalidOperationException(
                    $"Column '{column.Name}' ({Describe(column)}) can't be read into {record.Name}.{member}, "
                    + $"which is {type.Name}.");
            return new Binding(record, column.Name, member, type, property, read);
        }

        internal object? Value(Func<int, object?> column, int row, long rowsBefore)
        {
            object? value;
            try
            {
                value = column(row);
            }
            catch (OverflowException ex)
            {
                throw new OverflowException(
                    $"Row {rowsBefore + row} of column '{_column}' doesn't fit {_record.Name}.{_member}, "
                    + $"which is {_type.Name}.",
                    ex);
            }

            if (value is null && !_allowsNull)
            {
                throw new InvalidOperationException(
                    $"Row {rowsBefore + row} of column '{_column}' is null, but {_record.Name}.{_member} "
                    + $"is {_type.Name}, which can't hold it. Make it {_type.Name}?.");
            }

            return value;
        }

        private static string Describe(ColumnInfo column) =>
            column.DType == ColumnDType.Dictionary ? $"Dictionary of {column.ValueType}" : column.DType.ToString();
    }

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
