using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>Polars LazyFrame: scans, lazy steps, Collect/CollectAsync, sinks and SQL (#205).</summary>
public sealed class LazyFrameTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    private static readonly string[] Regions = ["EU", "US", "EU", "APAC", "US", "EU"];
    private static readonly double[] Amounts = [100, 250, 40, 300, 75, 500];
    private static readonly long[] Ids = [1, 2, 3, 4, 5, 6];

    private static DataFrame Sales(PolarsModule pl) => pl.FromColumns(new Dictionary<string, Array>
    {
        ["id"] = Ids,
        ["region"] = Regions,
        ["amount"] = Amounts,
    });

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
    public async Task LazyChain_FiltersComputesGroupsAndSorts()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var sales = Sales(pl);

        using var lazy = sales.Lazy();
        using var big = lazy.Filter("amount >= 75");
        using var taxed = big.WithColumn("gross", "amount * 2");
        using var grouped = taxed.GroupByAgg(["region"], DataFrameAggregation.Sum("gross", "total"));
        using var sorted = grouped.Sort(new DataFrameSortKey("total", Descending: true));
        using var top = sorted.Limit(2);
        using var result = top.Collect();

        await Assert.That(string.Join(",", result.Columns)).IsEqualTo("region,total");
        await Assert.That(Strings(result, "region")).IsEqualTo("EU,US");
        await Assert.That(Numbers(result, "total")).IsEqualTo("1200,650");
    }

    [Test]
    public async Task ScanParquet_PushesTheFilterIntoTheScan_AndSinks()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        var dir = Directory.CreateTempSubdirectory("pdn-lazy-").FullName;
        try
        {
            var parquet = Path.Combine(dir, "sales.parquet");
            using (var sales = Sales(pl))
            {
                sales.ToParquet(parquet);
            }

            using var scan = pl.ScanParquet(parquet);
            using var eu = scan.Filter("region = 'EU'");
            using var amounts = eu.Select("id", "amount");
            var plan = amounts.Explain();
            using var result = amounts.Collect();

            var csv = Path.Combine(dir, "eu.csv");
            amounts.SinkCsv(csv);
            using var back = pl.ScanCsv(csv);
            using var reread = back.Collect();

            await Assert.That(plan).Contains("Parquet", StringComparison.OrdinalIgnoreCase);
            await Assert.That(Numbers(result, "amount")).IsEqualTo("100,40,500");
            await Assert.That(string.Join(",", result.Columns)).IsEqualTo("id,amount");
            await Assert.That(reread.RowCount).IsEqualTo(3L);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ScanNdjson_AndJoin()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        var dir = Directory.CreateTempSubdirectory("pdn-lazy-").FullName;
        try
        {
            var ndjson = Path.Combine(dir, "regions.ndjson");
            File.WriteAllLines(ndjson, ["{\"region\":\"EU\",\"name\":\"Europe\"}", "{\"region\":\"US\",\"name\":\"United States\"}"]);

            using var sales = Sales(pl);
            using var lazySales = sales.Lazy();
            using var names = pl.ScanNdjson(ndjson);
            using var joined = lazySales.Join(names, "region", DataFrameJoinType.Left);
            using var ordered = joined.Sort(new DataFrameSortKey("id"));
            using var result = ordered.Collect();

            await Assert.That(result.RowCount).IsEqualTo(6L);
            await Assert.That(Strings(result, "name")).IsEqualTo("Europe,United States,Europe,None,United States,Europe");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task CollectAsync_ReturnsTheResult_AndHonoursAnAlreadyCancelledToken()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var sales = Sales(pl);
        using var lazy = sales.Lazy();
        using var eu = lazy.Filter("region = 'EU'");

        using var result = await eu.CollectAsync();
        using var streamed = eu.Collect(streaming: true);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.That(result.RowCount).IsEqualTo(3L);
        await Assert.That(streamed.RowCount).IsEqualTo(3L);
        await Assert.That(async () => await eu.CollectAsync(cancellationToken: cancelled.Token)).Throws<OperationCanceledException>();
    }

    [Test]
    public async Task Sql_QueriesRegisteredFrames()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var sales = Sales(pl);

        using var query = pl.Sql(
            "SELECT region, SUM(amount) AS total FROM sales GROUP BY region ORDER BY total DESC",
            new Dictionary<string, DataFrame> { ["sales"] = sales });
        using var result = query.Collect();

        await Assert.That(Strings(result, "region")).IsEqualTo("EU,US,APAC");
        await Assert.That(Numbers(result, "total")).IsEqualTo("640,325,300");
    }

    [Test]
    public async Task Filter_WithInvalidSql_ThrowsArgumentException()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var sales = Sales(pl);
        using var lazy = sales.Lazy();

        await Assert.That(() => lazy.Filter("amount >>> 3")).Throws<ArgumentException>();
    }

    [Test]
    public async Task Lazy_OnAPandasFrame_IsNotSupported()
    {
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pd = PandasModule.Import(interp);
        using var frame = pd.FromColumns(new Dictionary<string, Array> { ["a"] = Amounts });

        await Assert.That(() => frame.Lazy()).Throws<NotSupportedException>();
    }
}
