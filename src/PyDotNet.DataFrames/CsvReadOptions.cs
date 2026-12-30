namespace PyDotNet.DataFrames;

/// <summary>
/// Options for <see cref="PolarsModule.ReadCsv(string, CsvReadOptions)"/> and
/// <see cref="PandasModule.ReadCsv(string, CsvReadOptions)"/>, meaning the same on both
/// backends. Unset options keep the backend's default.
/// </summary>
public sealed class CsvReadOptions
{
    private static readonly Dictionary<string, string> PolarsTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["int8"] = "Int8", ["int16"] = "Int16", ["int32"] = "Int32", ["int64"] = "Int64",
        ["uint8"] = "UInt8", ["uint16"] = "UInt16", ["uint32"] = "UInt32", ["uint64"] = "UInt64",
        ["float32"] = "Float32", ["float64"] = "Float64",
        ["string"] = "String", ["bool"] = "Boolean",
    };

    /// <summary>The field separator, such as <c>';'</c> or <c>'\t'</c>. Default <c>','</c>.</summary>
    public char? Separator { get; init; }

    /// <summary>
    /// Whether the first row holds the column names. Default <see langword="true"/>. Without a
    /// header, both backends name the columns <c>column_1</c>, <c>column_2</c>, and so on.
    /// </summary>
    public bool? HasHeader { get; init; }

    /// <summary>Only these columns, by name; needs a header row.</summary>
    public IReadOnlyList<string>? Columns { get; init; }

    /// <summary>Read at most this many data rows.</summary>
    public int? RowLimit { get; init; }

    /// <summary>
    /// Column types by column name, instead of the inferred ones; needs a header row. Types:
    /// <c>int8</c>…<c>int64</c>, <c>uint8</c>…<c>uint64</c>, <c>float32</c>, <c>float64</c>,
    /// <c>string</c> and <c>bool</c>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ColumnTypes { get; init; }

    internal bool NoHeader => HasHeader == false;

    internal void Validate()
    {
        if (NoHeader && (Columns is not null || ColumnTypes is not null))
        {
            throw new ArgumentException("Columns and ColumnTypes pick columns by name, so they need a header row.");
        }

        if (RowLimit is { } limit)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(limit, nameof(RowLimit));
        }

        if (ColumnTypes is not null)
        {
            foreach (var type in ColumnTypes.Values)
            {
                _ = PolarsTypeName(type);
            }
        }
    }

    internal static string PolarsTypeName(string type)
        => PolarsTypes.TryGetValue(type, out var name)
            ? name
            : throw new ArgumentException(
                $"Unknown column type '{type}'. Use one of: {string.Join(", ", PolarsTypes.Keys)}.");

    // The portable names are pandas' own: numpy's, plus its "string" dtype.
    internal static string PandasTypeName(string type) => type.ToLowerInvariant();
}
