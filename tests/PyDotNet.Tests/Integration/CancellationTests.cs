using PyDotNet.Runtime;
using PyDotNet.Tests.Infrastructure;

namespace PyDotNet.Tests.Integration;

/// <summary>
/// Tests for CancellationToken propagation on async Python calls.
/// </summary>
public sealed class CancellationTests
{
    /// <summary>
    /// Waits for the coroutine to have taken its first step. Cancelling an asyncio task
    /// before then skips its body altogether, finally blocks included, which is right but
    /// not what these tests are about. A loaded CI runner can take well over a second.
    /// </summary>
    private static async Task WaitUntilStartedAsync(PyInterpreter interp, string flag)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            using var started = interp.Evaluate(flag);
            if (started.As<bool>())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException($"The coroutine didn't start within 30 s ({flag} stayed False).");
    }
    [Test]
    public async Task CallAsync_CancellationRunsPythonFinallyBlock()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio
            _pydotnet_cancel_started = False
            _pydotnet_cancel_finally = False
            async def _pydotnet_cancellable():
                global _pydotnet_cancel_started, _pydotnet_cancel_finally
                _pydotnet_cancel_started = True
                try:
                    await asyncio.sleep(60)
                finally:
                    await asyncio.sleep(0.1)   # cleanup that itself awaits
                    _pydotnet_cancel_finally = True
            """);

        using var module = interp.ImportModule("__main__");
        using var function = module.GetFunction("_pydotnet_cancellable");
        using var cts = new CancellationTokenSource();
        var operation = function.CallAsync([], cts.Token);

        await WaitUntilStartedAsync(interp, "_pydotnet_cancel_started");

        cts.Cancel();
        await Assert.That(async () => await operation).Throws<OperationCanceledException>();

        // The task completes only once the coroutine has finished unwinding, so the finally
        // block, including the await inside it, has run by now. No polling.
        using var value = interp.Evaluate("_pydotnet_cancel_finally");
        var finalized = value.As<bool>();

        await Assert.That(finalized)
            .IsTrue()
            .Because("the finally block should run when the coroutine is cancelled");
    }

    // #264: the token's callback and AttachFuture can both cancel the same call when the token
    // fires while the future is being attached. That race is timing-dependent, so this asks
    // the host's operation to cancel again once the coroutine is in its finally block: the
    // second request must not land in the block's await and cut the cleanup short.
    [Test]
    public async Task CancellingAnOperationTwice_StillRunsItsFinallyBlockToTheEnd()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio
            _pydotnet_twice_started = False
            _pydotnet_twice_cleaning = False
            _pydotnet_twice_finally = False
            async def _pydotnet_twice():
                global _pydotnet_twice_started, _pydotnet_twice_cleaning, _pydotnet_twice_finally
                _pydotnet_twice_started = True
                try:
                    await asyncio.sleep(60)
                finally:
                    _pydotnet_twice_cleaning = True
                    await asyncio.sleep(0.5)   # cleanup that itself awaits
                    _pydotnet_twice_finally = True
            # An id no .NET operation has, so the completion pump ignores it.
            _pydotnet_twice_op = _pydotnet_async_host.submit(-264, _pydotnet_twice())
            """);

        await WaitUntilStartedAsync(interp, "_pydotnet_twice_started");
        interp.Execute("_pydotnet_twice_op.cancel()");
        await WaitUntilStartedAsync(interp, "_pydotnet_twice_cleaning");
        interp.Execute("_pydotnet_twice_op.cancel()");
        await WaitUntilStartedAsync(interp, "_pydotnet_twice_op.task.done()");

        using var value = interp.Evaluate("_pydotnet_twice_finally");
        await Assert.That(value.As<bool>())
            .IsTrue()
            .Because("a second cancel request must not interrupt the coroutine's cleanup");
    }

    [Test]
    public async Task CallAsync_ACoroutineThatHandlesTheCancellation_ReturnsItsResult()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio
            _pydotnet_handles_started = False
            async def _pydotnet_handles_cancel():
                global _pydotnet_handles_started
                _pydotnet_handles_started = True
                try:
                    await asyncio.sleep(60)
                except asyncio.CancelledError:
                    return 7
            """);

        using var module = interp.ImportModule("__main__");
        using var function = module.GetFunction("_pydotnet_handles_cancel");
        using var cts = new CancellationTokenSource();
        var operation = function.CallAsync<int>([], cts.Token);

        await WaitUntilStartedAsync(interp, "_pydotnet_handles_started");

        cts.Cancel();

        // Python decides: a coroutine that catches CancelledError and returns has completed,
        // and the .NET task reports its result rather than a cancellation it didn't honour.
        await Assert.That(await operation).IsEqualTo(7);
    }

    [Test]
    public async Task EvaluateAsync_AlreadyCancelledToken_ThrowsBeforeStart()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("async def fast(): return 1");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
            await interp.EvaluateAsync<int>("fast()", cts.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task EvaluateAsync_NotCancelled_CompletesNormally()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("async def give_42(): return 42");

        using var cts = new CancellationTokenSource();
        var result = await interp.EvaluateAsync<int>("give_42()", cts.Token);
        await Assert.That(result).IsEqualTo(42);
    }

    [Test]
    public async Task PyFunction_CallAsync_AlreadyCancelledToken_Throws()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            async def noop():
                return 0
            """);

        using var module = interp.ImportModule("__main__");
        using var func = module.GetFunction("noop");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
            await func.CallAsync<int>([], cts.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task PyFunction_CallAsync_WithCancellationToken_CompletesNormally()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            async def cx_add(a, b):
                return a + b
            """);

        using var module = interp.ImportModule("__main__");
        using var func = module.GetFunction("cx_add");

        var result = await func.CallAsync<int>(new object?[] { 10, 32 }, CancellationToken.None);
        await Assert.That(result).IsEqualTo(42);
    }

    [Test]
    public async Task PyModule_CallAsync_AlreadyCancelledToken_Throws()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            async def cx_add(a, b):
                return a + b
            """);

        using var module = interp.ImportModule("__main__");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
            await module.CallAsync<int>("cx_add", new object?[] { 1, 2 }, cts.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task PyModule_CallAsync_NotCancelled_ReturnsResult()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            async def cx_multiply(a, b):
                return a * b
            """);

        using var module = interp.ImportModule("__main__");

        var result = await module.CallAsync<int>("cx_multiply", new object?[] { 6, 7 }, CancellationToken.None);
        await Assert.That(result).IsEqualTo(42);
    }

    [Test]
    public async Task PyFunction_CallAsync_Void_AlreadyCancelledToken_Throws()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("async def noop(): pass");

        using var module = interp.ImportModule("__main__");
        using var func = module.GetFunction("noop");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
            await func.CallAsync([], cts.Token))
            .Throws<OperationCanceledException>();
    }

    [Test]
    public async Task PyModule_CallAsync_Void_AlreadyCancelledToken_Throws()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("async def noop(): pass");

        using var module = interp.ImportModule("__main__");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.That(async () =>
            await module.CallAsync("noop", [], cts.Token))
            .Throws<OperationCanceledException>();
    }
}
