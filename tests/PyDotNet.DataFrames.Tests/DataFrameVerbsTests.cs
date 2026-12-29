using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>
/// Concat, Unique, DropNulls, FillNull(string), Rename(mapping), WithColumn and FromArrow
/// (#206), each asserted to give the same answer on pandas and on Polars.
/// </summary>
public sealed class DataFrameVerbsTests
{
    private static async Task RequireAsync(string backend)
    {
        if (backend == "pandas")
        {
            await PythonEnvironment.SkipIfPandasUnavailableAsync();
        }
        else
        {
            await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        }
    }

    private static DataFrame Make(PyInterpreter interp, string backend, Dictionary<string, Array> columns)
    {
        if (backend == "pandas")
        {
            using var pd = PandasModule.Import(interp);
            return pd.FromColumns(columns);
        }

        using var pl = PolarsModule.Import(interp);
        return pl.FromColumns(columns);
    }

    private static DataFrame Concat(PyInterpreter interp, string backend, params DataFrame[] frames)
    {
        if (backend == "pandas")
        {
            using var pd = PandasModule.Import(interp);
            return pd.Concat(frames);
        }

        using var pl = PolarsModule.Import(interp);
        return pl.Concat(frames);
    }

    private static string Strings(DataFrame frame, string column)
    {
        using var series = frame[column];
        return string.Join(",", series.ToStringArray());
    }

    private static string Numbers(DataFrame frame, string column)
    {
        using var series = frame[column];
        return string.Join(",", series.ToArray<double>());
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task Concat_StacksRowsInOrder(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var a = Make(interp, backend, new() { ["k"] = new[] { "a", "b" }, ["v"] = new[] { 1.0, 2.0 } });
        using var b = Make(interp, backend, new() { ["k"] = new[] { "c" }, ["v"] = new[] { 3.0 } });

        using var both = Concat(interp, backend, a, b);

        await Assert.That(both.RowCount).IsEqualTo(3L);
        await Assert.That(Strings(both, "k")).IsEqualTo("a,b,c");
        await Assert.That(Numbers(both, "v")).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task Unique_KeepsTheFirstOfEachDuplicate_InOrder(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var frame = Make(interp, backend, new()
        {
            ["k"] = new[] { "b", "a", "b", "a", "c" },
            ["v"] = new[] { 1.0, 2.0, 1.0, 9.0, 3.0 },
        });

        using var allColumns = frame.Unique();
        using var byKey = frame.Unique("k");

        await Assert.That(Strings(allColumns, "k")).IsEqualTo("b,a,a,c");
        await Assert.That(Strings(byKey, "k")).IsEqualTo("b,a,c");
        await Assert.That(Numbers(byKey, "v")).IsEqualTo("1,2,3");
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task DropNulls_RemovesRowsWithNulls(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var frame = Make(interp, backend, new()
        {
            ["name"] = new[] { "ann", null, "cat", "dan" },
            ["team"] = new[] { "x", "y", null, "z" },
        });

        using var anyColumn = frame.DropNulls();
        using var nameOnly = frame.DropNulls("name");

        await Assert.That(Strings(anyColumn, "name")).IsEqualTo("ann,dan");
        await Assert.That(nameOnly.RowCount).IsEqualTo(3L);
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task FillNullString_FillsStringColumnsOnly(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var frame = Make(interp, backend, new()
        {
            ["name"] = new[] { "ann", null },
            ["score"] = new[] { 1.5, 2.5 },
        });

        using var filled = frame.FillNull("n/a");

        await Assert.That(Strings(filled, "name")).IsEqualTo("ann,n/a");
        await Assert.That(Numbers(filled, "score")).IsEqualTo("1.5,2.5");
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task Rename_WithAMapping_RenamesSeveralColumns(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var frame = Make(interp, backend, new()
        {
            ["a"] = new[] { 1.0 },
            ["b"] = new[] { 2.0 },
            ["c"] = new[] { 3.0 },
        });

        using var renamed = frame.Rename(new Dictionary<string, string> { ["a"] = "x", ["c"] = "z" });

        await Assert.That(string.Join(",", renamed.Columns)).IsEqualTo("x,b,z");
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task WithColumn_AddsOrReplaces_ByPosition(string backend)
    {
        await RequireAsync(backend);
        using var interp = PyRuntime.CreateInterpreter();
        using var frame = Make(interp, backend, new() { ["k"] = new[] { "a", "b", "c" }, ["v"] = new[] { 1.0, 2.0, 3.0 } });
        using var other = Make(interp, backend, new() { ["w"] = new[] { 10.0, 20.0, 30.0 } });

        // Sorted descending, so a pandas index would be 2,1,0: assigning by label would
        // reverse the values. WithColumn matches by position.
        using var sorted = other.Sort("w", descending: true);
        using var w = sorted["w"];
        using var added = frame.WithColumn("w", w);
        using var replaced = added.WithColumn("v", w);

        await Assert.That(string.Join(",", added.Columns)).IsEqualTo("k,v,w");
        await Assert.That(Numbers(added, "w")).IsEqualTo("30,20,10");
        await Assert.That(Numbers(replaced, "v")).IsEqualTo("30,20,10");
    }

    [Test]
    [Arguments("pandas")]
    [Arguments("polars")]
    public async Task FromArrow_ReadsAnArrowExportStream(string backend)
    {
        await RequireAsync(backend);
        if (backend == "pandas")
        {
            // pandas reads Arrow through pyarrow, from_arrow included.
            await PythonEnvironment.SkipIfPyArrowUnavailableAsync();
        }

        using var interp = PyRuntime.CreateInterpreter();
        using var exported = ArrowExport.FromColumns(new Dictionary<string, Array>
        {
            ["id"] = new long[] { 1, 2, 3 },
            ["name"] = new[] { "a", "b", "c" },
        });

        DataFrame frame;
        if (backend == "pandas")
        {
            using var pd = PandasModule.Import(interp);
            frame = pd.FromArrow(exported);
        }
        else
        {
            using var pl = PolarsModule.Import(interp);
            frame = pl.FromArrow(exported);
        }

        using (frame)
        {
            await Assert.That(frame.RowCount).IsEqualTo(3L);
            await Assert.That(Strings(frame, "name")).IsEqualTo("a,b,c");
            using var ids = frame["id"];
            await Assert.That(string.Join(",", ids.ToArray<long>())).IsEqualTo("1,2,3");
        }
    }
}
