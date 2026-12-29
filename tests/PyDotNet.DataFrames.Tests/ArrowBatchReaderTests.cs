using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

public sealed class ArrowBatchReaderTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    private static DataFrame MakePolarsFrame(PyInterpreter interp)
    {
        using var pl = PolarsModule.Import(interp);
        return pl.FromColumns(new Dictionary<string, Array>
        {
            ["id"]    = new long[]   { 1L, 2L, 3L },
            ["value"] = new double[] { 1.5, 2.5, 3.5 },
        });
    }

    // ── ToArrowBatches ────────────────────────────────────────────────────

    [Test]
    public async Task ToArrowBatches_Polars_ReturnsAtLeastOneBatch()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        int batchCount = 0;
        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            batchCount++;
            await Assert.That(batch.RowCount).IsGreaterThan(0L);
        }

        await Assert.That(batchCount).IsGreaterThan(0);
    }

    // ── GetColumn<T> ──────────────────────────────────────────────────────

    [Test]
    public async Task GetColumn_Int64_CorrectValues()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            var ids = batch.GetColumn<long>("id").ToArray(); // copy before await
            await Assert.That(ids.Length).IsEqualTo(3);
            await Assert.That(ids[0]).IsEqualTo(1L);
            await Assert.That(ids[1]).IsEqualTo(2L);
            await Assert.That(ids[2]).IsEqualTo(3L);
        }
    }

    [Test]
    public async Task GetColumn_Double_CorrectValues()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            var vals = batch.GetColumn<double>("value").ToArray(); // copy before await
            await Assert.That(vals.Length).IsEqualTo(3);
            await Assert.That(vals[0]).IsEqualTo(1.5);
        }
    }

    // ── Schema ────────────────────────────────────────────────────────────

    [Test]
    public async Task Schema_ContainsAllColumns()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        using var reader = df.ToArrowBatches();

        await Assert.That(reader.Schema.Count).IsEqualTo(2);
        await Assert.That(reader.Schema[0].Name).IsEqualTo("id");
        await Assert.That(reader.Schema[1].Name).IsEqualTo("value");
    }

    // ── GetColumn — missing column ─────────────────────────────────────────

    [Test]
    public void GetColumn_MissingColumn_ThrowsKeyNotFoundException()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            Assert.Throws<KeyNotFoundException>(() => batch.GetColumn<int>("nonexistent"));
        }
    }

    // ── Polars strings (#195) ─────────────────────────────────────────────

    private const string LongText = "longer than the twelve bytes a view holds inline";

    [Test]
    public async Task GetStringColumn_PolarsStrings_ReadsTheViewLayout()
    {
        // Polars exports strings as string_view ("vu"): short values inline in the view,
        // longer ones in a data buffer. Nulls come back as empty strings.
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate(
            $"__import__('polars').DataFrame({{'s': ['a', None, '{LongText}']}})"));

        using var reader = df.ToArrowBatches();
        await Assert.That(reader.Schema[0].DType).IsEqualTo(ColumnDType.StringView);

        var values = new List<string>();
        foreach (var batch in reader)
        {
            values.AddRange(batch.GetStringColumn("s"));
        }

        await Assert.That(string.Join("|", values)).IsEqualTo($"a||{LongText}");
    }

    [Test]
    public async Task GetStringColumn_SlicedPolarsStrings_HonoursTheOffset()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate(
            $"__import__('polars').DataFrame({{'s': ['x', None, '{LongText}', 'z']}}).slice(1, 2)"));

        var values = new List<string>();
        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            values.AddRange(batch.GetStringColumn("s"));
        }

        await Assert.That(string.Join("|", values)).IsEqualTo($"|{LongText}");
    }

    // ── GetColumn<T> type checks (#195) ───────────────────────────────────

    [Test]
    public async Task GetColumn_WrongElementType_ThrowsNamingTheRightOne()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = MakePolarsFrame(interp);

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            // Used to reinterpret the int64 buffer as int32 values.
            var ex = Assert.Throws<InvalidOperationException>(() => batch.GetColumn<int>("id"));
            await Assert.That(ex!.Message).Contains("GetColumn<Int64>");
        }
    }

    [Test]
    public async Task GetColumn_Bool_ThrowsBecauseItIsBitPacked()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate(
            "__import__('polars').DataFrame({'b': [True, False, True]})"));

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            var ex = Assert.Throws<InvalidOperationException>(() => batch.GetColumn<byte>("b"));
            await Assert.That(ex!.Message).Contains("bit-packed");
        }
    }

    [Test]
    public async Task GetColumn_Timestamp_ReadsAsInt64()
    {
        using var interp = PyRuntime.CreateInterpreter();
        // Built by casting integers: polars 1.43 on Python 3.15 fails to build a frame
        // from datetime objects, which is unrelated to what this test checks.
        using var df = DataFrame.FromPyObject(interp.Evaluate(
            "(lambda pl: pl.DataFrame({'t': [1_767_225_600_000_000]})"
            + ".with_columns(pl.col('t').cast(pl.Datetime('us'))))(__import__('polars'))"));

        using var reader = df.ToArrowBatches();
        foreach (var batch in reader)
        {
            // Microseconds since the epoch: 2026-01-01T00:00:00Z.
            var ticks = batch.GetColumn<long>("t").ToArray();
            await Assert.That(ticks[0]).IsEqualTo(1_767_225_600_000_000L);
        }
    }
}
