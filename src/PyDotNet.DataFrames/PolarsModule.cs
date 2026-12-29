using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.DataFrames;

/// <summary>
/// Main entry point for Polars interop.
/// Wraps a live <c>polars</c> module, exposing typed DataFrame factory methods.
/// </summary>
/// <remarks>
/// <para>
/// Create an instance with <see cref="Import"/>:
/// <code>
/// using var interp = PyRuntime.CreateInterpreter();
/// using var pl = PolarsModule.Import(interp);
/// using var df = pl.ReadCsv("data.csv");
/// </code>
/// </para>
/// <para>
/// Dispose the <see cref="PolarsModule"/> only after all <see cref="DataFrame"/>
/// instances vended by it have been disposed.
/// </para>
/// </remarks>
public sealed class PolarsModule : IDisposable
{
    private readonly PyModule _pl;
    private bool _disposed;

    private PolarsModule(PyModule pl)
    {
        _pl = pl;
    }

    // ── Factory ───────────────────────────────────────────────────────────

    /// <summary>
    /// Imports <c>polars</c> via <paramref name="interpreter"/> and returns a new <see cref="PolarsModule"/>.
    /// </summary>
    /// <param name="interpreter">A live interpreter created with <see cref="PyRuntime.CreateInterpreter"/>.</param>
    /// <exception cref="PyInteropException">Thrown when <c>polars</c> is not installed.</exception>
    public static PolarsModule Import(PyInterpreter interpreter)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        return new PolarsModule(interpreter.ImportModule("polars"));
    }

    // ── DataFrame creation ────────────────────────────────────────────────

    /// <summary>
    /// Creates a Polars DataFrame from a dictionary mapping column names to typed arrays.
    /// Each array is converted to a Python list via the TypeConverter and passed to
    /// <c>polars.DataFrame({"col": [...], ...})</c>.
    /// </summary>
    /// <param name="columns">Columns keyed by name. Supported value types: numeric arrays and string arrays.</param>
    public DataFrame FromColumns(IReadOnlyDictionary<string, Array> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var dict = new Dictionary<string, object?>(columns.Count);
        foreach (var (name, arr) in columns)
        {
            dict[name] = arr;
        }

        using var result = _pl.Call("DataFrame", dict);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>polars.read_csv(path)</c> and returns the resulting DataFrame.
    /// </summary>
    /// <param name="path">Path to the CSV file.</param>
    public DataFrame ReadCsv(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pl.Call("read_csv", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>polars.read_parquet(path)</c> and returns the resulting DataFrame.
    /// </summary>
    /// <param name="path">Path to the Parquet file.</param>
    public DataFrame ReadParquet(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pl.Call("read_parquet", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>polars.read_json(path)</c> and returns the resulting DataFrame.
    /// </summary>
    /// <remarks>
    /// The file must be a JSON array of records. Polars reads JSON Lines (NDJSON) with
    /// <c>read_ndjson</c>, which this method does not call.
    /// </remarks>
    /// <param name="path">Path to a JSON file.</param>
    public DataFrame ReadJson(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pl.Call("read_json", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Creates a Polars DataFrame from Arrow data: anything implementing the Arrow PyCapsule
    /// stream interface (<c>__arrow_c_stream__</c>), such as <see cref="ArrowExport.FromColumns"/>
    /// output or a <c>pyarrow.Table</c>, or a <c>pyarrow.RecordBatch</c>.
    /// </summary>
    /// <param name="arrowData">The Arrow data. A one-shot stream such as <c>ArrowExport</c>'s is consumed.</param>
    public DataFrame FromArrow(PyObject arrowData)
    {
        ArgumentNullException.ThrowIfNull(arrowData);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // pl.DataFrame(stream) rather than pl.from_arrow(stream), which warns that it will
        // return a Series for streams in Polars 2.
        using var result = HasAttr(arrowData, "__arrow_c_stream__")
            ? _pl.Call("DataFrame", arrowData)
            : _pl.Call("from_arrow", arrowData);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Stacks <paramref name="frames"/> vertically (<c>pl.concat(frames, how="vertical")</c>).
    /// They must have the same columns, in the same order, with the same types.
    /// </summary>
    /// <param name="frames">Polars frames, at least one.</param>
    public DataFrame Concat(params DataFrame[] frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentOutOfRangeException.ThrowIfZero(frames.Length);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var list = frames.Select(f => (object?)(f ?? throw new ArgumentException("A frame is null.", nameof(frames))).PyObj).ToList();
        using var result = _pl.Call("concat", [list], new Dictionary<string, object?> { ["how"] = "vertical" });
        return DataFrame.FromPyObject(result);
    }

    // ── Lazy queries ──────────────────────────────────────────────────────

    /// <summary>
    /// Starts a lazy query over a Parquet file, or a glob such as <c>data/*.parquet</c>
    /// (<c>pl.scan_parquet</c>). Only the columns and row groups the query needs are read.
    /// </summary>
    public LazyFrame ScanParquet(string path) => Scan("scan_parquet", path);

    /// <summary>Starts a lazy query over a CSV file or glob (<c>pl.scan_csv</c>).</summary>
    public LazyFrame ScanCsv(string path) => Scan("scan_csv", path);

    /// <summary>Starts a lazy query over a newline-delimited JSON file or glob (<c>pl.scan_ndjson</c>).</summary>
    public LazyFrame ScanNdjson(string path) => Scan("scan_ndjson", path);

    /// <summary>
    /// Runs a SQL query over <paramref name="tables"/>, each registered under its key
    /// (<c>pl.SQLContext(frames=...).execute(query)</c>), and returns it as a lazy query.
    /// </summary>
    public LazyFrame Sql(string query, IReadOnlyDictionary<string, LazyFrame> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        return Sql(query, tables.ToDictionary(kv => kv.Key, kv => (object?)(kv.Value ?? throw new ArgumentException($"Table '{kv.Key}' is null.", nameof(tables))).PyObj, StringComparer.Ordinal));
    }

    /// <summary>
    /// Runs a SQL query over Polars <paramref name="tables"/>, each registered under its key
    /// (<c>pl.SQLContext(frames=...).execute(query)</c>), and returns it as a lazy query.
    /// </summary>
    public LazyFrame Sql(string query, IReadOnlyDictionary<string, DataFrame> tables)
    {
        ArgumentNullException.ThrowIfNull(tables);
        return Sql(query, tables.ToDictionary(kv => kv.Key, kv => (object?)(kv.Value ?? throw new ArgumentException($"Table '{kv.Key}' is null.", nameof(tables))).PyObj, StringComparer.Ordinal));
    }

    private LazyFrame Sql(string query, Dictionary<string, object?> frames)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var context = _pl.Call("SQLContext", [], new Dictionary<string, object?> { ["frames"] = frames });
        using var execute = context.GetAttr("execute");
        return new LazyFrame(execute.Call(query));
    }

    private LazyFrame Scan(string function, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new LazyFrame(_pl.Call(function, path));
    }

    internal static bool HasAttr(PyObject obj, string name)
    {
        using var gil = new GilScope();
        return NativeMethods.PyObject_HasAttrString(obj.Handle, name) != 0;
    }

    // ── Underlying module access ──────────────────────────────────────────

    /// <summary>
    /// Returns the underlying <c>polars</c> module object for advanced operations.
    /// The returned <see cref="PyObject"/> is owned by this <see cref="PolarsModule"/>
    /// and must not be disposed by the caller.
    /// </summary>
    public PyObject Module
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _pl;
        }
    }

    // ── Disposal ──────────────────────────────────────────────────────────

    /// <summary>Releases the <c>polars</c> module reference.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pl.Dispose();
    }
}
