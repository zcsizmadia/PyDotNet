using PyDotNet.DataFrames.Internal;
using PyDotNet.Exceptions;
using PyDotNet.Types;

namespace PyDotNet.DataFrames;

/// <summary>
/// A Polars lazy query (<c>polars.LazyFrame</c>). Each method adds a step and returns a new
/// <see cref="LazyFrame"/>; nothing runs until <see cref="Collect"/>, when Polars optimizes
/// the whole plan (pushing filters and column selection down into the scan) and executes it.
/// </summary>
/// <remarks>
/// <para>
/// Start one with <see cref="PolarsModule.ScanParquet"/>, <see cref="PolarsModule.ScanCsv"/>,
/// <see cref="PolarsModule.ScanNdjson"/>, <see cref="DataFrame.Lazy"/> or
/// <see cref="PolarsModule.Sql(string, IReadOnlyDictionary{string, LazyFrame})"/>.
/// Every <see cref="LazyFrame"/> is owned by the caller; disposing one doesn't affect the
/// frames built from it.
/// </para>
/// <para>
/// Predicates and computed columns are Polars SQL expressions (<c>pl.sql_expr</c>), such as
/// <c>amount &gt; 100 AND region = 'EU'</c> or <c>price * quantity</c>.
/// </para>
/// </remarks>
public sealed class LazyFrame : IDisposable
{
    private readonly PyObject _obj;
    private bool _disposed;

    internal LazyFrame(PyObject obj)
    {
        _obj = obj;
    }

    /// <summary>Keeps only <paramref name="columns"/>, in that order (<c>select</c>).</summary>
    public LazyFrame Select(params string[] columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentOutOfRangeException.ThrowIfZero(columns.Length);
        return Step("select", [columns]);
    }

    /// <summary>
    /// Keeps the rows matching <paramref name="predicate"/>, a SQL expression such as
    /// <c>amount &gt; 100 AND region = 'EU'</c> (<c>filter(pl.sql_expr(predicate))</c>).
    /// </summary>
    public LazyFrame Filter(string predicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(predicate);
        using var expression = SqlExpr(predicate);
        return Step("filter", [expression]);
    }

    /// <summary>
    /// Adds or replaces the column <paramref name="name"/> with the SQL expression
    /// <paramref name="expression"/>, such as <c>price * quantity</c>
    /// (<c>with_columns(pl.sql_expr(expression).alias(name))</c>).
    /// </summary>
    public LazyFrame WithColumn(string name, string expression)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        using var sql = SqlExpr(expression);
        using var aliasFn = sql.GetAttr("alias");
        using var aliased = aliasFn.Call(name);
        return Step("with_columns", [aliased]);
    }

    /// <summary>
    /// Groups by <paramref name="keys"/> and aggregates (<c>group_by(keys, maintain_order=True).agg(...)</c>),
    /// with the same column naming as <see cref="DataFrameGroupBy.Agg"/>: the keys first, then
    /// one column per aggregation.
    /// </summary>
    public LazyFrame GroupByAgg(string[] keys, params DataFrameAggregation[] aggregations)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfZero(keys.Length);
        ArgumentNullException.ThrowIfNull(aggregations);
        ArgumentOutOfRangeException.ThrowIfZero(aggregations.Length);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var expressions = new PyObjectList(aggregations.Length);
        using var polars = DataFrame.ImportPolars();
        using var colFn = polars.GetAttr("col");
        foreach (var aggregation in aggregations)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(aggregation.Column, nameof(aggregations));
            using var column = colFn.Call(aggregation.Column);
            using var aggFn = column.GetAttr(aggregation.PolarsName);
            using var aggregated = aggFn.Call();
            using var aliasFn = aggregated.GetAttr("alias");
            expressions.Add(aliasFn.Call(aggregation.ResolvedAlias));
        }

        using var groupByFn = _obj.GetAttr("group_by");
        using var grouped = groupByFn.Call([keys], new Dictionary<string, object?> { ["maintain_order"] = true });
        using var aggFnAll = grouped.GetAttr("agg");
        return new LazyFrame(aggFnAll.Call([expressions]));
    }

    /// <summary>Joins with <paramref name="other"/> on the column <paramref name="on"/> (<c>join</c>).</summary>
    public LazyFrame Join(LazyFrame other, string on, DataFrameJoinType how = DataFrameJoinType.Inner)
    {
        ArgumentNullException.ThrowIfNull(other);
        ArgumentException.ThrowIfNullOrWhiteSpace(on);
        ObjectDisposedException.ThrowIf(other._disposed, other);

        var name = DataFrame.JoinTypeName(how, pandas: false);
        var kwargs = new Dictionary<string, object?> { ["on"] = on, ["how"] = name };
        if (name == "full")
        {
            kwargs["coalesce"] = true;
        }

        return Step("join", [other._obj], kwargs);
    }

    /// <summary>Sorts by <paramref name="keys"/> (<c>sort</c>).</summary>
    public LazyFrame Sort(params DataFrameSortKey[] keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfZero(keys.Length);
        var columns = keys.Select(k => k.Column).ToArray();
        var descending = keys.Select(k => (object?)k.Descending).ToArray();
        return Step("sort", [columns], new Dictionary<string, object?> { ["descending"] = descending });
    }

    /// <summary>Keeps the first <paramref name="n"/> rows (<c>limit</c>).</summary>
    public LazyFrame Limit(int n)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(n);
        return Step("limit", [n]);
    }

    /// <summary>The optimized query plan Polars would run (<c>explain()</c>), for checking what was pushed down.</summary>
    public string Explain()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("explain");
        using var plan = fn.Call();
        return plan.As<string>();
    }

    /// <summary>
    /// Runs the query and returns the result (<c>collect()</c>). Polars runs it in Rust without
    /// holding the GIL, so other Python work can proceed meanwhile.
    /// </summary>
    /// <param name="streaming">
    /// Run on Polars' streaming engine (<c>engine="streaming"</c>), which processes the input
    /// in batches and so handles data larger than memory. Needs a Polars version with that engine.
    /// </param>
    public DataFrame Collect(bool streaming = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("collect");
        using var result = streaming
            ? fn.Call([], new Dictionary<string, object?> { ["engine"] = "streaming" })
            : fn.Call();
        return DataFrame.FromPyObject(result);
    }

    /// <summary>
    /// Runs the query on a thread-pool thread and returns the result, keeping the caller's
    /// thread free. <paramref name="cancellationToken"/> is checked before the query starts;
    /// a query already running can't be stopped and completes in the background, and its
    /// result, which nobody will receive, is disposed.
    /// </summary>
    public Task<DataFrame> CollectAsync(bool streaming = false, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return WaitForCollect(Task.Run(() => Collect(streaming), cancellationToken), cancellationToken);
    }

    private static async Task<DataFrame> WaitForCollect(Task<DataFrame> collect, CancellationToken cancellationToken)
    {
        try
        {
            return await collect.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller has stopped waiting; the query hasn't stopped running. Release what it
            // collects, once it does, rather than leaving a frame of any size to a finalizer.
            _ = collect.ContinueWith(
                static task => task.Result.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }
    }

    /// <summary>
    /// Runs the query and writes the result to a Parquet file without collecting it in memory
    /// (<c>sink_parquet</c>), for results larger than memory.
    /// </summary>
    public void SinkParquet(string path) => Sink("sink_parquet", path);

    /// <summary>Runs the query and writes the result to a CSV file without collecting it in memory (<c>sink_csv</c>).</summary>
    public void SinkCsv(string path) => Sink("sink_csv", path);

    /// <summary>Returns the underlying <c>polars.LazyFrame</c>. Do not dispose it.</summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _obj;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _obj.Dispose();
    }

    internal PyObject PyObj
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _obj;
        }
    }

    private void Sink(string method, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr(method);
        using var _ = fn.Call(path);
    }

    private LazyFrame Step(string method, object?[] args, Dictionary<string, object?>? kwargs = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr(method);
        return new LazyFrame(kwargs is null ? fn.Call(args) : fn.Call(args, kwargs));
    }

    private static PyObject SqlExpr(string sql)
    {
        using var polars = DataFrame.ImportPolars();
        using var fn = polars.GetAttr("sql_expr");
        try
        {
            return fn.Call(sql);
        }
        catch (PythonException ex)
        {
            throw new ArgumentException($"Polars could not parse the SQL expression '{sql}': {ex.Message}", nameof(sql), ex);
        }
    }
}
