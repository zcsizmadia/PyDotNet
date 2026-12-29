using System.Collections.Concurrent;
using System.Diagnostics;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using PyDotNet.Native;
using PyDotNet.Runtime;

using TUnit.Core.Exceptions;

namespace PyDotNet.Extensions.Hosting.Tests;

/// <summary>StopAsync honours the host's shutdown token (#212).</summary>
[NotInParallel]
public sealed class ShutdownTimeoutTests
{
    private sealed class WarningCapture : ILoggerProvider
    {
        public ConcurrentQueue<string> Warnings { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capture(this);

        public void Dispose()
        {
        }

        private sealed class Capture(WarningCapture owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning)
                {
                    owner.Warnings.Enqueue(formatter(state, exception));
                }
            }
        }
    }

    [Test]
    public async Task Stop_ReturnsWhenTheHostTimesOut_AndTheDrainFinishesInTheBackground()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException("Python shared library is unavailable.");
        }

        var capture = new WarningCapture();
        using var host = Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                _ = logging.ClearProviders();
                _ = logging.AddProvider(capture);
            })
            .ConfigureServices(services =>
            {
                _ = services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromMilliseconds(200));
                _ = services.AddPyDotNet(o => o.AsyncShutdownTimeout = TimeSpan.FromSeconds(30));
            })
            .Build();

        await host.StartAsync();

        Task<int> operation;
        using (var interpreter = PyRuntime.CreateInterpreter())
        {
            interpreter.Execute("import asyncio\nasync def _slow_drain(): await asyncio.sleep(1.5); return 7");
            using var module = interpreter.ImportModule("__main__");
            using var function = module.GetFunction("_slow_drain");
            operation = function.CallAsync<int>();
        }

        var stopping = Stopwatch.StartNew();
        await host.StopAsync();
        stopping.Stop();

        // Returned at the host's timeout, not after the 1.5 s the drain needs.
        await Assert.That(stopping.Elapsed).IsLessThan(TimeSpan.FromSeconds(1));
        await Assert.That(capture.Warnings.Any(w => w.Contains("shutdown timeout ran out", StringComparison.Ordinal))).IsTrue();

        // The drain carried on: the admitted operation completes, then the runtime stops.
        await Assert.That(await operation).IsEqualTo(7);
        var deadline = Stopwatch.StartNew();
        while (PyRuntime.State == PyRuntimeState.Running && deadline.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(50);
        }

        await Assert.That(PyRuntime.State).IsNotEqualTo(PyRuntimeState.Running);
    }
}
