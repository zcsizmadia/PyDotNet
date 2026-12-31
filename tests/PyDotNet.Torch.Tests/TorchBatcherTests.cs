using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;

// Expected rows are written inline, where they read best.
#pragma warning disable CA1861

namespace PyDotNet.Torch.Tests;

/// <summary><see cref="TorchBatcher"/>: request micro-batching (#200).</summary>
[NotInParallel]
public sealed class TorchBatcherTests
{
    // Doubles its input, recording each batch's size; rejects negative inputs.
    private const string Models = """
        import torch

        _pdn_batch_sizes = []

        class _PdnDoubler(torch.nn.Module):
            def forward(self, x):
                _pdn_batch_sizes.append(int(x.shape[0]))
                if (x < 0).any():
                    raise ValueError("negative input")
                return x * 2

        class _PdnSummer(torch.nn.Module):
            def forward(self, x):
                return x.sum()
        """;

    private static PyInterpreter? _interp;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
        _interp.Execute(Models);
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _interp?.Dispose();
        _interp = null;
    }

    private static TorchModel Doubler()
    {
        _interp!.Execute("_pdn_batch_sizes.clear()");
        using var module = _interp.Evaluate("_PdnDoubler()");
        return TorchModel.FromPyObject(module);
    }

    private static List<int> BatchSizes()
    {
        using var sizes = _interp!.Evaluate("list(_pdn_batch_sizes)");
        return [.. sizes.EnumerateItems().Select(item =>
        {
            using (item)
            {
                return (int)item.As<long>();
            }
        })];
    }

    private static PyTorchTensor Example(params float[] values) =>
        PyTorchTensor.FromArray(_interp!, values, [values.Length]);

    [Test]
    public async Task ConcurrentRequests_AreBatched_AndEachGetsItsRow()
    {
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions
        {
            MaxBatchSize = 16,
            MaxDelay = TimeSpan.FromMilliseconds(200),
        });

        var inputs = Enumerable.Range(0, 40).Select(i => Example(i, -0.5f * -i)).ToList();
        try
        {
            var results = await Task.WhenAll(inputs.Select(input => Task.Run(() => batcher.InferAsync(input))));
            for (var i = 0; i < results.Length; i++)
            {
                using var row = results[i];
                await Assert.That(row.ToArray<float>()).IsEquivalentTo(new[] { 2f * i, 1f * i });
            }
        }
        finally
        {
            inputs.ForEach(t => t.Dispose());
        }

        var sizes = BatchSizes();
        await Assert.That(sizes.Sum()).IsEqualTo(40);
        await Assert.That(sizes.Max()).IsLessThanOrEqualTo(16);
        await Assert.That(sizes.Count).IsLessThan(40);
    }

    [Test]
    public async Task DifferentShapes_GoInDifferentBatches_WithoutFailing()
    {
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions
        {
            MaxDelay = TimeSpan.FromMilliseconds(100),
        });

        using var a = Example(1, 2);
        using var b = Example(1, 2, 3);
        using var c = Example(3, 4);

        var results = await Task.WhenAll(batcher.InferAsync(a), batcher.InferAsync(b), batcher.InferAsync(c));
        using var ra = results[0];
        using var rb = results[1];
        using var rc = results[2];

        await Assert.That(ra.ToArray<float>()).IsEquivalentTo(new[] { 2f, 4f });
        await Assert.That(rb.ToArray<float>()).IsEquivalentTo(new[] { 2f, 4f, 6f });
        await Assert.That(rc.ToArray<float>()).IsEquivalentTo(new[] { 6f, 8f });
        await Assert.That(BatchSizes().Sum()).IsEqualTo(3);
    }

    [Test]
    public async Task ModelError_FailsTheBatch_NotTheBatcher()
    {
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions { MaxDelay = TimeSpan.Zero });

        using var bad = Example(-1, 1);
        var ex = await Assert.That(() => batcher.InferAsync(bad)).Throws<PythonException>();
        await Assert.That(ex!.Message).Contains("negative input");

        using var good = Example(1, 1);
        using var row = await batcher.InferAsync(good);
        await Assert.That(row.ToArray<float>()).IsEquivalentTo(new[] { 2f, 2f });
    }

    [Test]
    public async Task OutputWithoutABatchDimension_IsAnError()
    {
        using var module = _interp!.Evaluate("_PdnSummer()");
        using var model = TorchModel.FromPyObject(module);
        await using var batcher = new TorchBatcher(_interp, model);

        using var input = Example(1, 2);
        var ex = await Assert.That(() => batcher.InferAsync(input)).Throws<InvalidOperationException>();
        await Assert.That(ex!.Message).Contains("first dimension must be the batch");
    }

    [Test]
    public async Task CancelledRequest_IsDropped_OthersRun()
    {
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions
        {
            MaxBatchSize = 100,
            MaxDelay = TimeSpan.FromSeconds(3),
        });

        using var cancelled = Example(5, 5);
        using var kept = Example(1, 2);
        using var cts = new CancellationTokenSource();

        var dropped = batcher.InferAsync(cancelled, cts.Token);
        var running = batcher.InferAsync(kept);
        await cts.CancelAsync();

        await Assert.That(async () => await dropped).Throws<OperationCanceledException>();
        using var row = await running;
        await Assert.That(row.ToArray<float>()).IsEquivalentTo(new[] { 2f, 4f });
    }

    [Test]
    public async Task CancelledRequest_ItsInputDisposed_DoesNotFailItsBatch()
    {
        // The cancelled request is already in the batch that is waiting out MaxDelay, and
        // its caller disposes the input, as the documented pattern does once its task is
        // done. The batch must still run for everyone else.
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions
        {
            MaxBatchSize = 100,
            MaxDelay = TimeSpan.FromMilliseconds(800),
        });

        var cancelled = Example(5, 5);
        using var kept = Example(1, 2);
        using var cts = new CancellationTokenSource();

        var dropped = batcher.InferAsync(cancelled, cts.Token);
        await Task.Delay(150);  // gathered: the batch is now filling
        var running = batcher.InferAsync(kept);
        await cts.CancelAsync();
        await Assert.That(async () => await dropped).Throws<OperationCanceledException>();
        cancelled.Dispose();

        using var row = await running;
        await Assert.That(row.ToArray<float>()).IsEquivalentTo(new[] { 2f, 4f });
    }

    [Test]
    public async Task Input_CanBeDisposedAsSoonAsItsTaskCompletes()
    {
        using var model = Doubler();
        await using var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions { MaxDelay = TimeSpan.Zero });

        var input = Example(3, 4);
        var task = batcher.InferAsync(input);
        input.Dispose();  // the batcher holds its own reference
        using var row = await task;
        await Assert.That(row.ToArray<float>()).IsEquivalentTo(new[] { 6f, 8f });
    }

    [Test]
    public async Task Dispose_RunsWhatIsQueued_ThenRefusesMore()
    {
        using var model = Doubler();
        var batcher = new TorchBatcher(_interp!, model, new TorchBatcherOptions
        {
            MaxBatchSize = 2,
            MaxDelay = TimeSpan.FromSeconds(5),
        });

        using var x = Example(1, 1);
        using var y = Example(2, 2);
        using var z = Example(3, 3);
        var pending = new[] { batcher.InferAsync(x), batcher.InferAsync(y), batcher.InferAsync(z) };

        await batcher.DisposeAsync();

        // Each result is set before DisposeAsync returns; the callers' continuations may
        // still be on their way, so wait for them, briefly.
        var rows = await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.That(rows.Length).IsEqualTo(3);
        foreach (var row in rows)
        {
            row.Dispose();
        }

        await Assert.That(() => batcher.InferAsync(x)).Throws<ObjectDisposedException>();
    }
}
