using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using PyDotNet.DataFrames.Internal;
using PyDotNet.Native;

namespace PyDotNet.DataFrames;

/// <summary>
/// Represents one Arrow record batch returned from <see cref="ArrowBatchReader"/>.
/// Provides zero-copy access to fixed-width columns via <see cref="GetColumn{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Spans returned by <see cref="GetColumn{T}"/> point directly into memory owned by the
/// Arrow producer (Python). They are valid only while this <see cref="RecordBatch"/> is
/// alive — reading them after <see cref="Dispose"/> is undefined behaviour.
/// </para>
/// <para>
/// <see cref="RecordBatch"/> objects are vended by <see cref="ArrowBatchReader.GetEnumerator"/>;
/// each one is disposed automatically when the <c>foreach</c> iteration advances to the
/// next batch or completes.
/// </para>
/// </remarks>
public sealed unsafe class RecordBatch : IDisposable
{
    private readonly GCHandle _arrayHandle;
    private readonly ColumnInfo[] _columns;
    private bool _disposed;

    internal RecordBatch(GCHandle arrayHandle, ColumnInfo[] columns)
    {
        _arrayHandle = arrayHandle;
        _columns = columns;
    }

    // ── Metadata ──────────────────────────────────────────────────────────

    /// <summary>Number of rows in this batch.</summary>
    public long RowCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var ptr = BatchPtr();
            return ptr->Length;
        }
    }

    /// <summary>Column descriptors in schema order.</summary>
    public IReadOnlyList<ColumnInfo> Schema => _columns;

    // ── Zero-copy column access ───────────────────────────────────────────

    /// <summary>
    /// Returns a zero-copy <see cref="ReadOnlySpan{T}"/> over the raw data buffer of a
    /// fixed-width column.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <typeparam name="T">
    /// Unmanaged element type. Must match the column's Arrow type exactly
    /// (e.g., <c>float</c> for <see cref="ColumnDType.Float32"/>). Temporal columns are
    /// read as their storage: <c>int</c> for date32 and time32, <c>long</c> for date64,
    /// time64, timestamp and duration; a float16 column as <see cref="Half"/>.
    /// </typeparam>
    /// <exception cref="ObjectDisposedException">Thrown when the batch has been disposed.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when <paramref name="name"/> is not a column.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <typeparamref name="T"/> doesn't match the column's type, when the column
    /// has no span form (booleans are bit-packed; strings, binary and nested types are
    /// variable-length), or when its data buffer is null.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The returned span is only valid for the lifetime of this <see cref="RecordBatch"/>.
    /// Do not hold a reference to it after the enclosing <c>foreach</c> iteration ends.
    /// </para>
    /// <para>
    /// The span covers the values buffer only. Where a column has nulls, the slots for them
    /// hold unspecified values; the validity bitmap is not applied.
    /// </para>
    /// </remarks>
    public ReadOnlySpan<T> GetColumn<T>(string name)
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        var batchPtr = BatchPtr();
        var colIdx = FindColumnIndex(name);
        var info = _columns[colIdx];

        var expected = ArrowFormatHelper.SpanElementType(info);
        if (expected is null)
        {
            var hint = info.DType switch
            {
                ColumnDType.Bool => "a bit-packed boolean column, which has no span form",
                ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView
                    => "a string column; use GetStringColumn",
                _ => $"Arrow format '{info.Format}', which GetColumn<T> cannot read",
            };
            throw new InvalidOperationException($"Column '{name}' is {hint}.");
        }

        if (expected != typeof(T))
        {
            throw new InvalidOperationException(
                $"Column '{name}' holds {expected.Name} values; read it with GetColumn<{expected.Name}>, "
                + $"not GetColumn<{typeof(T).Name}>.");
        }

        var child = batchPtr->Children[colIdx];

        if (child->Buffers == null || child->Buffers[1] == null)
        {
            throw new InvalidOperationException(
                $"Column '{name}' has a null data buffer. " +
                "Only non-null fixed-width columns are supported by GetColumn<T>.");
        }

        var dataPtr = (T*)child->Buffers[1] + child->Offset;
        return new ReadOnlySpan<T>(dataPtr, (int)child->Length);
    }

    /// <summary>
    /// Copies string (UTF-8 variable-length) column data into a managed array.
    /// Requires the column to have type <see cref="ColumnDType.String"/>,
    /// <see cref="ColumnDType.LargeString"/> or <see cref="ColumnDType.StringView"/>.
    /// A null entry is returned as an empty string; <see cref="GetNullableStringColumn"/>
    /// keeps it null.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for non-string columns.</exception>
    public string[] GetStringColumn(string name) => ReadStrings(name, string.Empty)!;

    /// <summary>
    /// Copies a string column like <see cref="GetStringColumn"/>, with <see langword="null"/>
    /// for each null entry, so a null and an empty string stay apart.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for non-string columns.</exception>
    public string?[] GetNullableStringColumn(string name) => ReadStrings(name, null);

    // ── Nulls and booleans ────────────────────────────────────────────────

    /// <summary>The number of null entries in a column.</summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="KeyNotFoundException">Thrown when <paramref name="name"/> is not a column.</exception>
    public long GetNullCount(string name)
    {
        var child = Child(name, out _);
        if (child->NullCount >= 0)
        {
            return child->NullCount;
        }

        // -1: the producer didn't compute it, so count the validity bitmap.
        var validity = Validity(child);
        var nulls = 0L;
        for (long i = 0; i < child->Length; i++)
        {
            if (IsNull(validity, child->Offset + i))
            {
                nulls++;
            }
        }

        return nulls;
    }

    /// <summary>
    /// Which entries of a column hold a value: <see langword="false"/> where the entry is null.
    /// Applies to every column type.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="KeyNotFoundException">Thrown when <paramref name="name"/> is not a column.</exception>
    public bool[] GetValidity(string name)
    {
        var child = Child(name, out _);
        var validity = Validity(child);
        var result = new bool[child->Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = !IsNull(validity, child->Offset + i);
        }

        return result;
    }

    /// <summary>
    /// Copies a boolean column (<see cref="ColumnDType.Bool"/>), unpacking its bits. A null
    /// entry reads as <see langword="false"/>; <see cref="GetNullableColumn{T}"/> with
    /// <see langword="bool"/> keeps it null.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for a column that isn't boolean.</exception>
    public bool[] GetBooleanColumn(string name)
    {
        var child = BooleanChild(name);
        var validity = Validity(child);
        var bits = (byte*)child->Buffers[1];
        var result = new bool[child->Length];
        for (var i = 0; i < result.Length; i++)
        {
            var index = child->Offset + i;
            result[i] = !IsNull(validity, index) && IsSet(bits, index);
        }

        return result;
    }

    /// <summary>
    /// Copies a fixed-width or boolean column into a managed array, with
    /// <see langword="null"/> for each null entry, such as <c>long?[]</c> or <c>double?[]</c>.
    /// </summary>
    /// <typeparam name="T">
    /// The element type, as for <see cref="GetColumn{T}"/>; <see langword="bool"/> for a
    /// boolean column; or, for the temporal types, <see cref="DateTime"/>,
    /// <see cref="DateOnly"/>, <see cref="TimeOnly"/> or <see cref="TimeSpan"/> as their
    /// <c>Get…Column</c> methods convert them.
    /// </typeparam>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <typeparamref name="T"/> doesn't match the column's type.
    /// </exception>
    public T?[] GetNullableColumn<T>(string name)
        where T : unmanaged
    {
        // Each branch has checked T, so Unsafe.As reinterprets an array as its own type.
        if (typeof(T) == typeof(DateTime)) { return Unsafe.As<T?[]>(ReadTimestamps(name)); }
        if (typeof(T) == typeof(DateOnly)) { return Unsafe.As<T?[]>(ReadDates(name)); }
        if (typeof(T) == typeof(TimeOnly)) { return Unsafe.As<T?[]>(ReadTimes(name)); }
        if (typeof(T) == typeof(TimeSpan)) { return Unsafe.As<T?[]>(ReadDurations(name)); }

        if (typeof(T) == typeof(bool))
        {
            var child = BooleanChild(name);
            var validity = Validity(child);
            var bits = (byte*)child->Buffers[1];
            var flags = new bool?[child->Length];
            for (var i = 0; i < flags.Length; i++)
            {
                var index = child->Offset + i;
                flags[i] = IsNull(validity, index) ? null : IsSet(bits, index);
            }

            // T is bool here, so this reinterprets the array as its own type.
            return Unsafe.As<T?[]>(flags);
        }

        var values = GetColumn<T>(name);
        var column = Child(name, out _);
        var nulls = Validity(column);
        var result = new T?[values.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = IsNull(nulls, column->Offset + i) ? null : values[i];
        }

        return result;
    }

    // ── Temporal ──────────────────────────────────────────────────────────

    private static readonly int EpochDay = new DateOnly(1970, 1, 1).DayNumber;

    /// <summary>
    /// Copies a <see cref="ColumnDType.Timestamp"/> column as <see cref="DateTime"/>. A column
    /// with a <see cref="ColumnInfo.TimeZone"/> holds instants, read as
    /// <see cref="DateTimeKind.Utc"/>; one without holds wall-clock times, read as
    /// <see cref="DateTimeKind.Unspecified"/>. Nanoseconds round down to the 100 ns tick. A
    /// null entry reads as <see langword="default"/>; <see cref="GetNullableColumn{T}"/> with
    /// <see cref="DateTime"/> keeps it null.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for a column that isn't a timestamp.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown for a value outside <see cref="DateTime"/>'s range (years 1 to 9999).</exception>
    public DateTime[] GetDateTimeColumn(string name) => OrDefault(ReadTimestamps(name));

    /// <summary>
    /// Copies a <see cref="ColumnDType.Date"/> column (date32 or date64) as
    /// <see cref="DateOnly"/>. A null entry reads as <see langword="default"/>.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for a column that isn't a date.</exception>
    public DateOnly[] GetDateColumn(string name) => OrDefault(ReadDates(name));

    /// <summary>
    /// Copies a <see cref="ColumnDType.Time"/> column (time of day) as <see cref="TimeOnly"/>,
    /// nanoseconds rounded down to the tick. A null entry reads as <see langword="default"/>.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for a column that isn't a time.</exception>
    public TimeOnly[] GetTimeColumn(string name) => OrDefault(ReadTimes(name));

    /// <summary>
    /// Copies a <see cref="ColumnDType.Duration"/> column as <see cref="TimeSpan"/>,
    /// nanoseconds rounded down to the tick. A null entry reads as <see langword="default"/>.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for a column that isn't a duration.</exception>
    public TimeSpan[] GetDurationColumn(string name) => OrDefault(ReadDurations(name));

    private DateTime?[] ReadTimestamps(string name)
    {
        var kind = ColumnOf(name).TimeZone is null ? DateTimeKind.Unspecified : DateTimeKind.Utc;
        return ReadTemporal(name, ColumnDType.Timestamp, (value, unit)
            => new DateTime(DateTime.UnixEpoch.Ticks + ArrowFormatHelper.ToTicks(value, unit), kind));
    }

    private DateOnly?[] ReadDates(string name)
        => ReadTemporal(name, ColumnDType.Date, (value, unit)
            => DateOnly.FromDayNumber(EpochDay + (int)(unit == 'D' ? value : ArrowFormatHelper.FloorDiv(value, 86_400_000))));

    private TimeOnly?[] ReadTimes(string name)
        => ReadTemporal(name, ColumnDType.Time, (value, unit) => new TimeOnly(ArrowFormatHelper.ToTicks(value, unit)));

    private TimeSpan?[] ReadDurations(string name)
        => ReadTemporal(name, ColumnDType.Duration, (value, unit) => TimeSpan.FromTicks(ArrowFormatHelper.ToTicks(value, unit)));

    // Reads a temporal column's stored integers (int32 or int64), converting each with the
    // unit letter from the format: "tdD" gives 'D', "tsu:UTC" gives 'u', "tDn" gives 'n'.
    private TValue?[] ReadTemporal<TValue>(string name, ColumnDType dtype, Func<long, char, TValue> convert)
        where TValue : struct
    {
        var child = Child(name, out var info);
        if (info.DType != dtype)
        {
            throw new InvalidOperationException($"Column '{name}' has type {info.DType}, not {dtype}.");
        }

        var unit = info.Format[2];
        var wide = ArrowFormatHelper.SpanElementType(info) == typeof(long);
        var data = child->Buffers[1];
        var validity = Validity(child);
        var result = new TValue?[child->Length];
        for (var i = 0; i < result.Length; i++)
        {
            var index = child->Offset + i;
            if (!IsNull(validity, index))
            {
                result[i] = convert(wide ? ((long*)data)[index] : ((int*)data)[index], unit);
            }
        }

        return result;
    }

    private static TValue[] OrDefault<TValue>(TValue?[] values)
        where TValue : struct
        => Array.ConvertAll(values, v => v.GetValueOrDefault());

    private ColumnInfo ColumnOf(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        return _columns[FindColumnIndex(name)];
    }

    // ── Dictionary (categorical) ──────────────────────────────────────────

    /// <summary>
    /// The distinct values of a <see cref="ColumnDType.Dictionary"/> column with string
    /// values, such as a Polars <c>Categorical</c> or <c>Enum</c>, in code order: the code
    /// <c>GetColumn&lt;T&gt;</c> reads for a row indexes this array.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown for a column that isn't dictionary-encoded, or whose values aren't strings.
    /// </exception>
    public string[] GetDictionaryValues(string name)
    {
        var child = Child(name, out var info);
        return DecodeStrings(child->Dictionary, StringDictionaryValueType(name, info), string.Empty)!;
    }

    private static ColumnDType StringDictionaryValueType(string name, ColumnInfo info)
    {
        if (info.DType != ColumnDType.Dictionary)
        {
            throw new InvalidOperationException($"Column '{name}' has type {info.DType}, not Dictionary.");
        }

        return info.ValueType is { } valueType && IsString(valueType)
            ? valueType
            : throw new InvalidOperationException(
                $"Column '{name}' is dictionary-encoded with {info.ValueType} values, not strings.");
    }

    private static bool IsString(ColumnDType dtype)
        => dtype is ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView;

    // A dictionary code: the column's own format names the integer type.
    private static long ReadCode(ArrowArray* child, string format, long index) => format switch
    {
        "c" => ((sbyte*)child->Buffers[1])[index],
        "C" => ((byte*)child->Buffers[1])[index],
        "s" => ((short*)child->Buffers[1])[index],
        "S" => ((ushort*)child->Buffers[1])[index],
        "i" => ((int*)child->Buffers[1])[index],
        "I" => ((uint*)child->Buffers[1])[index],
        "l" => ((long*)child->Buffers[1])[index],
        "L" => checked((long)((ulong*)child->Buffers[1])[index]),
        _ => throw new InvalidOperationException($"Arrow format '{format}' is not a dictionary index type."),
    };

    private string?[] ReadStrings(string name, string? nullValue)
    {
        var child = Child(name, out var info);

        if (info.DType == ColumnDType.Dictionary)
        {
            // Decode the distinct values once, then look each row's code up.
            var values = DecodeStrings(child->Dictionary, StringDictionaryValueType(name, info), null);
            var codes = Validity(child);
            var rows = new string?[child->Length];
            for (var i = 0; i < rows.Length; i++)
            {
                var index = child->Offset + i;
                rows[i] = IsNull(codes, index) ? nullValue : values[ReadCode(child, info.Format, index)] ?? nullValue;
            }

            return rows;
        }

        if (!IsString(info.DType))
        {
            throw new InvalidOperationException(
                $"Column '{name}' has type {info.DType}; use GetColumn<T> for numeric types.");
        }

        return DecodeStrings(child, info.DType, nullValue);
    }

    // Decodes a string array of any of the three layouts, applying its offset and validity.
    private static string?[] DecodeStrings(ArrowArray* child, ColumnDType dtype, string? nullValue)
    {
        var rowCount = (int)child->Length;

        // String: Buffers[1] = int32 offsets, Buffers[2] = UTF-8 bytes. LargeString uses
        // int64 offsets. StringView: Buffers[1] = 16-byte views, Buffers[2..] = data.
        // Buffers[0] is the validity bitmap in all three, and may be null when nothing is.
        var result = new string?[rowCount];
        var validity = Validity(child);

        if (dtype is ColumnDType.StringView)
        {
            var views = (byte*)child->Buffers[1] + (child->Offset * ViewSize);
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = nullValue;
                    continue;
                }

                // A view is { int32 length; then either the bytes inline, when they fit in
                // 12, or a 4-byte prefix, int32 buffer index, int32 offset }.
                var view = views + (i * ViewSize);
                var len = *(int*)view;
                byte* bytes = len <= ViewInlineSize
                    ? view + 4
                    : (byte*)child->Buffers[2 + *(int*)(view + 8)] + *(int*)(view + 12);
                result[i] = System.Text.Encoding.UTF8.GetString(bytes, len);
            }
        }
        else if (dtype is ColumnDType.LargeString)
        {
            var offsets = (long*)child->Buffers[1] + child->Offset;
            var data = (byte*)child->Buffers[2];
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = nullValue;
                    continue;
                }

                var start = offsets[i];
                var len = (int)(offsets[i + 1] - start);
                result[i] = System.Text.Encoding.UTF8.GetString(data + start, len);
            }
        }
        else
        {
            var offsets = (int*)child->Buffers[1] + child->Offset;
            var data = (byte*)child->Buffers[2];
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = nullValue;
                    continue;
                }

                var start = offsets[i];
                var len = offsets[i + 1] - start;
                result[i] = System.Text.Encoding.UTF8.GetString(data + start, len);
            }
        }

        return result;
    }

    // ── Disposal ──────────────────────────────────────────────────────────

    /// <summary>
    /// Releases the Arrow batch, calling the producer's release callback and freeing
    /// all Python-owned column buffers.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        using var gil = new GilScope();
        var ptr = BatchPtr();
        if (ptr->Release != null)
        {
            ptr->Release(ptr);
            // ptr->Release is set to null by the producer's release callback.
        }

        _arrayHandle.Free();
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private const int ViewSize = 16;
    private const int ViewInlineSize = 12;

    private static bool IsNull(byte* validity, long index)
        => validity != null && !IsSet(validity, index);

    private static bool IsSet(byte* bits, long index)
        => (bits[index >> 3] & (1 << (int)(index & 7))) != 0;

    // The validity bitmap, or null when no entry is null: a producer may omit it then.
    private static byte* Validity(ArrowArray* child)
        => child->NullCount == 0 || child->Buffers == null ? null : (byte*)child->Buffers[0];

    private ArrowArray* Child(string name, out ColumnInfo info)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);
        var index = FindColumnIndex(name);
        info = _columns[index];
        return BatchPtr()->Children[index];
    }

    private ArrowArray* BooleanChild(string name)
    {
        var child = Child(name, out var info);
        if (info.DType != ColumnDType.Bool)
        {
            throw new InvalidOperationException(
                $"Column '{name}' has type {info.DType}; GetBooleanColumn reads Bool columns.");
        }

        return child;
    }

    private ArrowArray* BatchPtr()
        => (ArrowArray*)_arrayHandle.AddrOfPinnedObject();

    private int FindColumnIndex(string name)
    {
        for (int i = 0; i < _columns.Length; i++)
        {
            if (string.Equals(_columns[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new KeyNotFoundException($"Column '{name}' not found in the schema.");
    }
}
