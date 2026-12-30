using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>Dates, timestamps, times and durations in the Arrow batch path (#202).</summary>
public sealed class ArrowTemporalTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    // 2024-02-29T13:14:15.1234567 as microseconds since the epoch, and as nanoseconds with
    // one extra nanosecond digit that must round down; a pre-1970 value; and a null. Built by
    // casting integers: polars 1.43 on Python 3.15 can't build frames from datetime objects.
    private const long Micros = 1_709_212_455_123_456;
    private static readonly string Frame = $$"""
        (lambda pl: pl.DataFrame({
            'ts': [{{Micros}}, -1, None],
            'tsn': [{{Micros}}789, -150, None],
            'utc': [{{Micros}}, 0, None],
            'd': [19_782, -1, None],
            't': [47_655_123_456_789, 0, None],
            'dur': [3_600_000_005, -1, None],
        }).with_columns(
            pl.col('ts').cast(pl.Datetime('us')),
            pl.col('tsn').cast(pl.Datetime('ns')),
            pl.col('utc').cast(pl.Datetime('us', 'Europe/Budapest')),
            pl.col('d').cast(pl.Date),
            pl.col('t').cast(pl.Time),
            pl.col('dur').cast(pl.Duration('us')),
        ))(__import__('polars'))
        """;

    private static readonly DateTime Instant = new(2024, 2, 29, 13, 14, 15, 123, 456, DateTimeKind.Unspecified);

    private static async Task ForEachBatch(string expression, Func<RecordBatch, Task> check)
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate(expression));
        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            await check(batch);
        }
    }

    [Test]
    public async Task Schema_ReportsTemporalTypes_AndTheTimeZone()
    {
        await ForEachBatch(Frame, async batch =>
        {
            var types = batch.Schema.ToDictionary(c => c.Name);
            await Assert.That(types["ts"].DType).IsEqualTo(ColumnDType.Timestamp);
            await Assert.That(types["ts"].TimeZone).IsNull();
            await Assert.That(types["utc"].TimeZone).IsEqualTo("Europe/Budapest");
            await Assert.That(types["d"].DType).IsEqualTo(ColumnDType.Date);
            await Assert.That(types["t"].DType).IsEqualTo(ColumnDType.Time);
            await Assert.That(types["dur"].DType).IsEqualTo(ColumnDType.Duration);
            await Assert.That(types["d"].TimeZone).IsNull();
        });
    }

    [Test]
    public async Task Timestamps_ReadAsDateTime_WithKindAndFlooredNanoseconds()
    {
        await ForEachBatch(Frame, async batch =>
        {
            var wall = batch.GetDateTimeColumn("ts");
            var nanos = batch.GetNullableColumn<DateTime>("tsn");
            var utc = batch.GetNullableColumn<DateTime>("utc");

            await Assert.That(wall[0]).IsEqualTo(Instant);
            await Assert.That(wall[0].Kind).IsEqualTo(DateTimeKind.Unspecified);
            await Assert.That(wall[1]).IsEqualTo(DateTime.UnixEpoch.AddTicks(-10));
            await Assert.That(wall[2]).IsEqualTo(default(DateTime));
            await Assert.That(nanos[0]).IsEqualTo(Instant.AddTicks(7));       // ...456789 ns -> 4567 ticks
            await Assert.That(nanos[1]).IsEqualTo(DateTime.UnixEpoch.AddTicks(-2)); // -150 ns floors to -2 ticks
            await Assert.That(nanos[2]).IsNull();
            await Assert.That(utc[0]!.Value.Kind).IsEqualTo(DateTimeKind.Utc);
            await Assert.That(utc[0]!.Value.Ticks).IsEqualTo(Instant.Ticks);
            await Assert.That(utc[1]).IsEqualTo(DateTime.UnixEpoch);
        });
    }

    [Test]
    public async Task DatesTimesAndDurations_Convert()
    {
        await ForEachBatch(Frame, async batch =>
        {
            await Assert.That(batch.GetDateColumn("d"))
                .IsEquivalentTo(new[] { new DateOnly(2024, 2, 29), new DateOnly(1969, 12, 31), default });
            await Assert.That(batch.GetNullableColumn<TimeOnly>("t"))
                .IsEquivalentTo(new TimeOnly?[] { new TimeOnly(13, 14, 15, 123, 456).Add(TimeSpan.FromTicks(7)), TimeOnly.MinValue, null });
            await Assert.That(batch.GetDurationColumn("dur"))
                .IsEquivalentTo(new[] { TimeSpan.FromHours(1) + TimeSpan.FromTicks(50), TimeSpan.FromTicks(-10), TimeSpan.Zero });
            await Assert.That(batch.GetNullableColumn<TimeSpan>("dur")[2]).IsNull();
        });
    }

    [Test]
    public async Task OtherUnits_Date64Time32AndSeconds()
    {
        await PythonEnvironment.SkipIfPyArrowUnavailableAsync();
        // A pyarrow table, read as is: Polars would convert date64 to date32 and time32 to
        // time64 on the way in.
        const string table = """
            (lambda pa: pa.table({
                'd64': pa.array([86_400_000 * 3, -1], pa.date64()),
                't32': pa.array([3_723, 0], pa.time32('s')),
                'tms': pa.array([3_723_004, 0], pa.time32('ms')),
                'tss': pa.array([60, -1], pa.timestamp('s', tz='UTC')),
            }))(__import__('pyarrow'))
            """;

        using var interp = PyRuntime.CreateInterpreter();
        using var arrow = PyArrowTable.FromPyObject(interp.Evaluate(table));   // takes ownership
        using var reader = arrow.ToArrowBatches();
        foreach (var batch in reader)
        {
            await Assert.That(batch.GetDateColumn("d64"))
                .IsEquivalentTo(new[] { new DateOnly(1970, 1, 4), new DateOnly(1969, 12, 31) });
            await Assert.That(batch.GetTimeColumn("t32")[0]).IsEqualTo(new TimeOnly(1, 2, 3));
            await Assert.That(batch.GetTimeColumn("tms")[0]).IsEqualTo(new TimeOnly(1, 2, 3, 4));
            await Assert.That(batch.GetDateTimeColumn("tss")[0]).IsEqualTo(DateTime.UnixEpoch.AddMinutes(1));
            await Assert.That(batch.GetDateTimeColumn("tss")[1]).IsEqualTo(DateTime.UnixEpoch.AddSeconds(-1));
        }
    }

    [Test]
    public async Task WrongTemporalReader_Throws()
    {
        await ForEachBatch(Frame, async batch =>
        {
            await Assert.That(() => batch.GetDateColumn("ts")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetDateTimeColumn("d")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetNullableColumn<TimeSpan>("t")).Throws<InvalidOperationException>();
            await Assert.That(batch.GetColumn<long>("ts")[0]).IsEqualTo(Micros);   // raw storage still reads
        });
    }
}
