using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using PyDotNet.Runtime;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// A hosted service that runs a Python coroutine, an <c>async def</c> function in a module,
/// for the life of the host. Stopping the host cancels it.
/// </summary>
/// <remarks>
/// <para>
/// Use it directly, with
/// <see cref="ServiceCollectionExtensions.AddPyBackgroundService(Microsoft.Extensions.DependencyInjection.IServiceCollection, string, string)"/>,
/// or derive from it to pass arguments with <see cref="GetArguments"/>.
/// </para>
/// <para>
/// When the host stops, the coroutine's asyncio task is cancelled, so <c>CancelledError</c>
/// is raised at its current <c>await</c>. Its <c>finally</c> blocks and
/// <c>except CancelledError</c> handlers run before the service reports itself stopped,
/// within the host's shutdown timeout.
/// </para>
/// <para>
/// If the coroutine returns, the service stops and the host carries on. If it raises, the
/// host applies <c>HostOptions.BackgroundServiceExceptionBehavior</c>, which by default
/// stops the host and logs the exception.
/// </para>
/// <para>
/// Register it after <c>AddPyDotNet</c>. The host starts its services in order, so the
/// runtime is up by the time this one starts, and stops them in reverse, so the coroutine is
/// cancelled before the runtime drains.
/// </para>
/// </remarks>
public class PyBackgroundService : BackgroundService
{
    private readonly ILogger _logger;

    /// <summary>Creates a service that runs <c><paramref name="moduleName"/>.<paramref name="functionName"/>()</c>.</summary>
    /// <param name="moduleName">The module to import, such as <c>app.worker</c>.</param>
    /// <param name="functionName">The <c>async def</c> function in it to run.</param>
    /// <param name="logger">Where to log starting and stopping; nothing is logged when null.</param>
    public PyBackgroundService(string moduleName, string functionName, ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);
        ArgumentException.ThrowIfNullOrWhiteSpace(functionName);
        ModuleName = moduleName;
        FunctionName = functionName;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <summary>The module the coroutine function is in.</summary>
    public string ModuleName { get; }

    /// <summary>The coroutine function's name.</summary>
    public string FunctionName { get; }

    /// <summary>
    /// The positional arguments to call the function with, converted as any PyDotNet call
    /// converts them. Called once, when the service starts. None by default.
    /// </summary>
    protected virtual object?[] GetArguments() => [];

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Off the host's startup path: importing a module can be slow.
        await Task.Yield();

        if (!PyRuntime.IsInitialized)
        {
            throw new InvalidOperationException(
                $"The Python runtime isn't running, so {ModuleName}.{FunctionName} can't start. "
                + "Register the service after AddPyDotNet, and leave HostOptions.ServicesStartConcurrently off.");
        }

        using var python = PyRuntime.CreateInterpreter();
        using var module = python.ImportModule(ModuleName);

        _logger.BackgroundServiceStarting(ModuleName, FunctionName);
        try
        {
            await module.CallAsync(FunctionName, GetArguments(), stoppingToken).ConfigureAwait(false);
            _logger.BackgroundServiceReturned(ModuleName, FunctionName);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.BackgroundServiceCancelled(ModuleName, FunctionName);
        }
    }
}
