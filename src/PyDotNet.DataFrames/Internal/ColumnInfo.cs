namespace PyDotNet.DataFrames;

/// <summary>Schema descriptor for one column inside an Arrow batch.</summary>
public readonly struct ColumnInfo
{
    /// <summary>Column name (UTF-8 decoded from Arrow schema).</summary>
    public string Name { get; init; }

    /// <summary>Resolved column data type.</summary>
    public ColumnDType DType { get; init; }

    /// <summary>Zero-based position inside the RecordBatch's <c>Children</c> array.</summary>
    public int Index { get; init; }

    /// <summary>
    /// The time zone of a <see cref="ColumnDType.Timestamp"/> column, such as <c>UTC</c> or
    /// <c>Europe/Budapest</c>, or <see langword="null"/> for a timestamp without one (wall-clock
    /// time) and for every other type.
    /// </summary>
    public string? TimeZone
        => DType == ColumnDType.Timestamp && Format is { Length: > 4 } format ? format[4..] : null;

    /// <summary>The Arrow format string the producer declared, such as <c>"l"</c> or <c>"tsu:UTC"</c>.</summary>
    internal string Format { get; init; }
}
