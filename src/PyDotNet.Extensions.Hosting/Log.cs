using Microsoft.Extensions.Logging;

using PyDotNet.Runtime;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// Source-generated log messages for the hosting integration, following the same pattern
/// as the runtime's own: no per-call allocation, and no argument evaluation when the level
/// is disabled.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "PyDotNet: initialization skipped — InitializeOnStartup is false.")]
    internal static partial void InitializationSkipped(this ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "PyDotNet: the runtime was already running; the host will leave shutting it down to whoever initialized it.")]
    internal static partial void AlreadyRunning(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "PyDotNet initialized: {Configuration}")]
    internal static partial void RuntimeInitialized(
        this ILogger logger,
        PyEffectiveConfiguration configuration);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PyDotNet virtual environment: {Warning}")]
    internal static partial void VirtualEnvironmentWarning(this ILogger logger, string warning);

    // A Python logging record. The level is the record's, mapped; the category is
    // python.<logger name>.
    [LoggerMessage(Message = "{Message}")]
    internal static partial void PythonRecord(this ILogger logger, LogLevel level, Exception? exception, string message);

    [LoggerMessage(Level = LogLevel.Debug, Message = "PyDotNet: forwarding Python logging at {Level} and above.")]
    internal static partial void ForwardingPythonLogging(this ILogger logger, LogLevel level);

    [LoggerMessage(Level = LogLevel.Debug, Message = "PyDotNet: preloaded module {Module}.")]
    internal static partial void ModulePreloaded(this ILogger logger, string module);

    [LoggerMessage(Level = LogLevel.Debug, Message = "PyDotNet: required package {Package} is installed, version {Version}.")]
    internal static partial void PackageFound(this ILogger logger, string package, string version);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "PyDotNet: the runtime isn't running, so PreloadModules and RequiredPackages were not checked.")]
    internal static partial void StartupChecksSkipped(this ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "PyDotNet: the host's shutdown timeout ran out before the drain finished; it continues in the background, for up to {Timeout} or until the process exits. Set HostOptions.ShutdownTimeout above AsyncShutdownTimeout to let it finish.")]
    internal static partial void DrainCutShort(this ILogger logger, TimeSpan timeout);

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "PyDotNet: draining, allowing up to {Timeout} for in-flight Python work.")]
    internal static partial void Draining(this ILogger logger, TimeSpan timeout);

    [LoggerMessage(Level = LogLevel.Information, Message = "PyDotNet: running {Module}.{Function} in the background.")]
    internal static partial void BackgroundServiceStarting(this ILogger logger, string module, string function);

    [LoggerMessage(Level = LogLevel.Information, Message = "PyDotNet: background coroutine {Module}.{Function} returned; the service has stopped.")]
    internal static partial void BackgroundServiceReturned(this ILogger logger, string module, string function);

    [LoggerMessage(Level = LogLevel.Information, Message = "PyDotNet: background coroutine {Module}.{Function} was cancelled as the host stopped.")]
    internal static partial void BackgroundServiceCancelled(this ILogger logger, string module, string function);
}
