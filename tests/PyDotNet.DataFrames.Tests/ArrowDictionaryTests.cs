using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>Dictionary-encoded (categorical) columns in the Arrow batch path (#202).</summary>
public sealed class ArrowDictionaryTests
{
    [Before(Class)]
    public static async Task RequirePolars() => await PythonEnvironment.SkipIfPolarsUnavailableAsync();

    private static readonly string?[] Expected = ["b", null, "a", "c", "a"];
    private static readonly string[] Levels = ["low", "mid", "high"];

    // Sliced from 1, so the codes and their validity bitmap start at an offset.
    private const string Frame = """
        (lambda pl: pl.DataFrame({
            'cat': pl.Series(['z', 'b', None, 'a', 'c', 'a'], dtype=pl.Categorical),
            'level': pl.Series(['high', 'low', 'mid', 'high', None, 'low'], dtype=pl.Enum(['low', 'mid', 'high'])),
            'n': [0, 1, 2, 3, 4, 5],
        }).slice(1, 5))(__import__('polars'))
        """;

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
    public async Task Schema_ReportsDictionary_WithTheValueType()
    {
        await ForEachBatch(Frame, async batch =>
        {
            var columns = batch.Schema.ToDictionary(c => c.Name);
            await Assert.That(columns["cat"].DType).IsEqualTo(ColumnDType.Dictionary);
            await Assert.That(columns["cat"].ValueType).IsEqualTo(ColumnDType.StringView);
            await Assert.That(columns["level"].DType).IsEqualTo(ColumnDType.Dictionary);
            await Assert.That(columns["n"].ValueType).IsNull();
        });
    }

    [Test]
    public async Task Categorical_DecodesAsStrings_AndCodesIndexTheValues()
    {
        await ForEachBatch(Frame, async batch =>
        {
            var decoded = batch.GetNullableStringColumn("cat");
            var values = batch.GetDictionaryValues("cat");
            var codes = batch.GetNullableColumn<uint>("cat");

            await Assert.That(decoded).IsEquivalentTo(Expected);
            await Assert.That(batch.GetStringColumn("cat")[1]).IsEqualTo(string.Empty);
            await Assert.That(batch.GetNullCount("cat")).IsEqualTo(1L);
            await Assert.That(codes[1]).IsNull();
            for (var i = 0; i < decoded.Length; i++)
            {
                if (codes[i] is { } code)
                {
                    await Assert.That(values[code]).IsEqualTo(decoded[i]);
                }
            }
        });
    }

    [Test]
    public async Task Enum_HasItsDeclaredValues_InOrder()
    {
        await ForEachBatch(Frame, async batch =>
        {
            await Assert.That(batch.GetDictionaryValues("level")).IsEquivalentTo(Levels);
            await Assert.That(batch.GetNullableStringColumn("level"))
                .IsEquivalentTo(new string?[] { "low", "mid", "high", null, "low" });
            await Assert.That(batch.GetColumn<byte>("level")[0]).IsEqualTo((byte)0);
        });
    }

    [Test]
    public async Task PyArrowDictionary_Int32CodesAndPlainStrings()
    {
        await PythonEnvironment.SkipIfPyArrowUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var table = PyArrowTable.FromPyObject(interp.Evaluate(
            "(lambda pa: pa.table({'d': pa.array(['p', 'q', None, 'p']).dictionary_encode()}))(__import__('pyarrow'))"));
        using var reader = table.ToArrowBatches();
        foreach (var batch in reader)
        {
            await Assert.That(batch.Schema[0].ValueType).IsEqualTo(ColumnDType.String);
            await Assert.That(batch.GetDictionaryValues("d")).IsEquivalentTo(new[] { "p", "q" });
            await Assert.That(batch.GetNullableStringColumn("d")).IsEquivalentTo(new string?[] { "p", "q", null, "p" });
            await Assert.That(batch.GetColumn<int>("d")[3]).IsEqualTo(0);
        }
    }

    [Test]
    public async Task WrongReads_Throw()
    {
        await ForEachBatch(Frame, async batch =>
        {
            await Assert.That(() => batch.GetDictionaryValues("n")).Throws<InvalidOperationException>();
            await Assert.That(() => batch.GetColumn<long>("cat")).Throws<InvalidOperationException>();
        });
    }
}
