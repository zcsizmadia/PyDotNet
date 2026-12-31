using System.Collections.Concurrent;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;

using TUnit.Core.Exceptions;

namespace PyDotNet.Extensions.Hosting.Tests;

/// <summary>Forwarding Python's <c>logging</c> to <c>ILogger</c> (#211).</summary>
[NotInParallel]
public sealed class PythonLoggingTests
{
    private sealed record Entry(string Category, LogLevel Level, string Message, Exception? Exception);

    private sealed class CapturingProvider : ILoggerProvider
    {
        public ConcurrentQueue<Entry> Entries { get; } = new();

        public ILogger CreateLogger(string categoryName) => new Capturing(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Capturing(CapturingProvider owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
                => owner.Entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), exception));
        }
    }

    private static void RequirePython()
    {
        if (!PythonLibraryLocator.IsAvailable)
        {
            throw new SkipTestException(
                "Python shared library is unavailable. Set PYDOTNET_PYTHON_LIBRARY or install Python 3.x.");
        }
    }

    private static IHost BuildHost(CapturingProvider provider, Action<PyDotNetOptions> configure)
    {
        return Microsoft.Extensions.Hosting.Host
            .CreateDefaultBuilder()
            .ConfigureLogging(logging =>
            {
                _ = logging.ClearProviders();
                _ = logging.AddProvider(provider);
                _ = logging.SetMinimumLevel(LogLevel.Trace);
            })
            .ConfigureServices(services => services.AddPyDotNet(options =>
            {
                options.AsyncShutdownTimeout = TimeSpan.FromSeconds(5);
                options.ForwardPythonLogging = true;
                configure(options);
            }))
            .Build();
    }

    private static Entry[] Python(CapturingProvider provider) =>
        [.. provider.Entries.Where(e => e.Category.StartsWith("python.", StringComparison.Ordinal))];

    [Test]
    public async Task Records_AreForwarded_WithCategoryLevelAndException()
    {
        RequirePython();
        var provider = new CapturingProvider();
        using var host = BuildHost(provider, _ => { });

        await host.StartAsync();
        try
        {
            using var interpreter = PyRuntime.CreateInterpreter();
            interpreter.Execute("""
                import logging
                _log = logging.getLogger("app.orders")
                _log.debug("not forwarded: below Information")
                _log.info("placed order %d", 42)
                _log.warning("stock low")
                try:
                    1 / 0
                except ZeroDivisionError:
                    _log.exception("failed to price")
                logging.getLogger().critical("root says hi")
                del _log
                """);
        }
        finally
        {
            await host.StopAsync();
        }

        var entries = Python(provider);
        await Assert.That(entries.Select(e => $"{e.Category}|{e.Level}|{e.Message}").ToArray()).IsEquivalentTo(
        [
            "python.app.orders|Information|placed order 42",
            "python.app.orders|Warning|stock low",
            "python.app.orders|Error|failed to price",
            "python.root|Critical|root says hi",
        ]);

        var error = entries.Single(e => e.Level == LogLevel.Error).Exception as PythonException;
        await Assert.That(error).IsNotNull();
        await Assert.That(error!.PythonExceptionType).IsEqualTo("ZeroDivisionError");
        await Assert.That(error.Message).Contains("division by zero");
        await Assert.That(error.PythonTraceback).Contains("Traceback");
    }

    [Test]
    public async Task MinimumLevel_LowersTheRootLogger_AndFiltersBelowIt()
    {
        RequirePython();
        var provider = new CapturingProvider();
        using var host = BuildHost(provider, options => options.PythonLoggingMinimumLevel = LogLevel.Debug);

        await host.StartAsync();
        try
        {
            using var interpreter = PyRuntime.CreateInterpreter();
            interpreter.Execute("""
                import logging
                logging.getLogger("lib").log(5, "below DEBUG")
                logging.getLogger("lib").debug("debug detail")
                """);
            using var level = interpreter.Evaluate("__import__('logging').getLogger().level");
            await Assert.That(level.As<int>()).IsEqualTo(10);
        }
        finally
        {
            await host.StopAsync();
        }

        var entries = Python(provider);
        await Assert.That(entries.Select(e => e.Message).ToArray()).IsEquivalentTo(["debug detail"]);
        await Assert.That(entries[0].Level).IsEqualTo(LogLevel.Debug);
    }

    [Test]
    public async Task Stopping_RemovesTheHandler_RestoresTheRootLevel_AndStopsForwarding()
    {
        RequirePython();

        // The app owns the runtime, so it outlives the host and Python can log after stop.
        PyRuntime.Initialize(new PyRuntimeOptions { ReleaseGilAfterInit = true });
        try
        {
            var provider = new CapturingProvider();
            using var host = BuildHost(provider, options => options.InitializeOnStartup = false);

            using var interpreter = PyRuntime.CreateInterpreter();
            interpreter.Execute("import logging; logging.getLogger().setLevel(logging.WARNING)");

            await host.StartAsync();
            using var before = interpreter.Evaluate("len(__import__('logging').getLogger().handlers)");
            using var lowered = interpreter.Evaluate("__import__('logging').getLogger().level");

            await host.StopAsync();

            interpreter.Execute("import logging; logging.getLogger('late').warning('after stop')");
            using var after = interpreter.Evaluate("len(__import__('logging').getLogger().handlers)");

            using var restored = interpreter.Evaluate("__import__('logging').getLogger().level");

            await Assert.That(after.As<int>()).IsEqualTo(before.As<int>() - 1);
            await Assert.That(lowered.As<int>()).IsEqualTo(20);   // INFO while forwarding
            await Assert.That(restored.As<int>()).IsEqualTo(30);  // WARNING again after stop
            await Assert.That(Python(provider).Any(e => e.Message == "after stop")).IsFalse();
        }
        finally
        {
            PyRuntime.Shutdown();
        }
    }
}
