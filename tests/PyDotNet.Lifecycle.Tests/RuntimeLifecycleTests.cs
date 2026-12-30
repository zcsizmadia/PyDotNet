using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;
using TUnit.Core.Exceptions;

namespace PyDotNet.Lifecycle.Tests;

[NotInParallel]
public sealed class RuntimeLifecycleTests
{
    [After(Test)]
    public void StopRuntime() => PyRuntime.Shutdown();

    [Test]
    public async Task Shutdown_ReleasesWrappers_AndInitializeReactivatesRuntime()
    {
        InitializeOrSkip();
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Running);

        using var firstInterpreter = PyRuntime.CreateInterpreter();
        var firstValue = firstInterpreter.Evaluate("40 + 2");
        await Assert.That(firstValue.As<int>()).IsEqualTo(42);

        PyRuntime.Shutdown();

        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Stopped);
        await Assert.That(PyRuntime.IsInitialized).IsFalse();
        await Assert.That(() => firstValue.As<int>()).Throws<ObjectDisposedException>();
        await Assert.That(PyRuntime.CreateInterpreter).Throws<PyRuntimeException>();

        PyRuntime.Initialize();

        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Running);
        using var secondInterpreter = PyRuntime.CreateInterpreter();
        using var secondValue = secondInterpreter.Evaluate("6 * 7");
        await Assert.That(secondValue.As<int>()).IsEqualTo(42);
    }

    [Test]
    public async Task ConcurrentShutdown_IsIdempotent()
    {
        InitializeOrSkip();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(PyRuntime.Shutdown)));

        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Stopped);
        await Assert.That(PyRuntime.IsInitialized).IsFalse();
    }

    [Test]
    public async Task ConcurrentInitializeAndShutdown_LeavesRuntimeRecoverable()
    {
        InitializeOrSkip();

        var operations = Enumerable.Range(0, 16)
            .Select(i => Task.Run(() =>
            {
                if ((i & 1) == 0)
                {
                    PyRuntime.Initialize();
                }
                else
                {
                    PyRuntime.Shutdown();
                }
            }));

        await Task.WhenAll(operations);
        PyRuntime.Initialize();

        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Running);
        using var interpreter = PyRuntime.CreateInterpreter();
        using var value = interpreter.Evaluate("21 * 2");
        await Assert.That(value.As<int>()).IsEqualTo(42);
    }

    [Test]
    public async Task DisposeAfterShutdown_IsSafeForLateOwners()
    {
        InitializeOrSkip();
        var interpreter = PyRuntime.CreateInterpreter();
        var value = interpreter.Evaluate("object()");

        PyRuntime.Shutdown();

        value.Dispose();
        interpreter.Dispose();
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Stopped);
    }

    [Test]
    public async Task InitializationFailure_TransitionsToFaulted_AndCanRecover()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException("Python shared library is unavailable.");
        }

        var missingLibrary = Path.Combine(Path.GetTempPath(), $"missing-python-{Guid.NewGuid():N}");
        await Assert.That(() => PyRuntime.Initialize(new PyRuntimeOptions
        {
            PythonLibraryPath = missingLibrary,
        })).Throws<Exception>();
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Faulted);

        PyRuntime.Initialize();
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Running);
    }

    [Test]
    public async Task AttachToHost_AfterLoadingByPath_IsRefused()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException("Python shared library is unavailable.");
        }

        PyRuntime.Initialize();
        var handle = PyRuntime.NativeLibraryHandle;

        // A process is either embedding CPython or hosted by it. Having loaded libpython by
        // path, attaching to "a hosting interpreter" would bind a second set of P/Invokes to
        // what may be a different copy — so it is refused, running or stopped.
        await Assert.That(() => PyRuntime.AttachToHost(handle))
            .Throws<PyRuntimeException>().WithMessageContaining("already loaded CPython");

        PyRuntime.Shutdown();

        await Assert.That(() => PyRuntime.AttachToHost(handle))
            .Throws<PyRuntimeException>().WithMessageContaining("already loaded CPython");
        await Assert.That(PyRuntime.IsHosted).IsFalse();
    }

    [Test]
    public async Task AttachToHost_RejectsAZeroHandle()
    {
        await Assert.That(() => PyRuntime.AttachToHost(IntPtr.Zero)).Throws<ArgumentException>();
        await Assert.That(PyRuntime.IsHosted).IsFalse();
    }

    [Test]
    public async Task AsyncHost_AdmissionLimitProvidesBackpressure()
    {
        InitializeOrSkip(maximumAsyncOperations: 1);
        using var interpreter = PyRuntime.CreateInterpreter();
        interpreter.Execute("import asyncio\nasync def _limited(): await asyncio.sleep(0.08); return 1");
        using var module = interpreter.ImportModule("__main__");
        using var function = module.GetFunction("_limited");

        var started = System.Diagnostics.Stopwatch.StartNew();
        await Task.WhenAll(function.CallAsync<int>(), function.CallAsync<int>());

        await Assert.That(started.Elapsed).IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(130));
    }

    [Test]
    public async Task Shutdown_DrainsAdmittedAsyncOperation()
    {
        InitializeOrSkip();
        using var interpreter = PyRuntime.CreateInterpreter();
        interpreter.Execute("import asyncio\nasync def _during_shutdown(): await asyncio.sleep(0.05); return 42");
        using var module = interpreter.ImportModule("__main__");
        using var function = module.GetFunction("_during_shutdown");

        var operation = function.CallAsync<int>();
        var shutdown = Task.Run(PyRuntime.Shutdown);

        await Assert.That(await operation).IsEqualTo(42);
        await shutdown;
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Stopped);
    }

    [Test]
    public async Task Shutdown_PastTheTimeout_CancelsAndWaitsForTheCleanup()
    {
        InitializeOrSkip(asyncShutdownTimeout: TimeSpan.FromMilliseconds(100));
        var marker = Path.Combine(Path.GetTempPath(), $"pdn-cleanup-{Guid.NewGuid():N}");
        using var interpreter = PyRuntime.CreateInterpreter();
        interpreter.Execute($$"""
            import asyncio, pathlib
            async def _long_running():
                try:
                    await asyncio.sleep(60)
                finally:
                    await asyncio.sleep(0.1)
                    pathlib.Path(r"{{marker}}").touch()
            """);
        using var module = interpreter.ImportModule("__main__");
        using var function = module.GetFunction("_long_running");

        var operation = function.CallAsync();
        await Task.Delay(100);
        await Task.Run(PyRuntime.Shutdown);

        // Shutdown cancelled the coroutine after the timeout and waited for its finally
        // block, including the await in it, before closing the loop.
        await Assert.That(async () => await operation).Throws<OperationCanceledException>();
        await Assert.That(File.Exists(marker)).IsTrue();
        File.Delete(marker);
    }

    [Test]
    public async Task Shutdown_AbandonsACoroutineThatIgnoresCancellation()
    {
        InitializeOrSkip(asyncShutdownTimeout: TimeSpan.FromMilliseconds(100));
        using var interpreter = PyRuntime.CreateInterpreter();
        interpreter.Execute("""
            import asyncio
            async def _stubborn():
                while True:
                    try:
                        await asyncio.sleep(60)
                    except asyncio.CancelledError:
                        pass
            """);
        using var module = interpreter.ImportModule("__main__");
        using var function = module.GetFunction("_stubborn");

        var operation = function.CallAsync();
        await Task.Delay(100);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(PyRuntime.Shutdown);

        // The timeout plus the five-second cancellation grace, not forever.
        await Assert.That(stopwatch.Elapsed).IsLessThan(TimeSpan.FromSeconds(20));
        await Assert.That(async () => await operation).Throws<OperationCanceledException>();
        await Assert.That(PyRuntime.State).IsEqualTo(PyRuntimeState.Stopped);
    }

    private static void InitializeOrSkip(int maximumAsyncOperations = 256, TimeSpan? asyncShutdownTimeout = null)
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException("Python shared library is unavailable.");
        }

        PyRuntime.Initialize(new PyRuntimeOptions
        {
            ReleaseGilAfterInit = true,
            MaximumConcurrentAsyncOperations = maximumAsyncOperations,
            AsyncShutdownTimeout = asyncShutdownTimeout ?? TimeSpan.FromSeconds(30),
        });
    }
}
