using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;

using PyDotNet.DataFrames.Internal;

namespace PyDotNet.DataFrames.Materialization;

/// <summary>
/// One Arrow batch, with each bound member's column read into an array of the member's
/// type, for generated <see cref="DataFrameRecordMaterializer{T}"/>s. Members are
/// addressed by their index in <see cref="RecordShape.Members"/>.
/// </summary>
/// <remarks>
/// Each method returns <see langword="null"/> for a member no column feeds. The conversions,
/// and the errors for a null in a non-nullable member or a value that doesn't fit, are the
/// ones <see cref="DataFrame.ToRecords{T}"/> documents.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RecordBatchView
{
    private readonly RecordPlan _plan;
    private readonly RecordBatch _batch;
    private readonly long _rowsBefore;

    internal RecordBatchView(RecordPlan plan, RecordBatch batch, long rowsBefore)
    {
        _plan = plan;
        _batch = batch;
        _rowsBefore = rowsBefore;
        RowCount = checked((int)batch.RowCount);
    }

    /// <summary>The number of rows in the batch.</summary>
    public int RowCount { get; }

    /// <summary>The index of the constructor to call, or -1 for a struct's default value.</summary>
    public int Constructor => _plan.Constructor;

    /// <summary>A non-nullable value-type member's values. A null throws.</summary>
    /// <typeparam name="TValue">The member's type.</typeparam>
    /// <param name="member">The member's index.</param>
    /// <returns>The values, or <see langword="null"/> if no column feeds the member.</returns>
    public TValue[]? Values<TValue>(int member)
        where TValue : struct =>
        NullableValues<TValue>(member) is { } values ? NotNull(member, values) : null;

    /// <summary>A nullable value-type member's values.</summary>
    /// <typeparam name="TValue">The member's underlying type.</typeparam>
    /// <param name="member">The member's index.</param>
    /// <returns>The values, or <see langword="null"/> if no column feeds the member.</returns>
    public TValue?[]? NullableValues<TValue>(int member)
        where TValue : struct
    {
        if (_plan.Columns[member] is not { } column)
        {
            return null;
        }

        var t = typeof(TValue);
        var name = column.Name;

        if (t == typeof(bool)) { return As<bool, TValue>(_batch.GetNullableColumn<bool>(name)); }
        if (t == typeof(DateTime))
        {
            return column.DType == ColumnDType.Date
                ? As<DateTime, TValue>(Map(_batch.GetNullableColumn<DateOnly>(name), static d => d.ToDateTime(TimeOnly.MinValue)))
                : As<DateTime, TValue>(_batch.GetNullableColumn<DateTime>(name));
        }

        if (t == typeof(DateTimeOffset))
        {
            return As<DateTimeOffset, TValue>(Map(_batch.GetNullableColumn<DateTime>(name), static v => new DateTimeOffset(v)));
        }

        if (t == typeof(DateOnly)) { return As<DateOnly, TValue>(_batch.GetNullableColumn<DateOnly>(name)); }
        if (t == typeof(TimeOnly)) { return As<TimeOnly, TValue>(_batch.GetNullableColumn<TimeOnly>(name)); }
        if (t == typeof(TimeSpan))
        {
            return column.DType == ColumnDType.Time
                ? As<TimeSpan, TValue>(Map(_batch.GetNullableColumn<TimeOnly>(name), static v => v.ToTimeSpan()))
                : As<TimeSpan, TValue>(_batch.GetNullableColumn<TimeSpan>(name));
        }

        if (t == typeof(sbyte)) { return As<sbyte, TValue>(Numbers<sbyte>(member, column)); }
        if (t == typeof(short)) { return As<short, TValue>(Numbers<short>(member, column)); }
        if (t == typeof(int)) { return As<int, TValue>(Numbers<int>(member, column)); }
        if (t == typeof(long)) { return As<long, TValue>(Numbers<long>(member, column)); }
        if (t == typeof(byte)) { return As<byte, TValue>(Numbers<byte>(member, column)); }
        if (t == typeof(ushort)) { return As<ushort, TValue>(Numbers<ushort>(member, column)); }
        if (t == typeof(uint)) { return As<uint, TValue>(Numbers<uint>(member, column)); }
        if (t == typeof(ulong)) { return As<ulong, TValue>(Numbers<ulong>(member, column)); }
        if (t == typeof(float)) { return As<float, TValue>(Numbers<float>(member, column)); }
        if (t == typeof(double)) { return As<double, TValue>(Numbers<double>(member, column)); }
        if (t == typeof(decimal)) { return As<decimal, TValue>(Numbers<decimal>(member, column)); }

        throw Unsupported(member);
    }

    /// <summary>A non-nullable enum member's values, from names (ignoring case) or integers. A null throws.</summary>
    /// <typeparam name="TEnum">The member's type.</typeparam>
    /// <param name="member">The member's index.</param>
    /// <returns>The values, or <see langword="null"/> if no column feeds the member.</returns>
    public TEnum[]? EnumValues<TEnum>(int member)
        where TEnum : struct, Enum =>
        NullableEnumValues<TEnum>(member) is { } values ? NotNull(member, values) : null;

    /// <summary>A nullable enum member's values, from names (ignoring case) or integers.</summary>
    /// <typeparam name="TEnum">The member's underlying type.</typeparam>
    /// <param name="member">The member's index.</param>
    /// <returns>The values, or <see langword="null"/> if no column feeds the member.</returns>
    public TEnum?[]? NullableEnumValues<TEnum>(int member)
        where TEnum : struct, Enum
    {
        if (_plan.Columns[member] is not { } column)
        {
            return null;
        }

        if (column.DType is ColumnDType.Int8 or ColumnDType.Int16 or ColumnDType.Int32 or ColumnDType.Int64
            or ColumnDType.UInt8 or ColumnDType.UInt16 or ColumnDType.UInt32 or ColumnDType.UInt64)
        {
            return Map(Numbers<long>(member, column), static v => ToEnum<TEnum>(v));
        }

        return Map(_batch.GetNullableStringColumn(column.Name), static s => Enum.Parse<TEnum>(s, ignoreCase: true));
    }

    /// <summary>A <see langword="string"/> member's values.</summary>
    /// <param name="member">The member's index.</param>
    /// <returns>The values, or <see langword="null"/> if no column feeds the member.</returns>
    public string?[]? Strings(int member) =>
        _plan.Columns[member] is { } column ? _batch.GetNullableStringColumn(column.Name) : null;

    /// <summary>
    /// A member of a type no column reads into. Returns <see langword="null"/> when the member
    /// is unbound, which it always is: a column matching it fails before any batch is read.
    /// </summary>
    /// <typeparam name="TValue">The member's type.</typeparam>
    /// <param name="member">The member's index.</param>
    /// <returns><see langword="null"/>.</returns>
    public TValue[]? Unreadable<TValue>(int member) =>
        _plan.Columns[member] is null ? null : throw Unsupported(member);

    private TValue[] NotNull<TValue>(int member, TValue?[] values)
        where TValue : struct
    {
        var result = new TValue[values.Length];
        for (var row = 0; row < values.Length; row++)
        {
            result[row] = values[row] ?? throw _plan.NullError(member, _rowsBefore + row);
        }

        return result;
    }

    // An integer column reads into any numeric member, checked; a float column only into
    // float, double or decimal, which the plan has already checked.
    private TTarget?[] Numbers<TTarget>(int member, ColumnInfo column)
        where TTarget : struct, INumberBase<TTarget>
    {
        var name = column.Name;
        return column.DType switch
        {
            ColumnDType.Int8 => Convert<sbyte, TTarget>(member, _batch.GetNullableColumn<sbyte>(name)),
            ColumnDType.Int16 => Convert<short, TTarget>(member, _batch.GetNullableColumn<short>(name)),
            ColumnDType.Int32 => Convert<int, TTarget>(member, _batch.GetNullableColumn<int>(name)),
            ColumnDType.Int64 => Convert<long, TTarget>(member, _batch.GetNullableColumn<long>(name)),
            ColumnDType.UInt8 => Convert<byte, TTarget>(member, _batch.GetNullableColumn<byte>(name)),
            ColumnDType.UInt16 => Convert<ushort, TTarget>(member, _batch.GetNullableColumn<ushort>(name)),
            ColumnDType.UInt32 => Convert<uint, TTarget>(member, _batch.GetNullableColumn<uint>(name)),
            ColumnDType.UInt64 => Convert<ulong, TTarget>(member, _batch.GetNullableColumn<ulong>(name)),
            ColumnDType.Float32 => Convert<float, TTarget>(member, _batch.GetNullableColumn<float>(name)),
            ColumnDType.Float64 => Convert<double, TTarget>(member, _batch.GetNullableColumn<double>(name)),
            _ => throw Unsupported(member),
        };
    }

    private TTarget?[] Convert<TSource, TTarget>(int member, TSource?[] values)
        where TSource : struct, INumberBase<TSource>
        where TTarget : struct, INumberBase<TTarget>
    {
        if (typeof(TSource) == typeof(TTarget))
        {
            return Unsafe.As<TTarget?[]>(values);
        }

        var result = new TTarget?[values.Length];
        for (var row = 0; row < values.Length; row++)
        {
            if (values[row] is { } value)
            {
                try
                {
                    result[row] = TTarget.CreateChecked(value);
                }
                catch (OverflowException ex)
                {
                    throw _plan.OverflowError(member, _rowsBefore + row, ex);
                }
            }
        }

        return result;
    }

    // Enum.ToObject's unchecked narrowing to the enum's underlying size, without boxing.
    private static TEnum ToEnum<TEnum>(long value)
        where TEnum : struct, Enum
    {
        switch (Unsafe.SizeOf<TEnum>())
        {
            case 1:
                var b = (byte)value;
                return Unsafe.As<byte, TEnum>(ref b);
            case 2:
                var s = (ushort)value;
                return Unsafe.As<ushort, TEnum>(ref s);
            case 4:
                var i = (uint)value;
                return Unsafe.As<uint, TEnum>(ref i);
            default:
                return Unsafe.As<long, TEnum>(ref value);
        }
    }

    private static TTarget?[] Map<TSource, TTarget>(TSource?[] values, Func<TSource, TTarget> convert)
        where TSource : struct
        where TTarget : struct
    {
        var result = new TTarget?[values.Length];
        for (var row = 0; row < values.Length; row++)
        {
            if (values[row] is { } value)
            {
                result[row] = convert(value);
            }
        }

        return result;
    }

    private static TTarget?[] Map<TTarget>(string?[] values, Func<string, TTarget> convert)
        where TTarget : struct
    {
        var result = new TTarget?[values.Length];
        for (var row = 0; row < values.Length; row++)
        {
            if (values[row] is { } value)
            {
                result[row] = convert(value);
            }
        }

        return result;
    }

    // Reinterprets an array whose element type is already TValue? (checked by the caller).
    private static TValue?[] As<TActual, TValue>(TActual?[] values)
        where TActual : struct
        where TValue : struct =>
        Unsafe.As<TValue?[]>(values);

    private InvalidOperationException Unsupported(int member)
    {
        var m = _plan.Shape.Members[member];
        return new InvalidOperationException(
            $"Column '{_plan.Columns[member]?.Name}' can't be read into {_plan.Shape.Type.Name}.{m.Name}, "
            + $"which is {m.Type.Name}.");
    }
}
