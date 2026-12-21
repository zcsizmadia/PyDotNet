using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Tests.Integration;

/// <summary>
/// Covers .NET delegates that return a task, exposed to Python as awaitables.
/// <para>
/// Python helpers here are prefixed <c>acb_</c>: the whole assembly shares one
/// <c>__main__</c> and runs in parallel, so a generic name is one another class will pick
/// too.
/// </para>
/// </summary>
public sealed class AsyncCallbackTests
{
    [Test]
    public async Task AsyncDelegate_IsAwaitableFromPython()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_await(fn, value):
                async def run():
                    return await fn(value)
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");
        using var callable = PyObject.FromDelegate(new Func<int, Task<int>>(async x =>
        {
            await Task.Yield();
            return x * 2;
        }));

        using var result = module.Call("acb_await", callable, 21);

        await Assert.That(result.As<int>()).IsEqualTo(42);
    }

    [Test]
    public async Task AsyncDelegate_ReturningTask_CompletesWithNone()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_await_none(fn):
                async def run():
                    return await fn() is None
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        var ran = false;
        using var callable = PyObject.FromDelegate(new Func<Task>(async () =>
        {
            await Task.Yield();
            ran = true;
        }));

        using var result = module.Call("acb_await_none", callable);

        await Assert.That(result.As<bool>()).IsTrue();
        await Assert.That(ran).IsTrue();
    }

    [Test]
    public async Task ValueTaskDelegates_AreAwaitableToo()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_await_pair(first, second):
                async def run():
                    return [await first(3), await second() is None]
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // ValueTask and ValueTask<T> are separate shapes from Task and Task<T>, and each
        // needs its own adapter — worth exercising both rather than assuming symmetry.
        using var valued = PyObject.FromDelegate(
            new Func<int, ValueTask<int>>(x => new ValueTask<int>(x + 1)));
        using var plain = PyObject.FromDelegate(
            new Func<ValueTask>(() => ValueTask.CompletedTask));

        using var result = module.Call("acb_await_pair", valued, plain);

        await Assert.That(result.ToString()).IsEqualTo("[4, True]");
    }

    [Test]
    public async Task AsyncDelegate_SuspendsRatherThanBlocking()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_gather(fn):
                async def run():
                    return await asyncio.gather(fn(1), fn(2), fn(3))
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // Concurrency is established by construction rather than by timing: no call can
        // return until all three have started, which is only reachable if the three overlap.
        // Serialised, the first would wait for siblings that cannot start until it returns.
        //
        // An earlier version of this test compared the completion order of staggered
        // Task.Delay calls, which inverted under CI load — the ordering of timers is not
        // something a test can rely on, and this needs no clock at all.
        var started = 0;
        var allStarted = new TaskCompletionSource();

        using var callable = PyObject.FromDelegate(new Func<int, Task<int>>(async value =>
        {
            if (Interlocked.Increment(ref started) == 3)
            {
                allStarted.TrySetResult();
            }

            try
            {
                // Bounded, so a regression fails with a readable result instead of hanging
                // the suite. Generous, because the bound is not what is being measured.
                await allStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
            catch (TimeoutException)
            {
                return -1;
            }

            return value;
        }));

        using var result = module.Call("acb_gather", callable);

        // Each call saw all three running. Serialised, this reads [-1, -1, 3].
        await Assert.That(result.ToString()).IsEqualTo("[1, 2, 3]");
    }

    [Test]
    public async Task FaultedTask_RaisesOnThePythonSide()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_catch(fn):
                async def run():
                    try:
                        await fn()
                    except KeyError as err:
                        return f"KeyError:{err}"
                    except BaseException as err:
                        return f"{type(err).__name__}:{err}"
                    return "no exception"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");
        using var callable = PyObject.FromDelegate(new Func<Task>(async () =>
        {
            await Task.Yield();
            throw new KeyNotFoundException("no such entry");
        }));

        using var result = module.Call("acb_catch", callable);
        var caught = result.As<string>();

        // The same mapping the synchronous path uses, and the .NET type name survives.
        await Assert.That(caught).StartsWith("KeyError:");
        await Assert.That(caught).Contains("KeyNotFoundException");
        await Assert.That(caught).Contains("no such entry");
    }

    [Test]
    public async Task FaultedTask_UnwrapsTheAggregateException()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_error_name(fn):
                async def run():
                    try:
                        await fn()
                    except BaseException as err:
                        return f"{type(err).__name__}|{err}"
                    return "no exception"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // A faulted Task carries an AggregateException whose wrapper says nothing useful.
        // Reporting that instead of the real failure would be the easy mistake here.
        using var callable = PyObject.FromDelegate(new Func<Task>(
            () => Task.FromException(new InvalidOperationException("the real problem"))));

        using var result = module.Call("acb_error_name", callable);
        var caught = result.As<string>();

        await Assert.That(caught).StartsWith("RuntimeError|");
        await Assert.That(caught).Contains("InvalidOperationException");
        await Assert.That(caught).Contains("the real problem");
        await Assert.That(caught).DoesNotContain("AggregateException");
    }

    [Test]
    public async Task PythonException_RoundTripsThroughAnAsyncCallback()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_round_trip(fn):
                async def run():
                    try:
                        await fn()
                    except BaseException as err:
                        return type(err).__name__
                    return "no exception"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // As on the synchronous path, an exception that started in Python is raised again
        // as the type it was rather than degrading to RuntimeError.
        using var callable = PyObject.FromDelegate(new Func<Task>(async () =>
        {
            await Task.Yield();
            using var nested = PyRuntime.CreateInterpreter();
            nested.Execute("raise ValueError('from python')");
        }));

        using var result = module.Call("acb_round_trip", callable);

        await Assert.That(result.As<string>()).IsEqualTo("ValueError");
    }

    [Test]
    public async Task CancelledTask_RaisesRatherThanHangingTheAwait()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_cancelled(fn):
                async def run():
                    try:
                        await fn()
                    except BaseException as err:
                        return type(err).__name__
                    return "no exception"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // A cancelled Task carries no Exception at all, so completing the future from
        // task.Exception alone would leave the await pending forever.
        using var callable = PyObject.FromDelegate(new Func<Task>(
            () => Task.FromCanceled(new CancellationToken(canceled: true))));

        using var result = module.Call("acb_cancelled", callable);

        await Assert.That(result.As<string>()).IsNotEqualTo("no exception");
    }

    [Test]
    public async Task ThrowingBeforeReturningATask_FailsTheCallSynchronously()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_sync_throw(fn):
                async def run():
                    try:
                        fn()          # not awaited: the failure happens on the call itself
                    except ValueError as err:
                        return f"ValueError:{err}"
                    except BaseException as err:
                        return f"{type(err).__name__}:{err}"
                    return "no exception"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        // Throwing before the task exists is the caller's failure, synchronously — not
        // something to complete a future with.
        using var callable = PyObject.FromDelegate(new Func<Task<int>>(
            () => throw new ArgumentException("bad input")));

        using var result = module.Call("acb_sync_throw", callable);

        await Assert.That(result.As<string>()).StartsWith("ValueError:");
    }

    [Test]
    public async Task CallingWithoutARunningLoop_ExplainsWhy()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            def acb_no_loop(fn):
                try:
                    fn()
                except RuntimeError as err:
                    return str(err)
                return "no exception"
            """);

        using var module = interp.ImportModule("__main__");
        using var callable = PyObject.FromDelegate(new Func<Task<int>>(() => Task.FromResult(1)));

        using var result = module.Call("acb_no_loop", callable);

        // asyncio's own "no running event loop" says nothing about why this callback needs
        // one, so the message names the cause.
        await Assert.That(result.As<string>()).Contains("awaited");
    }

    [Test]
    public async Task AsyncAndSyncDelegates_CoexistOnTheSameInterpreter()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_mixed(sync_fn, async_fn):
                async def run():
                    return [sync_fn(2), await async_fn(2)]
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");
        using var sync = PyObject.FromDelegate(new Func<int, int>(x => x * 10));
        using var async_ = PyObject.FromDelegate(
            new Func<int, Task<int>>(x => Task.FromResult(x * 100)));

        using var result = module.Call("acb_mixed", sync, async_);

        await Assert.That(result.ToString()).IsEqualTo("[20, 200]");
    }

    [Test]
    public async Task ByRefParameter_IsStillRejected()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();

        // The awaitable rejection is gone, but the by-reference one is not: there is still
        // nothing on the Python side for the callee to write back into.
        var threw = false;
        try
        {
            using var callable = PyObject.FromDelegate(new TryParseAsync(int.TryParse));
        }
        catch (PyInteropException ex)
        {
            threw = true;
            await Assert.That(ex.Message).Contains("by reference");
        }

        await Assert.That(threw).IsTrue();
    }

    [Test]
    public async Task WaitForTimeout_CancelsTheDelegatesToken()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_wait_for(fn):
                async def run():
                    try:
                        await asyncio.wait_for(fn("x"), timeout=0.2)
                    except TimeoutError:
                        return "timeout"
                    return "completed"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        var observed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Would run forever without the token: the only way this task ends is cancellation.
        using var callable = PyObject.FromDelegate(
            new Func<string, CancellationToken, Task<int>>(async (value, ct) =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    observed.TrySetResult(value);
                    throw;
                }

                return 0;
            }));

        using var result = module.Call("acb_wait_for", callable);

        await Assert.That(result.As<string>()).IsEqualTo("timeout");
        await Assert.That(await observed.Task.WaitAsync(TimeSpan.FromSeconds(30))).IsEqualTo("x");
    }

    [Test]
    public async Task CancelledGather_CancelsEverySibling()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_gather_cancel(fn):
                async def run():
                    try:
                        await asyncio.wait_for(
                            asyncio.gather(fn(1), fn(2), fn(3)), timeout=0.2)
                    except TimeoutError:
                        return "timeout"
                    return "completed"
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        var cancelled = 0;
        var allCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var callable = PyObject.FromDelegate(
            new Func<int, CancellationToken, Task>(async (_, ct) =>
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, ct);
                }
                catch (OperationCanceledException)
                {
                    if (Interlocked.Increment(ref cancelled) == 3)
                    {
                        allCancelled.TrySetResult();
                    }

                    throw;
                }
            }));

        using var result = module.Call("acb_gather_cancel", callable);

        await Assert.That(result.As<string>()).IsEqualTo("timeout");
        await allCancelled.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await Assert.That(Volatile.Read(ref cancelled)).IsEqualTo(3);
    }

    [Test]
    public async Task CompletedCall_DisposesItsTokenSource_AndIsNotCancelled()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_complete(fn):
                async def run():
                    return await fn(5)
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");

        CancellationToken captured = default;
        var wasCancelled = true;

        using var callable = PyObject.FromDelegate(
            new Func<int, CancellationToken, Task<int>>(async (x, ct) =>
            {
                captured = ct;
                await Task.Yield();
                wasCancelled = ct.IsCancellationRequested;
                return x + 1;
            }));

        using var result = module.Call("acb_complete", callable);

        await Assert.That(result.As<int>()).IsEqualTo(6);
        await Assert.That(wasCancelled).IsFalse();
        await Assert.That(captured.CanBeCanceled).IsTrue();

        // The source is disposed in the task's continuation, before the future is settled,
        // so by the time Python has the result it is gone. A disposed source is the one
        // thing that makes WaitHandle throw.
        var disposed = false;
        try
        {
            _ = captured.WaitHandle;
        }
        catch (ObjectDisposedException)
        {
            disposed = true;
        }

        await Assert.That(disposed).IsTrue();
    }

    [Test]
    public async Task CancellationToken_CannotBeSuppliedFromPython()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            import asyncio

            def acb_supply_token(fn):
                async def run():
                    out = []
                    for call in (lambda: fn(1, None), lambda: fn(1, ct=None)):
                        try:
                            call()
                        except TypeError as err:
                            out.append(str(err))
                    out.append(await fn(1))
                    return out
                return asyncio.run(run())
            """);

        using var module = interp.ImportModule("__main__");
        using var callable = PyObject.FromDelegate(
            new Func<int, CancellationToken, Task<int>>((x, ct) => Task.FromResult(x)));

        using var result = module.Call("acb_supply_token", callable);
        var text = result.ToString();

        // The token is bridge-controlled: the delegate takes one argument as far as Python
        // is concerned, by position or by name.
        await Assert.That(text).Contains("takes 1 argument but 2 were given");
        await Assert.That(text).Contains("unexpected keyword argument 'ct'");
        await Assert.That(text).EndsWith(", 1]");
    }

    [Test]
    public async Task SynchronousDelegate_GetsAnUncancellableToken()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        interp.Execute("""
            def acb_sync_token(fn):
                return fn(3)
            """);

        using var module = interp.ImportModule("__main__");

        // Nothing could cancel it, so the honest token is None rather than a live one.
        using var callable = PyObject.FromDelegate(
            new Func<int, CancellationToken, string>((x, ct) => $"{x}:{ct.CanBeCanceled}"));

        using var result = module.Call("acb_sync_token", callable);

        await Assert.That(result.As<string>()).IsEqualTo("3:False");
    }

    private delegate bool TryParseAsync(string text, out int value);
}
