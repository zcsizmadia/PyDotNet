using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>Pivot and Melt, with the same result on both backends (#206).</summary>
public sealed class PivotMeltTests
{
    private static readonly string[] Regions = ["US", "EU", "US", "EU", "EU"];
    private static readonly string[] Quarters = ["q2", "q1", "q1", "q2", "q1"];
    private static readonly double[] Amounts = [4, 1, 3, 2, 5];
    private static readonly long[] Years = [2025, 2024, 2025, 2024, 2024];
    private static readonly long[] Ids = [1, 2];
    private static readonly double[] Xs = [1, 2];
    private static readonly double[] Ys = [3, 4];
    private static readonly string[] Wide = ["region", "q1", "q2"];
    private static readonly string[] ById = ["id"];
    private static readonly string[] OnlyX = ["x"];

    private static Dictionary<string, Array> Sales => new()
    {
        ["region"] = Regions,
        ["quarter"] = Quarters,
        ["amount"] = Amounts,
        ["year"] = Years,
    };

    private static Dictionary<string, Array> Measures => new() { ["id"] = Ids, ["x"] = Xs, ["y"] = Ys };

    private static string Column(DataFrame frame, string name)
    {
        using var series = frame[name];
        return string.Join(",", series.ToStringArray());
    }

    private static double Total(DataFrame frame, string name)
    {
        using var series = frame[name];
        return series.Sum();
    }

    private static async Task CheckPivotAndMelt(Func<IReadOnlyDictionary<string, Array>, DataFrame> create)
    {
        using var sales = create(Sales);
        using var summed = sales.Pivot("region", "quarter", "amount", "sum");
        using var counted = sales.Pivot("region", "quarter", "amount", "count");
        using var byYear = sales.Pivot("region", "year", "amount", "first");

        await Assert.That(summed.Columns).IsEquivalentTo(Wide);
        await Assert.That(Column(summed, "region")).IsEqualTo("EU,US");
        await Assert.That(Total(summed, "q1")).IsEqualTo(9d);   // EU 1+5, US 3
        await Assert.That(Total(summed, "q2")).IsEqualTo(6d);   // EU 2, US 4
        await Assert.That(Total(counted, "q1")).IsEqualTo(3d);

        // Integer pivot values become text column names; a missing combination is null.
        await Assert.That(byYear.Columns).IsEquivalentTo(new[] { "region", "2024", "2025" });
        await Assert.That(byYear.RowCount).IsEqualTo(2L);
        await Assert.That(Total(byYear, "2024")).IsEqualTo(1d);  // EU only
        await Assert.That(Total(byYear, "2025")).IsEqualTo(4d);  // US only

        using var measures = create(Measures);
        using var all = measures.Melt(ById, variableName: "var", valueName: "val");
        using var some = measures.Melt(ById, OnlyX);

        await Assert.That(all.Columns).IsEquivalentTo(new[] { "id", "var", "val" });
        await Assert.That(Column(all, "id")).IsEqualTo("1,2,1,2");
        await Assert.That(Column(all, "var")).IsEqualTo("x,x,y,y");
        await Assert.That(Total(all, "val")).IsEqualTo(10d);
        await Assert.That(some.RowCount).IsEqualTo(2L);
        await Assert.That(some.Columns).IsEquivalentTo(new[] { "id", "variable", "value" });
    }

    [Test]
    public async Task Polars_PivotAndMelt()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        await CheckPivotAndMelt(pl.FromColumns);
    }

    [Test]
    public async Task Pandas_PivotAndMelt()
    {
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pd = PandasModule.Import(interp);
        await CheckPivotAndMelt(pd.FromColumns);
    }

    [Test]
    public async Task Pivot_RejectsAnUnknownAggregate()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var sales = pl.FromColumns(Sales);

        await Assert.That(() => sales.Pivot("region", "quarter", "amount", "average"))
            .Throws<ArgumentException>();
    }

    // Each aggregate over k=[1,1,2,3,3], c=[a,a,b,a,b], v=[null,5,3,null,4], as the a and b
    // columns, k=1..3 each: nulls are skipped, a missing combination is null, and an all-null
    // group is null, or 0 for sum and count. pandas' pivot_table semantics, on both backends.
    private static readonly (string Aggregate, string Cells)[] NullCases =
    [
        ("first", "5,null,null;null,3,4"),
        ("last", "5,null,null;null,3,4"),
        ("sum", "5,null,0;null,3,4"),
        ("mean", "5,null,null;null,3,4"),
        ("median", "5,null,null;null,3,4"),
        ("min", "5,null,null;null,3,4"),
        ("max", "5,null,null;null,3,4"),
        ("count", "1,null,0;null,1,1"),
    ];

    private const string NullFrameSetup = """
        import math as _pdn_math
        _pdn_null_rows = dict(k=[1, 1, 2, 3, 3], c=["a", "a", "b", "a", "b"], v=[None, 5.0, 3.0, None, 4.0])

        def _pdn_cells(frame):
            def cell(value):
                if value is None or (isinstance(value, float) and _pdn_math.isnan(value)):
                    return "null"
                return f"{float(value):g}"
            return ";".join(",".join(cell(v) for v in list(frame[c])) for c in ("a", "b"))
        """;

    private static async Task CheckPivotNulls(PyInterpreter interp, string frameExpression)
    {
        interp.Execute(NullFrameSetup);
        using var raw = interp.Evaluate(frameExpression);
        using var frame = DataFrame.FromPyObject(raw);
        using var cells = interp.Evaluate("_pdn_cells");
        foreach (var (aggregate, expected) in NullCases)
        {
            using var pivoted = frame.Pivot("k", "c", "v", aggregate);
            using var text = cells.Call(pivoted.AsPyObject());
            await Assert.That($"{aggregate}: {text.As<string>()}").IsEqualTo($"{aggregate}: {expected}");
        }
    }

    [Test]
    public async Task Polars_Pivot_NullsAndMissingCombinations_MatchPandas()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        await CheckPivotNulls(interp, "__import__('polars').DataFrame(_pdn_null_rows)");
    }

    [Test]
    public async Task Pandas_Pivot_NullsAndMissingCombinations()
    {
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        await CheckPivotNulls(interp, "__import__('pandas').DataFrame(_pdn_null_rows)");
    }
}
