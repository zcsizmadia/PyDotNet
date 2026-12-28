using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using Apache.Arrow;
using Apache.Arrow.Ipc;
using Apache.Arrow.Types;

using PyDotNet.Exports;
using PyDotNet.Types;

// Classes this assembly does not own, exported from it (Phase 2c).
[assembly: PyExport(typeof(StringBuilder))]
[assembly: PyExport(typeof(Queue<string>))]
[assembly: PyExport(typeof(System.IO.Stream))]
[assembly: PyExport(typeof(Math), Name = "DotNetMath")]

namespace PyDotNet.Tests.Exports;

// Classes exported to Python by the source generator, into this assembly's module
// "pydotnet_tests". Projected at build time; ExportTests drives them from Python.
//
// Instance members that touch no state, and a public field, are what the projection is
// being tested on, so the analyzers that would make them static or properties are off.
#pragma warning disable CA1051, CA1822

/// <summary>A counter exported to Python.</summary>
[PyExport]
public sealed class ExportedCounter(int start = 0)
{
    /// <summary>The largest value a counter reaches.</summary>
    public const int MaxValue = 1000;

    /// <summary>Where the counter started.</summary>
    public readonly int Start = start;

    /// <summary>The current value.</summary>
    public int Value { get; set; } = start;

    public string? Label { get; set; }

    public int Doubled => Value * 2;

    /// <summary>Adds <paramref name="amount"/>, <paramref name="times"/> times over.</summary>
    public int Add(int amount, int times = 1)
    {
        Value = Math.Min(MaxValue, Value + (amount * times));
        return Value;
    }

    public async Task<int> AddLaterAsync(int amount, CancellationToken cancellationToken = default)
    {
        await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        return Add(amount);
    }

    public static string Describe(string name) => $"counter {name}";

    public ExportedCounter Copy() => new(Value);

    public static int Total(ExportedCounter first, ExportedCounter second) => first.Value + second.Value;

    public bool IsSameAs(ExportedCounter other) => ReferenceEquals(this, other);

    public static ExportedCounter? Nothing() => null;

    public int? Halve(int? value) => value / 2;

    public List<int> Range(int count) => Enumerable.Range(Value, count).ToList();

    public int SumAll(IReadOnlyList<int> values) => values.Sum();

    public Dictionary<string, int> Snapshot() => new() { ["value"] = Value, ["start"] = Start };

    public object Echo(object value) => value;

    public void Fail() => throw new InvalidOperationException("counter failure");

    [PyIgnore]
    public void Hidden()
    {
    }

    [PyName("reset_to_zero")]
    public void Reset() => Value = 0;

    public override string ToString() => $"Counter({Value})";
}

/// <summary>A point: a record, whose synthesized members are not projected.</summary>
[PyExport]
public sealed record ExportedPoint(double X, double Y)
{
    public double Length() => Math.Sqrt((X * X) + (Y * Y));
}

/// <summary>Functions only: a static class projects as a class with static methods.</summary>
[PyExport]
public static class ExportedMath
{
    public static int Square(int value) => value * value;

    public static PyObject PassThrough(PyObject value) => value;
}

/// <summary>Created only from .NET.</summary>
[PyExport]
public sealed class ExportedToken
{
    private ExportedToken()
    {
    }

    public int Answer => 42;

    public static ExportedToken Create() => new();
}

/// <summary>Deliberately not exported: crosses to Python as an opaque handle.</summary>
public sealed class Secret(string value)
{
    public string Value { get; } = value;
}

/// <summary>Hands out and takes back <see cref="Secret"/> handles.</summary>
[PyExport]
public static class Vault
{
    public static Secret Seal(string value) => new(value);

    public static string Open(Secret secret) => secret.Value;

    public static string OpenOrDefault(Secret? secret = null) => secret?.Value ?? "nothing";

    public static async Task<Secret> SealLaterAsync(string value)
    {
        await Task.Yield();
        return new Secret(value);
    }

    public static bool Same(Secret first, Secret second) => ReferenceEquals(first, second);

    public static Uri Address(string text) => new(text);
}

/// <summary>Holds a handle in a property.</summary>
[PyExport]
public sealed class Locker
{
    public Secret? Contents { get; set; }
}

/// <summary>Hands out the foreign classes above, to check they arrive as Python classes.</summary>
[PyExport]
public static class ForeignFactory
{
    public static StringBuilder Builder(string text) => new(text);

    public static System.IO.Stream Memory(byte[] data) => new System.IO.MemoryStream(data);

    public static string Join(Queue<string> queue) => string.Join(",", queue);
}

/// <summary>Takes Python buffers as spans, without copying (Phase 3a).</summary>
[PyExport]
public static class Buffers
{
    public static double Sum(ReadOnlySpan<double> values)
    {
        var total = 0.0;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }

    public static long SumInt64(ReadOnlySpan<long> values)
    {
        var total = 0L;
        foreach (var value in values)
        {
            total += value;
        }

        return total;
    }

    public static void Scale(Span<float> values, float factor)
    {
        for (var i = 0; i < values.Length; i++)
        {
            values[i] *= factor;
        }
    }

    public static void Fill(Span<int> values, int value) => values.Fill(value);

    public static int Length(ReadOnlySpan<byte> data) => data.Length;
}

/// <summary>Lends .NET memory to Python without copying (Phase 3b).</summary>
[PyExport]
public sealed class Samples
{
    private readonly double[] _values = [1.5, 2.5, 3.5];
    private readonly float[] _scratch = new float[4];

    /// <summary>The values, read-only.</summary>
    public ReadOnlyMemory<double> Values => _values;

    /// <summary>A writable buffer; what Python writes, .NET reads.</summary>
    public Memory<float> Scratch() => _scratch;

    /// <summary>The sum of the scratch buffer, as .NET sees it.</summary>
    public double ScratchSum()
    {
        var total = 0.0;
        foreach (var value in _scratch)
        {
            total += value;
        }

        return total;
    }

    public static ReadOnlyMemory<byte> Bytes() => "abc"u8.ToArray();

    public static Memory<long> Empty() => Memory<long>.Empty;

    public static Memory<ulong> Largest() => new ulong[] { ulong.MaxValue };

    public static async Task<ReadOnlyMemory<int>> LoadAsync()
    {
        await Task.Yield();
        return new[] { 1, 2, 3 };
    }

    /// <summary>
    /// Memory from a manager that counts pins under <paramref name="counter"/>, so a test
    /// can see Python release it. A new array, referenced only by the manager, so a pin
    /// keeping it alive is the only thing keeping it alive. Tests run in parallel, so each
    /// uses its own counter.
    /// </summary>
    public static Memory<int> Tracked(string counter, int length) => new CountingManager(counter, length).Memory;

    /// <summary>Pins taken by <see cref="Tracked"/> under <paramref name="counter"/> and not yet released.</summary>
    public static int OutstandingPins(string counter) => CountingManager.Outstanding(counter);

    public static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class CountingManager(string counter, int length) : MemoryManager<int>
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _outstanding = new();
        private readonly int[] _array = Enumerable.Range(0, length).ToArray();
        private System.Runtime.InteropServices.GCHandle _pin;

        internal static int Outstanding(string counter) => _outstanding.GetValueOrDefault(counter);

        public override Span<int> GetSpan() => _array;

        public override unsafe MemoryHandle Pin(int elementIndex = 0)
        {
            _outstanding.AddOrUpdate(counter, 1, static (_, n) => n + 1);
            _pin = System.Runtime.InteropServices.GCHandle.Alloc(_array, System.Runtime.InteropServices.GCHandleType.Pinned);
            return new MemoryHandle((int*)_pin.AddrOfPinnedObject() + elementIndex, default, this);
        }

        public override void Unpin()
        {
            _pin.Free();
            _outstanding.AddOrUpdate(counter, 0, static (_, n) => n - 1);
        }

        protected override void Dispose(bool disposing)
        {
        }
    }
}

/// <summary>Exchanges Arrow data with Python through PyDotNet.Arrow (Phase 3d).</summary>
[PyExport]
public static class Frames
{
    /// <summary>The sum of an int64 column.</summary>
    public static long Sum(RecordBatch batch, string column)
    {
        var values = (Int64Array)batch.Column(column);
        var total = 0L;
        for (var i = 0; i < values.Length; i++)
        {
            total += values.GetValue(i) ?? 0;
        }

        return total;
    }

    /// <summary>Where an int64 column's values are, to show nothing was copied.</summary>
    public static unsafe long Address(RecordBatch batch, string column) =>
        (long)Unsafe.AsPointer(ref MemoryMarshal.GetReference(((Int64Array)batch.Column(column)).Values));

    /// <summary>The rows across every batch of a stream.</summary>
    public static long CountRows(IArrowArrayStream stream)
    {
        var rows = 0L;
        while (stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult() is { } batch)
        {
            using (batch)
            {
                rows += batch.Length;
            }
        }

        return rows;
    }

    /// <summary>A batch of 0², 1², …: column 'square' (int64) and 'label' (string).</summary>
    public static RecordBatch Squares(int count) => Build(0, count);

    /// <summary>A stream of <paramref name="batches"/> batches of squares.</summary>
    public static IArrowArrayStream Stream(int batches, int rows) => new Batches(batches, rows);

    public static async Task<RecordBatch> SquaresAsync(int count)
    {
        await Task.Yield();
        return Build(0, count);
    }

    /// <summary>Returns what it was given: the export takes the argument over.</summary>
    public static RecordBatch? Echo(RecordBatch? batch = null) => batch;

    /// <summary>Returns the stream it was given.</summary>
    public static IArrowArrayStream Pass(IArrowArrayStream stream) => stream;

    private static RecordBatch Build(int start, int count)
    {
        var squares = new Int64Array.Builder();
        var labels = new StringArray.Builder();
        for (var i = start; i < start + count; i++)
        {
            squares.Append((long)i * i);
            labels.Append($"row {i}");
        }

        return new RecordBatch.Builder()
            .Append("square", false, squares.Build())
            .Append("label", false, labels.Build())
            .Build();
    }

    private sealed class Batches(int batches, int rows) : IArrowArrayStream
    {
        private int _next;

        public Schema Schema { get; } = new Schema.Builder()
            .Field(f => f.Name("square").DataType(Int64Type.Default).Nullable(false))
            .Field(f => f.Name("label").DataType(StringType.Default).Nullable(false))
            .Build();

        public ValueTask<RecordBatch> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default) =>
            new(_next < batches ? Build(_next++ * rows, rows) : null!);

        public void Dispose()
        {
        }
    }
}
