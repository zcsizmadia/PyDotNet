using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary><see cref="DataFrame.ToRecords{T}"/> (#204).</summary>
public sealed class ToRecordsTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    public sealed record Person(long Id, string? FirstName, double? Score);

    public enum Colour { Red, Green }

    public sealed class Item
    {
        public int Quantity { get; init; }

        public Colour Colour { get; set; }

        public Colour? Shade { get; set; }

        public string? Note { get; set; }

        public decimal Price { get; set; }

        public string Unmatched { get; set; } = "untouched";
    }

    public struct Point
    {
        public float X { get; set; }

        public float Y { get; set; }
    }

    public sealed record Happening(
        DateTime At, DateTimeOffset AtOffset, DateOnly Day, DateTime DayAsDateTime,
        TimeOnly Time, TimeSpan Took, DateTime? Missing);

    public sealed record Counted(int N);

    public sealed record Tiny(byte N);

    public sealed record Whole(int Score);

    public sealed record NeedsAge(string Name, int Age);

    private static List<T> Read<T>(string polars)
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate($"(lambda pl: {polars})(__import__('polars'))"));
        return df.ToRecords<T>();
    }

    [Test]
    public async Task Record_FromConstructor_MatchingSnakeCase_WithNulls()
    {
        var people = Read<Person>(
            "pl.DataFrame({'id': [1, 2, 3], 'first_name': ['Ann', None, 'Cy'], "
            + "'score': [1.5, None, 3.0], 'extra': [True, False, True]})");

        await Assert.That(people).IsEquivalentTo(new[]
        {
            new Person(1, "Ann", 1.5),
            new Person(2, null, null),
            new Person(3, "Cy", 3.0),
        });
    }

    [Test]
    public async Task Class_FromProperties_WithConversions()
    {
        var items = Read<Item>(
            "pl.DataFrame({'quantity': [1, 2], "
            + "'colour': pl.Series(['red', 'GREEN'], dtype=pl.Categorical), "
            + "'shade': pl.Series([1, None], dtype=pl.Int8), "
            + "'note': ['x', None], 'price': [1.25, 2.5]})");

        await Assert.That(items.Count).IsEqualTo(2);
        await Assert.That(items[0].Quantity).IsEqualTo(1);
        await Assert.That(items[0].Colour).IsEqualTo(Colour.Red);
        await Assert.That(items[1].Colour).IsEqualTo(Colour.Green);
        await Assert.That(items[0].Shade).IsEqualTo(Colour.Green);
        await Assert.That(items[1].Shade).IsNull();
        await Assert.That(items[1].Note).IsNull();
        await Assert.That(items[1].Price).IsEqualTo(2.5m);
        await Assert.That(items[0].Unmatched).IsEqualTo("untouched");
    }

    [Test]
    public async Task Struct_FromProperties()
    {
        var points = Read<Point>("pl.DataFrame({'x': [1.0, 2.5], 'Y': pl.Series([3.0, 4.0], dtype=pl.Float32)})");

        await Assert.That(points).IsEquivalentTo(new[] { new Point { X = 1f, Y = 3f }, new Point { X = 2.5f, Y = 4f } });
    }

    [Test]
    public async Task Temporal_Columns()
    {
        var events = Read<Happening>(
            "pl.DataFrame({"
            + "'at': pl.Series([0, 86_400_000_000]).cast(pl.Datetime('us', 'UTC')), "
            + "'at_offset': pl.Series([0, 1_500_000]).cast(pl.Datetime('us', 'UTC')), "
            + "'day': pl.Series([19782, 0], dtype=pl.Int32).cast(pl.Date), "
            + "'day_as_date_time': pl.Series([19782, 0], dtype=pl.Int32).cast(pl.Date), "
            + "'time': pl.Series([3_600_000_000_000, 0]).cast(pl.Time), "
            + "'took': pl.Series([1_000_000, 0]).cast(pl.Duration('us')), "
            + "'missing': pl.Series([None, 0], dtype=pl.Int64).cast(pl.Datetime('us'))})");

        var first = events[0];
        await Assert.That(first.At).IsEqualTo(DateTime.UnixEpoch);
        await Assert.That(first.At.Kind).IsEqualTo(DateTimeKind.Utc);
        await Assert.That(events[1].At).IsEqualTo(DateTime.UnixEpoch.AddDays(1));
        await Assert.That(events[1].AtOffset).IsEqualTo(DateTimeOffset.UnixEpoch.AddSeconds(1.5));
        await Assert.That(first.Day).IsEqualTo(new DateOnly(2024, 2, 29));
        await Assert.That(first.DayAsDateTime).IsEqualTo(new DateTime(2024, 2, 29));
        await Assert.That(first.Time).IsEqualTo(new TimeOnly(1, 0));
        await Assert.That(first.Took).IsEqualTo(TimeSpan.FromSeconds(1));
        await Assert.That(first.Missing).IsNull();
        await Assert.That(events[1].Missing).IsEqualTo(DateTime.UnixEpoch);
    }

    [Test]
    public async Task SeveralBatches_KeepRowOrder()
    {
        var rows = Read<Counted>(
            "pl.concat([pl.DataFrame({'n': [1, 2]}), pl.DataFrame({'n': [3]}), pl.DataFrame({'n': [4, 5]})], rechunk=False)");

        await Assert.That(rows.Select(r => r.N)).IsEquivalentTo(new[] { 1, 2, 3, 4, 5 });
    }

    [Test]
    public async Task EmptyFrame_GivesAnEmptyList()
    {
        var rows = Read<Counted>("pl.DataFrame({'n': pl.Series([], dtype=pl.Int64)})");

        await Assert.That(rows).IsEmpty();
    }

    [Test]
    public async Task Null_IntoNonNullableMember_Throws_NamingTheRow()
    {
        var ex = await Assert.That(() => Read<Counted>(
                "pl.concat([pl.DataFrame({'n': [1, 2]}), pl.DataFrame({'n': [3, None]})], rechunk=False)"))
            .Throws<InvalidOperationException>();

        await Assert.That(ex!.Message).Contains("Row 3 of column 'n' is null");
    }

    [Test]
    public async Task Overflow_Throws()
    {
        var ex = await Assert.That(() => Read<Tiny>("pl.DataFrame({'n': [1, 300]})")).Throws<OverflowException>();

        await Assert.That(ex!.Message).Contains("Row 1 of column 'n'");
    }

    [Test]
    public async Task FloatIntoInteger_IsRejected()
    {
        var ex = await Assert.That(() => Read<Whole>("pl.DataFrame({'score': [1.5]})")).Throws<InvalidOperationException>();

        await Assert.That(ex!.Message).Contains("Whole.Score");
    }

    [Test]
    public async Task TwoColumnsMatchingOneMember_IsAnError_UnlessOneIsExact()
    {
        var ex = await Assert.That(() => Read<Whole>("pl.DataFrame({'sco_re': [1], 'SCORE': [2]})"))
            .Throws<InvalidOperationException>();
        await Assert.That(ex!.Message).Contains("Both 'sco_re' and 'SCORE' match 'Score'");

        var exact = Read<Whole>("pl.DataFrame({'sco_re': [1], 'Score': [2]})");
        await Assert.That(exact[0].Score).IsEqualTo(2);
    }

    [Test]
    public async Task AsPyObject_IsTheUnderlyingFrame()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate("__import__('polars').DataFrame({'n': [1, 2]})"));
        using var height = interp.Evaluate("lambda f: f.height");
        using var rows = height.Call(df.AsPyObject());

        await Assert.That(rows.As<long>()).IsEqualTo(2L);
    }

    [Test]
    public async Task UnsatisfiableConstructor_NamesTheMissingParameter()
    {
        var ex = await Assert.That(() => Read<NeedsAge>("pl.DataFrame({'name': ['a']})")).Throws<InvalidOperationException>();

        await Assert.That(ex!.Message).Contains("'Age'");
    }
}
