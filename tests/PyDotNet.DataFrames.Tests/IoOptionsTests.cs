using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>CSV read options, NDJSON and Arrow IPC on both backends (#206).</summary>
public sealed class IoOptionsTests
{
    private const string Semicolons = "a;b;c\n1;x;2.5\n2;y;3.5\n3;z;4.5\n";
    private const string NoHeader = "1;x\n2;y\n";
    private static readonly string[] AB = ["a", "b"];
    private static readonly string[] Generated = ["column_1", "column_2"];
    private static readonly long[] Ids = [1, 2, 3];
    private static readonly string[] Names = ["x", "y", "z"];

    private static readonly CsvReadOptions Picky = new()
    {
        Separator = ';',
        Columns = AB,
        RowLimit = 2,
        ColumnTypes = new Dictionary<string, string> { ["a"] = "float64" },
    };

    private static string TempFile(string extension, string? contents = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pydotnet-io-{Guid.NewGuid():N}{extension}");
        if (contents is not null)
        {
            File.WriteAllText(path, contents);
        }

        return path;
    }

    private static string Column(DataFrame frame, string name)
    {
        using var series = frame[name];
        return string.Join(",", series.ToStringArray());
    }

    private static DataFrame Sample(PolarsModule pl) => pl.FromColumns(new Dictionary<string, Array> { ["id"] = Ids, ["name"] = Names });

    private static DataFrame Sample(PandasModule pd) => pd.FromColumns(new Dictionary<string, Array> { ["id"] = Ids, ["name"] = Names });

    [Test]
    public async Task Polars_ReadCsv_AppliesEveryOption()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        var path = TempFile(".csv", Semicolons);
        var bare = TempFile(".csv", NoHeader);
        try
        {
            using var frame = pl.ReadCsv(path, Picky);
            using var unnamed = pl.ReadCsv(bare, new CsvReadOptions { Separator = ';', HasHeader = false });

            await Assert.That(frame.Columns).IsEquivalentTo(AB);
            await Assert.That(Column(frame, "a")).IsEqualTo("1.0,2.0");
            await Assert.That(unnamed.Columns).IsEquivalentTo(Generated);
            await Assert.That(unnamed.RowCount).IsEqualTo(2L);
        }
        finally
        {
            File.Delete(path);
            File.Delete(bare);
        }
    }

    [Test]
    public async Task Pandas_ReadCsv_AppliesEveryOption_AndNamesHeaderlessColumnsLikePolars()
    {
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pd = PandasModule.Import(interp);
        var path = TempFile(".csv", Semicolons);
        var bare = TempFile(".csv", NoHeader);
        try
        {
            using var frame = pd.ReadCsv(path, Picky);
            using var unnamed = pd.ReadCsv(bare, new CsvReadOptions { Separator = ';', HasHeader = false });

            await Assert.That(frame.Columns).IsEquivalentTo(AB);
            await Assert.That(Column(frame, "a")).IsEqualTo("1.0,2.0");
            await Assert.That(unnamed.Columns).IsEquivalentTo(Generated);
            await Assert.That(Column(unnamed, "column_2")).IsEqualTo("x,y");
        }
        finally
        {
            File.Delete(path);
            File.Delete(bare);
        }
    }

    [Test]
    public async Task ReadCsv_RejectsNamedColumnsWithoutAHeader_AndUnknownTypes()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);

        await Assert.That(() => pl.ReadCsv("unused.csv", new CsvReadOptions { HasHeader = false, Columns = AB }))
            .Throws<ArgumentException>();
        await Assert.That(() => pl.ReadCsv("unused.csv", new CsvReadOptions { ColumnTypes = new Dictionary<string, string> { ["a"] = "decimal" } }))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Polars_NdjsonAndIpc_RoundTrip()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        var ndjson = TempFile(".ndjson");
        var ipc = TempFile(".arrow");
        try
        {
            using var frame = Sample(pl);
            frame.WriteNdjson(ndjson);
            frame.WriteIpc(ipc);
            using var fromJson = pl.ReadNdjson(ndjson);
            using var fromIpc = pl.ReadIpc(ipc);

            await Assert.That(File.ReadAllLines(ndjson).Length).IsEqualTo(3);
            await Assert.That(Column(fromJson, "name")).IsEqualTo("x,y,z");
            await Assert.That(Column(fromIpc, "id")).IsEqualTo("1,2,3");
        }
        finally
        {
            File.Delete(ndjson);
            File.Delete(ipc);
        }
    }

    [Test]
    public async Task Pandas_Ndjson_RoundTrips()
    {
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pd = PandasModule.Import(interp);
        var ndjson = TempFile(".ndjson");
        try
        {
            using var frame = Sample(pd);
            frame.WriteNdjson(ndjson);
            using var back = pd.ReadNdjson(ndjson);

            await Assert.That(File.ReadAllLines(ndjson).Length).IsEqualTo(3);
            await Assert.That(Column(back, "name")).IsEqualTo("x,y,z");
        }
        finally
        {
            File.Delete(ndjson);
        }
    }

    [Test]
    public async Task Ipc_CrossesBetweenBackends_EvenFromAFilteredPandasFrame()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        await PythonEnvironment.SkipIfPandasUnavailableAsync();
        await PythonEnvironment.SkipIfPyArrowUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pl = PolarsModule.Import(interp);
        using var pd = PandasModule.Import(interp);
        var fromPandas = TempFile(".arrow");
        var fromPolars = TempFile(".arrow");
        try
        {
            using var pandasFrame = Sample(pd);
            using var filtered = pandasFrame.Query("id > 1");
            filtered.WriteIpc(fromPandas);
            using var polarsFrame = Sample(pl);
            polarsFrame.WriteIpc(fromPolars);

            using var inPolars = pl.ReadIpc(fromPandas);
            using var inPandas = pd.ReadIpc(fromPolars);

            await Assert.That(Column(inPolars, "id")).IsEqualTo("2,3");
            await Assert.That(Column(inPandas, "name")).IsEqualTo("x,y,z");
        }
        finally
        {
            File.Delete(fromPandas);
            File.Delete(fromPolars);
        }
    }
}
