using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// Forwards records from Python's <c>logging</c> module to <see cref="ILogger"/>: a
/// <c>logging.Handler</c> on the root logger that calls back into .NET.
/// </summary>
/// <remarks>
/// <para>
/// The callback runs with the GIL held, on whichever thread logged. It never calls back
/// into Python; it maps the record and hands it to the logger.
/// </para>
/// <para>
/// Python's root logger defaults to WARNING, so <see cref="Install"/> lowers it to the
/// forwarding level when it is higher; otherwise no INFO record would ever reach the handler.
/// That also lets other root handlers (one from <c>logging.basicConfig()</c>, say) see the
/// lower levels, unless they set a level of their own. <see cref="Uninstall"/> puts the
/// previous level back, unless something else has changed it since.
/// </para>
/// <para>
/// Records arriving after <see cref="Uninstall"/> are dropped: the flag is cleared before
/// the handler is removed, so a record emitted concurrently with shutdown goes nowhere
/// rather than reaching a logger factory the host may already have disposed.
/// </para>
/// </remarks>
internal sealed class PythonLoggingForwarder
{
    // The handler class and its install/uninstall helpers, executed in a private namespace
    // so nothing is added to __main__. The record's traceback is formatted without the
    // "Type: message" line, which PythonException.ToString adds itself.
    private const string Source = """
        import logging, traceback

        class PyDotNetHandler(logging.Handler):
            def __init__(self, forward, level):
                super().__init__(level)
                self._forward = forward

            def emit(self, record):
                try:
                    kind = message = tb = None
                    if record.exc_info and record.exc_info[0] is not None:
                        kind = record.exc_info[0].__name__
                        message = str(record.exc_info[1])
                        tb = "Traceback (most recent call last):\n" + "".join(traceback.format_tb(record.exc_info[2]))
                    self._forward(record.name, record.levelno, record.getMessage(), kind, message, tb)
                except Exception:
                    self.handleError(record)

            def detach(self):
                root = logging.getLogger()
                root.removeHandler(self)
                # Restore the root level install lowered, unless someone has set it since.
                if self._lowered is not None and root.level == self.level:
                    root.setLevel(self._lowered)

        def install(forward, level):
            handler = PyDotNetHandler(forward, level)
            handler._lowered = None
            root = logging.getLogger()
            root.addHandler(handler)
            if root.level > level:
                handler._lowered = root.level
                root.setLevel(level)
            return handler
        """;

    private readonly ILoggerFactory _loggerFactory;
    private readonly ConcurrentDictionary<string, ILogger> _loggers = new(StringComparer.Ordinal);
    private volatile bool _active;
    private PyObject? _handler;

    public PythonLoggingForwarder(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    /// <summary>Maps an <see cref="LogLevel"/> to the Python level that admits it.</summary>
    internal static int ToPythonLevel(LogLevel level) => level switch
    {
        LogLevel.Trace => 1,
        LogLevel.Debug => 10,
        LogLevel.Information => 20,
        LogLevel.Warning => 30,
        LogLevel.Error => 40,
        _ => 50,
    };

    /// <summary>Maps a Python record level to a <see cref="LogLevel"/>.</summary>
    internal static LogLevel FromPythonLevel(int level) => level switch
    {
        >= 50 => LogLevel.Critical,
        >= 40 => LogLevel.Error,
        >= 30 => LogLevel.Warning,
        >= 20 => LogLevel.Information,
        >= 10 => LogLevel.Debug,
        _ => LogLevel.Trace,
    };

    /// <summary>Adds the handler to Python's root logger.</summary>
    public void Install(PyInterpreter interpreter, LogLevel minimumLevel)
    {
        // Passed as an escaped Python string literal.
        using var install = interpreter.Evaluate(
            "(lambda ns: (exec(" + PythonLiteral(Source) + ", ns), ns['install'])[1])({})");

        _active = true;
        var forward = new Action<string, int, string, string?, string?, string?>(Forward);
        using var callback = PyObject.FromDelegate(forward);
        _handler = install.Call(callback, ToPythonLevel(minimumLevel));
    }

    /// <summary>Stops forwarding and removes the handler. Safe to call more than once.</summary>
    public void Uninstall()
    {
        _active = false;
        using var handler = Interlocked.Exchange(ref _handler, null);
        if (handler is null || PyRuntime.State != PyRuntimeState.Running)
        {
            return;
        }

        using var detach = handler.GetAttr("detach");
        using var _ = detach.Call();
    }

    private void Forward(string name, int level, string message, string? excType, string? excMessage, string? traceback)
    {
        if (!_active)
        {
            return;
        }

        var logger = _loggers.GetOrAdd(name, static (n, factory) => factory.CreateLogger("python." + n), _loggerFactory);
        var logLevel = FromPythonLevel(level);
        if (!logger.IsEnabled(logLevel))
        {
            return;
        }

        var exception = excType is null
            ? null
            : new PythonException(excType, excMessage ?? string.Empty, traceback);
        logger.PythonRecord(logLevel, exception, message);
    }

    private static string PythonLiteral(string text) =>
        "'" + text.Replace("\\", "\\\\", StringComparison.Ordinal)
                  .Replace("'", "\\'", StringComparison.Ordinal)
                  .Replace("\r", "\\r", StringComparison.Ordinal)
                  .Replace("\n", "\\n", StringComparison.Ordinal) + "'";
}
