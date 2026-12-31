using Apache.Arrow;
using Apache.Arrow.Types;

using PyDotNet.Arrow;
using PyDotNet.Runtime;
using PyDotNet.Tests.Infrastructure;

using TUnit.Core.Exceptions;

namespace PyDotNet.Tests.Exports;

/// <summary><see cref="ArrowExchange"/>: Apache.Arrow data in the embedding direction (#203).</summary>
public sealed class ArrowExchangeTests
{
    private static async Task<PyInterpreter> PyArrowInterpreterAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        var interp = PyRuntime.CreateInterpreter();
        using var found = interp.Evaluate("__import__('importlib.util').util.find_spec('pyarrow') is not None");
        if (!found.As<bool>())
        {
            interp.Dispose();
            throw new SkipTestException("pyarrow is not installed.");
        }

        return interp;
    }

    [Test]
    public async Task ImportStream_ReadsATable_WithNullsAndDates_WithoutCopying()
    {
        using var interp = await PyArrowInterpreterAsync();
        using var table = interp.Evaluate(
            "(lambda pa, dt: pa.concat_tables([pa.table({'x': pa.array([1, None, 3], pa.int64()), "
            + "'d': pa.array([dt.date(2024, 2, 29), None, dt.date(1970, 1, 1)])})] * 2))"
            + "(__import__('pyarrow'), __import__('datetime'))");
        using var address = interp.Evaluate("lambda t: t.column(0).chunk(0).buffers()[1].address");
        using var expectedAddress = address.Call(table);

        using var stream = ArrowExchange.ImportStream(table);
        var batches = new List<RecordBatch>();
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            batches.Add(batch);
        }

        try
        {
            await Assert.That(batches.Count).IsEqualTo(2);
            var x = (Int64Array)batches[0].Column("x");
            await Assert.That(x.GetValue(0)).IsEqualTo(1L);
            await Assert.That(x.IsNull(1)).IsTrue();
            await Assert.That(((Date32Array)batches[0].Column("d")).GetDateOnly(0)).IsEqualTo(new DateOnly(2024, 2, 29));
            await Assert.That(Address(x.ValueBuffer)).IsEqualTo(expectedAddress.As<long>());
        }
        finally
        {
            batches.ForEach(b => b.Dispose());
        }
    }

    [Test]
    public async Task ImportRecordBatch_ReadsOneBatch_AndRejectsOthers()
    {
        using var interp = await PyArrowInterpreterAsync();
        using var batch = interp.Evaluate("__import__('pyarrow').record_batch({'n': [1, 2, 3]})");

        using var imported = ArrowExchange.ImportRecordBatch(batch);
        await Assert.That(imported.Length).IsEqualTo(3);
        await Assert.That(((Int64Array)imported.Column("n")).Sum(v => v ?? 0)).IsEqualTo(6L);

        using var number = interp.Evaluate("42");
        var ex = await Assert.That(() => ArrowExchange.ImportRecordBatch(number)).Throws<ArgumentException>();
        await Assert.That(ex!.Message).Contains("__arrow_c_array__");

        var streamEx = await Assert.That(() => ArrowExchange.ImportStream(number)).Throws<ArgumentException>();
        await Assert.That(streamEx!.ParamName).IsEqualTo("value");
    }

    [Test]
    public async Task Export_HandsABatchToPyarrow()
    {
        using var interp = await PyArrowInterpreterAsync();
        var batch = new RecordBatch.Builder()
            .Append("n", nullable: true, column => column.Int32(values => values.Append(1).AppendNull().Append(3)))
            .Append("s", nullable: false, column => column.String(values => values.Append("a").Append("b").Append("c")))
            .Build();

        using var exported = ArrowExchange.Export(batch);
        using var toTable = interp.Evaluate("lambda s: __import__('pyarrow').table(s).to_pydict()");
        using var dict = toTable.Call(exported);
        using var repr = interp.Evaluate("repr");
        using var text = repr.Call(dict);

        await Assert.That(text.As<string>()).IsEqualTo("{'n': [1, None, 3], 's': ['a', 'b', 'c']}");

        // Read once: the consumer took the data over.
        using var again = interp.Evaluate("lambda s: s.__arrow_c_stream__()");
        await Assert.That(() => again.Call(exported)).Throws<PyDotNet.Exceptions.PythonException>();
    }

    [Test]
    public async Task Export_ThenImport_RoundTripsAStream()
    {
        using var interp = await PyArrowInterpreterAsync();
        var schema = new Schema.Builder().Field(f => f.Name("v").DataType(DoubleType.Default).Nullable(false)).Build();
        var batches = Enumerable.Range(0, 3)
            .Select(i => new RecordBatch(schema, [new DoubleArray.Builder().AppendRange([i, i + 0.5]).Build()], 2))
            .ToList();

        using var exported = ArrowExchange.Export(new ListStream(schema, batches));
        using var toTable = interp.Evaluate("lambda s: __import__('pyarrow').table(s)");
        using var table = toTable.Call(exported);

        using var stream = ArrowExchange.ImportStream(table);
        var values = new List<double>();
        while (await stream.ReadNextRecordBatchAsync() is { } batch)
        {
            using (batch)
            {
                values.AddRange(((DoubleArray)batch.Column(0)).Values.ToArray());
            }
        }

        await Assert.That(values).IsEquivalentTo(new[] { 0, 0.5, 1, 1.5, 2, 2.5 });
    }

    private static unsafe long Address(ArrowBuffer buffer)
    {
        fixed (byte* data = buffer.Span)
        {
            return (long)data;
        }
    }

    private sealed class ListStream(Schema schema, List<RecordBatch> batches) : Apache.Arrow.Ipc.IArrowArrayStream
    {
        private int _next;

        public Schema Schema => schema;

        public ValueTask<RecordBatch> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default) =>
            new(_next < batches.Count ? batches[_next++] : null!);

        public void Dispose() => batches.ForEach(b => b.Dispose());
    }
}
