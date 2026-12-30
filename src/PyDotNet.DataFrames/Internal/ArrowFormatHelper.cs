namespace PyDotNet.DataFrames.Internal;

/// <summary>
/// Maps Arrow C Data Interface format strings to <see cref="ColumnDType"/> values
/// and provides element size information for fixed-width types.
/// </summary>
/// <remarks>
/// Arrow format specification:
/// https://arrow.apache.org/docs/format/CDataInterface.html#data-type-description-format-strings
/// </remarks>
internal static class ArrowFormatHelper
{
    /// <summary>
    /// Parses an Arrow format string and returns the corresponding <see cref="ColumnDType"/>.
    /// Returns <see cref="ColumnDType.Unknown"/> for unrecognised or unsupported formats.
    /// </summary>
    internal static ColumnDType Parse(string format) => format switch
    {
        "tdD" or "tdm" => ColumnDType.Date,
        "tts" or "ttm" or "ttu" or "ttn" => ColumnDType.Time,
        _ when format.StartsWith("ts", StringComparison.Ordinal) => ColumnDType.Timestamp,
        _ when format.StartsWith("tD", StringComparison.Ordinal) => ColumnDType.Duration,
        "b"  => ColumnDType.Bool,
        "c"  => ColumnDType.Int8,
        "C"  => ColumnDType.UInt8,
        "s"  => ColumnDType.Int16,
        "S"  => ColumnDType.UInt16,
        "i"  => ColumnDType.Int32,
        "I"  => ColumnDType.UInt32,
        "l"  => ColumnDType.Int64,
        "L"  => ColumnDType.UInt64,
        "f"  => ColumnDType.Float32,
        "g"  => ColumnDType.Float64,
        "u"  => ColumnDType.String,
        "U"  => ColumnDType.LargeString,
        "z"  => ColumnDType.Binary,
        "Z"  => ColumnDType.LargeBinary,
        "vu" => ColumnDType.StringView,
        "vz" => ColumnDType.BinaryView,
        _    => ColumnDType.Unknown,
    };

    /// <summary>
    /// The element type a column's values buffer holds, when it can be read as a span:
    /// the fixed-width numeric types, <c>float16</c>, and the temporal types, which are
    /// stored as 32- or 64-bit integers. <see langword="null"/> for everything else.
    /// </summary>
    internal static Type? SpanElementType(ColumnInfo column) => column.DType switch
    {
        ColumnDType.Int8    => typeof(sbyte),
        ColumnDType.UInt8   => typeof(byte),
        ColumnDType.Int16   => typeof(short),
        ColumnDType.UInt16  => typeof(ushort),
        ColumnDType.Int32   => typeof(int),
        ColumnDType.UInt32  => typeof(uint),
        ColumnDType.Int64   => typeof(long),
        ColumnDType.UInt64  => typeof(ulong),
        ColumnDType.Float32 => typeof(float),
        ColumnDType.Float64 => typeof(double),
        ColumnDType.Dictionary => SpanElementType(column with { DType = Parse(column.Format ?? string.Empty) }),
        ColumnDType.Unknown or ColumnDType.Date or ColumnDType.Time
            or ColumnDType.Timestamp or ColumnDType.Duration => TemporalOrHalf(column.Format ?? string.Empty),
        _                   => null,
    };

    /// <summary>
    /// Converts a stored time, timestamp or duration value to .NET ticks (100 ns), from the
    /// unit letter in its format: <c>s</c>, <c>m</c>, <c>u</c> or <c>n</c>. Nanoseconds round
    /// down to the tick, also before 1970.
    /// </summary>
    internal static long ToTicks(long value, char unit) => unit switch
    {
        's' => checked(value * TimeSpan.TicksPerSecond),
        'm' => checked(value * TimeSpan.TicksPerMillisecond),
        'u' => checked(value * TimeSpan.TicksPerMicrosecond),
        'n' => FloorDiv(value, 100),
        _ => throw new InvalidOperationException($"Unknown Arrow time unit '{unit}'."),
    };

    /// <summary>Integer division rounding toward negative infinity, for values before 1970.</summary>
    internal static long FloorDiv(long value, long divisor)
    {
        var (quotient, remainder) = Math.DivRem(value, divisor);
        return remainder < 0 ? quotient - 1 : quotient;
    }

    // date32, time32: int32. date64, time64, timestamp, duration: int64. float16: Half.
    private static Type? TemporalOrHalf(string format) => format switch
    {
        "e" => typeof(Half),
        "tdD" or "tts" or "ttm" => typeof(int),
        "tdm" or "ttu" or "ttn" => typeof(long),
        _ when format.StartsWith("ts", StringComparison.Ordinal)
            || format.StartsWith("tD", StringComparison.Ordinal) => typeof(long),
        _ => null,
    };

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="dtype"/> is a fixed-width numeric
    /// type whose data buffer can be directly reinterpreted as a <see cref="System.Span{T}"/>.
    /// </summary>
    internal static bool IsNumeric(ColumnDType dtype) => dtype is
        ColumnDType.Int8   or ColumnDType.Int16  or ColumnDType.Int32  or ColumnDType.Int64 or
        ColumnDType.UInt8  or ColumnDType.UInt16 or ColumnDType.UInt32 or ColumnDType.UInt64 or
        ColumnDType.Float32 or ColumnDType.Float64;

    /// <summary>Returns the element size in bytes for a fixed-width type, or 0 for variable-length types.</summary>
    internal static int ElementSize(ColumnDType dtype) => dtype switch
    {
        ColumnDType.Int8    or ColumnDType.UInt8                   => 1,
        ColumnDType.Int16   or ColumnDType.UInt16                  => 2,
        ColumnDType.Int32   or ColumnDType.UInt32 or
            ColumnDType.Float32                                    => 4,
        ColumnDType.Int64   or ColumnDType.UInt64 or
            ColumnDType.Float64                                    => 8,
        _                                                          => 0,
    };
}
