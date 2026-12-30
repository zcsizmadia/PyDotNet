using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.DataFrames;

/// <summary>
/// Main entry point for Pandas interop.
/// Wraps a live <c>pandas</c> module, exposing typed DataFrame factory methods.
/// </summary>
/// <remarks>
/// <para>
/// Create an instance with <see cref="Import"/>:
/// <code>
/// using var interp = PyRuntime.CreateInterpreter();
/// using var pd = PandasModule.Import(interp);
/// using var df = pd.ReadCsv("data.csv");
/// </code>
/// </para>
/// <para>
/// Dispose the <see cref="PandasModule"/> only after all <see cref="DataFrame"/>
/// instances vended by it have been disposed.
/// </para>
/// </remarks>
public sealed class PandasModule : IDisposable
{
    private readonly PyModule _pd;
    private bool _disposed;

    private PandasModule(PyModule pd)
    {
        _pd = pd;
    }

    // ── Factory ───────────────────────────────────────────────────────────

    /// <summary>
    /// Imports <c>pandas</c> via <paramref name="interpreter"/> and returns a new <see cref="PandasModule"/>.
    /// </summary>
    /// <param name="interpreter">A live interpreter created with <see cref="PyRuntime.CreateInterpreter"/>.</param>
    /// <exception cref="PyInteropException">Thrown when <c>pandas</c> is not installed.</exception>
    public static PandasModule Import(PyInterpreter interpreter)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        return new PandasModule(interpreter.ImportModule("pandas"));
    }

    // ── DataFrame creation ────────────────────────────────────────────────

    /// <summary>
    /// Creates a Pandas DataFrame from a dictionary mapping column names to typed arrays.
    /// Each array is converted to a Python list via the TypeConverter and passed to
    /// <c>pandas.DataFrame({"col": [...], ...})</c>.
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

        using var result = _pd.Call("DataFrame", dict);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>pandas.read_csv(path)</c> and returns the resulting DataFrame.
    /// </summary>
    /// <param name="path">Path to the CSV file.</param>
    public DataFrame ReadCsv(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pd.Call("read_csv", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>pandas.read_csv</c> with <paramref name="options"/>: <c>sep</c>, <c>header</c>,
    /// <c>usecols</c>, <c>nrows</c> and <c>dtype</c>. Without a header, the columns are named
    /// <c>column_1</c>, <c>column_2</c>, and so on, as Polars names them, instead of 0, 1, ….
    /// </summary>
    /// <param name="path">Path to the CSV file.</param>
    /// <param name="options">The options; unset ones keep pandas' defaults.</param>
    public DataFrame ReadCsv(string path, CsvReadOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        options.Validate();

        var kwargs = new Dictionary<string, object?>();
        if (options.Separator is { } separator) { kwargs["sep"] = separator.ToString(); }
        if (options.NoHeader) { kwargs["header"] = null; }
        if (options.Columns is not null) { kwargs["usecols"] = options.Columns.ToArray(); }
        if (options.RowLimit is { } limit) { kwargs["nrows"] = limit; }
        if (options.ColumnTypes is not null)
        {
            var dtypes = new Dictionary<string, object?>();
            foreach (var (column, type) in options.ColumnTypes)
            {
                dtypes[column] = CsvReadOptions.PandasTypeName(type);
            }

            kwargs["dtype"] = dtypes;
        }

        using var result = _pd.Call("read_csv", [path], kwargs);
        if (!options.NoHeader)
        {
            return DataFrame.FromPyObject(result);
        }

        using var columns = result.GetAttr("columns");
        var names = new string[columns.Length];
        for (var i = 0; i < names.Length; i++)
        {
            names[i] = $"column_{i + 1}";
        }

        using var setAxis = result.GetAttr("set_axis");
        using var renamed = setAxis.Call([names], new Dictionary<string, object?> { ["axis"] = 1 });
        return DataFrame.FromPyObject(renamed);
    }

    /// <summary>Calls <c>pandas.read_json(path, lines=True)</c>: JSON Lines, one object per line.</summary>
    /// <param name="path">Path to the NDJSON file.</param>
    public DataFrame ReadNdjson(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pd.Call("read_json", [path], new Dictionary<string, object?> { ["lines"] = true });
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>pandas.read_feather(path)</c>: an Arrow IPC (Feather v2) file, such as one
    /// written by <see cref="DataFrame.WriteIpc"/> from either backend. Requires <c>pyarrow</c>.
    /// </summary>
    /// <param name="path">Path to the IPC file.</param>
    public DataFrame ReadIpc(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pd.Call("read_feather", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>pandas.read_parquet(path)</c> and returns the resulting DataFrame.
    /// Requires <c>pyarrow</c> or <c>fastparquet</c> to be installed.
    /// </summary>
    /// <param name="path">Path to the Parquet file.</param>
    public DataFrame ReadParquet(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pd.Call("read_parquet", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Calls <c>pandas.read_json(path)</c> and returns the resulting DataFrame.
    /// </summary>
    /// <param name="path">Path to the JSON file.</param>
    public DataFrame ReadJson(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var result = _pd.Call("read_json", path);
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Creates a pandas DataFrame from Arrow data: anything implementing the Arrow PyCapsule
    /// stream interface (<c>__arrow_c_stream__</c>), such as <see cref="ArrowExport.FromColumns"/>
    /// output or a <c>pyarrow.Table</c>.
    /// </summary>
    /// <remarks>
    /// Uses <c>pandas.DataFrame.from_arrow</c> (pandas 3), or <c>pyarrow.table(data).to_pandas()</c>
    /// on older pandas. Either way pandas reads Arrow through <c>pyarrow</c>, which must be
    /// installed.
    /// </remarks>
    /// <param name="arrowData">The Arrow data. A one-shot stream such as <c>ArrowExport</c>'s is consumed.</param>
    public DataFrame FromArrow(PyObject arrowData)
    {
        ArgumentNullException.ThrowIfNull(arrowData);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var frameType = _pd.GetAttr("DataFrame");
        if (PolarsModule.HasAttr(frameType, "from_arrow"))
        {
            using var fromArrow = frameType.GetAttr("from_arrow");
            using var result = fromArrow.Call(arrowData);
            return DataFrame.FromPyObject(result);
        }

        using var pyarrow = PyObject.FromNewReference(ImportOrThrow("pyarrow"));
        using var table = pyarrow.GetAttr("table");
        using var arrowTable = table.Call(arrowData);
        using var toPandas = arrowTable.GetAttr("to_pandas");
        using var frame = toPandas.Call();
        return DataFrame.FromPyObject(frame);
    }

    /// <summary>
    /// Stacks <paramref name="frames"/> vertically (<c>pd.concat(frames, ignore_index=True)</c>),
    /// with a fresh 0-based index. Columns are matched by name; one missing from a frame is
    /// filled with nulls.
    /// </summary>
    /// <param name="frames">pandas frames, at least one.</param>
    public DataFrame Concat(params DataFrame[] frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentOutOfRangeException.ThrowIfZero(frames.Length);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var list = frames.Select(f => (object?)(f ?? throw new ArgumentException("A frame is null.", nameof(frames))).PyObj).ToList();
        using var result = _pd.Call("concat", [list], new Dictionary<string, object?> { ["ignore_index"] = true });
        return DataFrame.FromPyObject(result);
    }

    private static IntPtr ImportOrThrow(string name)
    {
        using var gil = new GilScope();
        var module = NativeMethods.PyImport_ImportModule(name);
        if (module == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return module;
    }

    // ── Underlying module access ───────────────────────────────────────────

    /// <summary>
    /// Returns the underlying <c>pandas</c> module object for advanced operations.
    /// The returned <see cref="PyObject"/> is owned by this <see cref="PandasModule"/>
    /// and must not be disposed by the caller.
    /// </summary>
    public PyObject Module
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _pd;
        }
    }

    // ── Disposal ──────────────────────────────────────────────────────────

    /// <summary>Releases the <c>pandas</c> module reference.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pd.Dispose();
    }
}
