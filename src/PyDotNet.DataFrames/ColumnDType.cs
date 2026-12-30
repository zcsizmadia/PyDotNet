namespace PyDotNet.DataFrames;

/// <summary>
/// Data type of a DataFrame column as reported by the Arrow C Data Interface format string.
/// </summary>
#pragma warning disable CA1720 // Identifier contains type name (float, int, etc.)
public enum ColumnDType
{
    /// <summary>Unrecognised or unsupported Arrow format string.</summary>
    Unknown,

    // ── Signed integers ───────────────────────────────────────────────────

    /// <summary>Signed 8-bit integer (<c>"c"</c> in Arrow format).</summary>
    Int8,

    /// <summary>Signed 16-bit integer (<c>"s"</c> in Arrow format).</summary>
    Int16,

    /// <summary>Signed 32-bit integer (<c>"i"</c> in Arrow format).</summary>
    Int32,

    /// <summary>Signed 64-bit integer (<c>"l"</c> in Arrow format).</summary>
    Int64,

    // ── Unsigned integers ─────────────────────────────────────────────────

    /// <summary>Unsigned 8-bit integer (<c>"C"</c> in Arrow format).</summary>
    UInt8,

    /// <summary>Unsigned 16-bit integer (<c>"S"</c> in Arrow format).</summary>
    UInt16,

    /// <summary>Unsigned 32-bit integer (<c>"I"</c> in Arrow format).</summary>
    UInt32,

    /// <summary>Unsigned 64-bit integer (<c>"L"</c> in Arrow format).</summary>
    UInt64,

    // ── Floating point ────────────────────────────────────────────────────

    /// <summary>32-bit IEEE 754 float (<c>"f"</c> in Arrow format).</summary>
    Float32,

    /// <summary>64-bit IEEE 754 float (<c>"g"</c> in Arrow format).</summary>
    Float64,

    // ── Boolean ───────────────────────────────────────────────────────────

    /// <summary>Boolean stored as a packed bit-map (<c>"b"</c> in Arrow format).</summary>
    Bool,

    // ── Text / binary ─────────────────────────────────────────────────────

    /// <summary>Variable-length UTF-8 string (<c>"u"</c> in Arrow format).</summary>
    String,

    /// <summary>Variable-length UTF-8 string with 64-bit offsets (<c>"U"</c> in Arrow format).</summary>
    LargeString,

    /// <summary>Variable-length binary (<c>"z"</c> in Arrow format).</summary>
    Binary,

    /// <summary>Variable-length binary with 64-bit offsets (<c>"Z"</c> in Arrow format).</summary>
    LargeBinary,

    /// <summary>
    /// UTF-8 string in the view layout (<c>"vu"</c> in Arrow format), which Polars uses for
    /// its string columns. Read it with <see cref="RecordBatch.GetStringColumn"/>.
    /// </summary>
    StringView,

    /// <summary>Binary in the view layout (<c>"vz"</c> in Arrow format).</summary>
    BinaryView,

    // ── Temporal ──────────────────────────────────────────────────────────

    /// <summary>
    /// A calendar date: date32 (<c>"tdD"</c>, days since 1970-01-01) or date64 (<c>"tdm"</c>,
    /// milliseconds). Read it with <see cref="RecordBatch.GetDateColumn"/>.
    /// </summary>
    Date,

    /// <summary>
    /// An instant or a wall-clock time, in seconds, milliseconds, microseconds or nanoseconds
    /// since 1970-01-01 (<c>"tss:"</c>…<c>"tsn:"</c>), with an optional time zone
    /// (<see cref="ColumnInfo.TimeZone"/>). Read it with <see cref="RecordBatch.GetDateTimeColumn"/>.
    /// </summary>
    Timestamp,

    /// <summary>
    /// A time of day since midnight: time32 (<c>"tts"</c>, <c>"ttm"</c>) or time64 (<c>"ttu"</c>,
    /// <c>"ttn"</c>). Read it with <see cref="RecordBatch.GetTimeColumn"/>.
    /// </summary>
    Time,

    /// <summary>
    /// A length of time (<c>"tDs"</c>…<c>"tDn"</c>). Read it with
    /// <see cref="RecordBatch.GetDurationColumn"/>.
    /// </summary>
    Duration,

    /// <summary>
    /// Dictionary-encoded (categorical): each row holds an integer code into a set of distinct
    /// values, such as a Polars <c>Categorical</c> or <c>Enum</c> or a pandas <c>category</c>.
    /// <see cref="ColumnInfo.ValueType"/> gives the values' type. String values read with
    /// <see cref="RecordBatch.GetStringColumn"/>, the distinct values with
    /// <see cref="RecordBatch.GetDictionaryValues"/>, and the codes with
    /// <see cref="RecordBatch.GetColumn{T}"/>.
    /// </summary>
    Dictionary,
}
#pragma warning restore CA1720
