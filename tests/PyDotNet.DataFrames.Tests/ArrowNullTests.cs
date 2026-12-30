using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>Nulls, validity and booleans in the Arrow batch path (#202).</summary>
public sealed class ArrowNullTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    // 20 rows, sliced from 3 so the bitmaps start mid-byte: every third row is null.
    private const string Frame = """
        __import__('polars').DataFrame({
            'i': [None if n % 3 == 0 else n for n in range(23)],
            'f': [None if n % 3 == 0 else n / 2 for n in range(23)],
            'b': [None if n % 3 == 0 else n % 2 == 0 for n in range(23)],
            's': [None if n % 3 == 0 else ('' if n % 5 == 0 else f'v{n}') for n in range(23)],
            'dense': list(range(23)),
        }).slice(3, 20)
        """;

    private static readonly int[] Rows = Enumerable.Range(3, 20).ToArray();

    private static async Task ForSingleBatch(Func<RecordBatch, Task> check)
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var df = DataFrame.FromPyObject(interp.Evaluate(Frame));
        using var reader = df.ToArrowBatches();
        var batches = 0;
        foreach (var batch in reader)
        {
            batches++;
            await check(batch);
        }

        await Assert.That(batches).IsEqualTo(1);
    }

    [Test]
    public async Task NullCountAndValidity_FollowTheBitmap()
    {
        await ForSingleBatch(async batch =>
        {
            await Assert.That(batch.GetNullCount("i")).IsEqualTo(7L);   // 3, 6, ..., 21
            await Assert.That(batch.GetNullCount("dense")).IsEqualTo(0L);
            await Assert.That(batch.GetValidity("s")).IsEquivalentTo(Rows.Select(n => n % 3 != 0));
            await Assert.That(batch.GetValidity("dense").All(v => v)).IsTrue();
        });
    }

    [Test]
    public async Task NullableNumbers_KeepTheNulls()
    {
        await ForSingleBatch(async batch =>
        {
            var ints = batch.GetNullableColumn<long>("i");
            var floats = batch.GetNullableColumn<double>("f");
            var dense = batch.GetNullableColumn<long>("dense");

            await Assert.That(ints).IsEquivalentTo(Rows.Select(n => n % 3 == 0 ? (long?)null : n));
            await Assert.That(floats).IsEquivalentTo(Rows.Select(n => n % 3 == 0 ? (double?)null : n / 2.0));
            await Assert.That(dense).IsEquivalentTo(Rows.Select(n => (long?)n));
        });
    }

    [Test]
    public async Task Booleans_UnpackTheBits_WithAndWithoutNulls()
    {
        await ForSingleBatch(async batch =>
        {
            await Assert.That(batch.GetBooleanColumn("b"))
                .IsEquivalentTo(Rows.Select(n => n % 3 != 0 && n % 2 == 0));
            await Assert.That(batch.GetNullableColumn<bool>("b"))
                .IsEquivalentTo(Rows.Select(n => n % 3 == 0 ? (bool?)null : n % 2 == 0));
        });
    }

    [Test]
    public async Task Strings_KeepNullApartFromEmpty()
    {
        await ForSingleBatch(async batch =>
        {
            string? Expected(int n) => n % 3 == 0 ? null : n % 5 == 0 ? string.Empty : $"v{n}";

            await Assert.That(batch.GetNullableStringColumn("s")).IsEquivalentTo(Rows.Select(Expected));
            await Assert.That(batch.GetStringColumn("s")).IsEquivalentTo(Rows.Select(n => Expected(n) ?? string.Empty));
        });
    }

    [Test]
    public async Task MismatchedReads_Throw()
    {
        await ForSingleBatch(async batch =>
        {
            await Assert.That(() => batch.GetNullableColumn<int>("i")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetBooleanColumn("i")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetNullableColumn<bool>("s")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetValidity("missing")).Throws<KeyNotFoundException>();
        });
    }
}
