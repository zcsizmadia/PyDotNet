using System.Threading.Channels;

using PyDotNet.Runtime;

namespace PyDotNet.Torch;

/// <summary>Limits for a <see cref="TorchBatcher"/>.</summary>
public sealed class TorchBatcherOptions
{
    /// <summary>The most examples run in one forward pass. Default 32.</summary>
    public int MaxBatchSize { get; init; } = 32;

    /// <summary>
    /// How long a batch waits for more examples after its first arrives, before it runs
    /// anyway. Default 5 ms: the most latency batching adds to a request.
    /// </summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMilliseconds(5);

    /// <summary>
    /// How many requests can wait to be batched before <see cref="TorchBatcher.InferAsync"/>
    /// waits for room. Default 1024.
    /// </summary>
    public int Capacity { get; init; } = 1024;
}

/// <summary>
/// Collects single-example requests from many callers into batches, runs each batch
/// through a <see cref="TorchModel"/> in one forward pass, and hands each caller its row of
/// the output. For serving a model to concurrent requests, where one forward pass over 32
/// examples costs little more than over one.
/// </summary>
/// <remarks>
/// <para>
/// Each request is one example, without the batch dimension: an image of shape
/// <c>[3, 224, 224]</c>, not <c>[1, 3, 224, 224]</c>. A batch stacks requests of the same
/// shape along a new first dimension; the model must return a tensor whose first
/// dimension is the batch, and each caller gets its row. A request whose shape differs
/// from the batch being gathered waits for the next one, so callers with different shapes
/// don't fail each other.
/// </para>
/// <para>
/// A batch runs when it has <see cref="TorchBatcherOptions.MaxBatchSize"/> examples, or
/// <see cref="TorchBatcherOptions.MaxDelay"/> after its first arrived. Batches run one at a
/// time, on the batcher's own task, in <c>torch.inference_mode()</c> as
/// <see cref="TorchModel.Forward"/> does. If the forward pass throws, every request in that
/// batch fails with the exception.
/// </para>
/// <para>
/// The batcher holds its own reference to each input until its batch has run, so a caller
/// may dispose its input as soon as its task completes or is cancelled. The caller owns the returned row and should dispose it; on a GPU, its memory
/// is freed only then. Disposing the batcher runs what's already queued, then stops; the
/// model stays the caller's.
/// </para>
/// <code>
/// await using var batcher = new TorchBatcher(interp, model, new TorchBatcherOptions { MaxBatchSize = 64 });
///
/// // In each request:
/// using var input = PyTorchTensor.FromArray(interp, pixels, [3, 224, 224]);
/// using var logits = await batcher.InferAsync(input, cancellationToken);
/// </code>
/// </remarks>
public sealed class TorchBatcher : IAsyncDisposable, IDisposable
{
    private readonly PyInterpreter _interpreter;
    private readonly TorchModel _model;
    private readonly TorchBatcherOptions _options;
    private readonly Channel<Request> _requests;
    private readonly Task _loop;
    private int _disposed;

    /// <summary>Starts a batcher over <paramref name="model"/>.</summary>
    /// <param name="interpreter">The interpreter the model and inputs live in.</param>
    /// <param name="model">The model; it stays the caller's, and must outlive the batcher.</param>
    /// <param name="options">Batch size, delay and queue limits, or the defaults.</param>
    public TorchBatcher(PyInterpreter interpreter, TorchModel model, TorchBatcherOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentNullException.ThrowIfNull(model);
        options ??= new TorchBatcherOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxBatchSize, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Capacity, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxDelay, TimeSpan.Zero, nameof(options));

        _interpreter = interpreter;
        _model = model;
        _options = options;
        _requests = Channel.CreateBounded<Request>(new BoundedChannelOptions(options.Capacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _loop = Task.Run(RunAsync);
    }

    /// <summary>
    /// Runs <paramref name="input"/>, one example without the batch dimension, in the next
    /// batch, and returns its row of the model's output.
    /// </summary>
    /// <param name="input">
    /// The example. The batcher keeps its own reference, so the caller may dispose it once
    /// the task completes, whether or not it succeeded.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the wait. A request already in a running batch is still computed; its result
    /// is discarded.
    /// </param>
    /// <returns>The example's row of the output, which the caller owns.</returns>
    /// <exception cref="ObjectDisposedException">The batcher has been disposed.</exception>
    public async Task<PyTorchTensor> InferAsync(PyTorchTensor input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        // The batcher's own reference: a caller that gives up and disposes its input must not
        // break the batch its request is already in.
        var request = new Request(input.Share(), cancellationToken);
        try
        {
            await _requests.Writer.WriteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            request.Release();
            throw new ObjectDisposedException(nameof(TorchBatcher));
        }
        catch
        {
            request.Release();
            throw;
        }

        return await request.Completion.Task.ConfigureAwait(false);
    }

    /// <summary>Runs the requests already queued, then stops.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _requests.Writer.TryComplete();
        await _loop.ConfigureAwait(false);
    }

    /// <summary>Runs the requests already queued, then stops. Blocks until they have run.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task RunAsync()
    {
        var reader = _requests.Reader;
        var carried = new List<Request>();

        while (carried.Count > 0 || await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            var batch = new List<Request>(_options.MaxBatchSize);
            var deferred = new List<Request>();

            // Requests that didn't fit the previous batch's shape go first, in order.
            foreach (var request in carried)
            {
                Gather(request, batch, deferred);
            }

            carried = deferred;

            if (batch.Count == 0 && reader.TryRead(out var first))
            {
                Gather(first, batch, carried);
            }

            if (batch.Count > 0 && batch.Count < _options.MaxBatchSize)
            {
                await FillAsync(reader, batch, carried).ConfigureAwait(false);
            }

            if (batch.Count > 0)
            {
                Run(batch);
            }
        }
    }

    /// <summary>Reads more requests until the batch is full, or its delay is up.</summary>
    private async Task FillAsync(ChannelReader<Request> reader, List<Request> batch, List<Request> carried)
    {
        using var delay = new CancellationTokenSource(_options.MaxDelay);
        try
        {
            while (batch.Count < _options.MaxBatchSize)
            {
                while (batch.Count < _options.MaxBatchSize && reader.TryRead(out var next))
                {
                    Gather(next, batch, carried);
                }

                if (batch.Count >= _options.MaxBatchSize
                    || !await reader.WaitToReadAsync(delay.Token).ConfigureAwait(false))
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested)
        {
            // The delay is up: run what there is.
        }
    }

    /// <summary>
    /// Adds <paramref name="request"/> to the batch, or defers it to the next if it is full
    /// or of another shape. A request whose caller has given up is dropped.
    /// </summary>
    private void Gather(Request request, List<Request> batch, List<Request> deferred)
    {
        if (request.Completion.Task.IsCompleted)
        {
            request.Release();
            return;
        }

        if (batch.Count < _options.MaxBatchSize
            && (batch.Count == 0 || batch[0].Input.Shape.SequenceEqual(request.Input.Shape)))
        {
            batch.Add(request);
        }
        else
        {
            deferred.Add(request);
        }
    }

    private void Run(List<Request> batch)
    {
        // Each row is the caller's once handed over; until then, released below.
        var rows = new PyTorchTensor?[batch.Count];
        try
        {
            using (var output = Forward(batch))
            {
                for (var i = 0; i < rows.Length; i++)
                {
                    rows[i] = output.Select(0, i);
                }
            }

            for (var i = 0; i < rows.Length; i++)
            {
                // Not handed over if the caller has given up.
                if (batch[i].Completion.TrySetResult(rows[i]!))
                {
                    rows[i] = null;
                }
            }
        }
        catch (Exception ex) when (FailAll(batch, ex))
        {
            // FailAll has handed the exception to every caller in the batch.
        }
        finally
        {
            DisposeUnclaimed(rows);
            batch.ForEach(request => request.Release());
        }
    }

    /// <summary>Disposes the rows no caller took.</summary>
    private static void DisposeUnclaimed(PyTorchTensor?[] rows)
    {
        foreach (var row in rows)
        {
            row?.Dispose();
        }
    }

    private PyTorchTensor Forward(List<Request> batch)
    {
        using var stacked = PyTorchTensor.Stack(_interpreter, [.. batch.Select(r => r.Input)]);
        var output = _model.Forward(stacked);
        if (output.Rank == 0 || output.Shape[0] != batch.Count)
        {
            var shape = output.Shape;
            output.Dispose();
            throw new InvalidOperationException(
                $"The model returned a tensor of shape [{string.Join(", ", shape)}] for a batch of {batch.Count}: "
                + "its first dimension must be the batch.");
        }

        return output;
    }

    /// <summary>
    /// Fails every request in <paramref name="batch"/> with <paramref name="exception"/>. Always
    /// true: whatever went wrong belongs to the batch's callers, not to the batcher's loop.
    /// </summary>
    private static bool FailAll(List<Request> batch, Exception exception)
    {
        foreach (var request in batch)
        {
            request.Completion.TrySetException(exception);
        }

        return true;
    }

    private sealed class Request
    {
        private readonly CancellationTokenRegistration _registration;

        internal Request(PyTorchTensor input, CancellationToken cancellationToken)
        {
            Input = input;
            _registration = cancellationToken.Register(
                static (state, token) => ((Request)state!).Completion.TrySetCanceled(token),
                this);
        }

        internal PyTorchTensor Input { get; }

        internal TaskCompletionSource<PyTorchTensor> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Stops listening for the caller's cancellation, and drops the input.</summary>
        internal void Release()
        {
            _registration.Dispose();
            Input.Dispose();
        }
    }
}
