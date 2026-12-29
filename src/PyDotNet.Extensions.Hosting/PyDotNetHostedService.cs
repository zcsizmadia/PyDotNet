using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using PyDotNet.Exceptions;
using PyDotNet.Runtime;

namespace PyDotNet.Extensions.Hosting;

/// <summary>
/// Initializes the Python runtime when the host starts and drains it when the host stops.
/// </summary>
/// <remarks>
/// <para>
/// Registered by <see cref="ServiceCollectionExtensions.AddPyDotNet(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>.
/// Startup and shutdown ordering then belong to the host, which is the point: hand-rolling
/// this means remembering to call <see cref="PyRuntime.Shutdown"/> on every exit path,
/// including the ones that are easy to forget.
/// </para>
/// </remarks>
public sealed class PyDotNetHostedService : IHostedService
{
    private readonly PyDotNetOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PyDotNetHostedService> _logger;
    private readonly PyDotNetStartupReport _report;
    private PythonLoggingForwarder? _loggingForwarder;

    // Whether this service brought the runtime up, and so owns shutting it down. A runtime
    // initialized by someone else (InitializeOnStartup = false, or already running when the
    // host started) is theirs to shut down.
    private bool _initializedRuntime;

    /// <summary>Creates the hosted service, with a startup report of its own.</summary>
    public PyDotNetHostedService(
        IOptions<PyDotNetOptions> options,
        ILoggerFactory loggerFactory,
        ILogger<PyDotNetHostedService> logger)
        : this(options, loggerFactory, logger, new PyDotNetStartupReport())
    {
    }

    /// <summary>
    /// Creates the hosted service, recording what startup finds in
    /// <paramref name="report"/>. Resolved from dependency injection.
    /// </summary>
    public PyDotNetHostedService(
        IOptions<PyDotNetOptions> options,
        ILoggerFactory loggerFactory,
        ILogger<PyDotNetHostedService> logger,
        PyDotNetStartupReport report)
    {
        ArgumentNullException.ThrowIfNull(options);

        _options = options.Value;
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _report = report ?? throw new ArgumentNullException(nameof(report));
    }

    /// <summary>
    /// Initializes the runtime, unless configuration asked it not to, then checks
    /// <see cref="PyDotNetOptions.RequiredPackages"/> and imports
    /// <see cref="PyDotNetOptions.PreloadModules"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A required package is missing or has the wrong version, or a module failed to import.
    /// A runtime this service initialized is shut down again first.
    /// </exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_options.InitializeOnStartup)
        {
            _logger.InitializationSkipped();
            RunStartupChecks();
            return Task.CompletedTask;
        }

        if (_options.UseHostLogger)
        {
            // Before Initialize, so the interpreter discovery and virtual environment
            // findings are logged rather than discarded. PyDotNet's default logger is a
            // null logger, and the venv mismatch warning is one of the things it drops.
            PyRuntime.SetLogger(_loggerFactory.CreateLogger("PyDotNet"));
        }

        var wasRunning = PyRuntime.State == PyRuntimeState.Running;
        PyRuntime.Initialize(_options.ToRuntimeOptions());
        _initializedRuntime = !wasRunning;
        if (wasRunning)
        {
            _logger.AlreadyRunning();
        }

        var configuration = PyRuntime.EffectiveConfiguration;
        if (configuration is not null)
        {
            _logger.RuntimeInitialized(configuration);

            if (configuration.VirtualEnvironmentWarning is { Length: > 0 } warning)
            {
                _logger.VirtualEnvironmentWarning(warning);
            }
        }

        try
        {
            RunStartupChecks();
        }
        catch
        {
            // The host won't call StopAsync for a service whose start failed, so release a
            // runtime this service brought up before the failure propagates.
            Interlocked.Exchange(ref _loggingForwarder, null)?.Uninstall();
            if (_initializedRuntime)
            {
                _initializedRuntime = false;
                PyRuntime.Shutdown();
            }

            throw;
        }

        return Task.CompletedTask;
    }

    private void RunStartupChecks()
    {
        var forwardLogging = _options.ForwardPythonLogging && _options.PythonLoggingMinimumLevel != LogLevel.None;
        if (_options.RequiredPackages.Count == 0 && _options.PreloadModules.Count == 0 && !forwardLogging)
        {
            return;
        }

        if (PyRuntime.State != PyRuntimeState.Running)
        {
            _logger.StartupChecksSkipped();
            return;
        }

        using var interpreter = PyRuntime.CreateInterpreter();

        // Before preloading, so what the preloaded modules log at import is forwarded too.
        if (forwardLogging)
        {
            _loggingForwarder = new PythonLoggingForwarder(_loggerFactory);
            _loggingForwarder.Install(interpreter, _options.PythonLoggingMinimumLevel);
            _logger.ForwardingPythonLogging(_options.PythonLoggingMinimumLevel);
        }

        CheckRequiredPackages(interpreter);
        PreloadModules(interpreter);
    }

    private void CheckRequiredPackages(PyInterpreter interpreter)
    {
        var problems = new List<string>();
        foreach (var text in _options.RequiredPackages)
        {
            if (!PackageRequirement.TryParse(text, out var requirement, out var error))
            {
                problems.Add(error!);
                continue;
            }

            string version;
            try
            {
                // The name is validated as [A-Za-z0-9._-], so it is safe to quote.
                using var result = interpreter.Evaluate(
                    $"__import__('importlib.metadata').metadata.version('{requirement!.Name}')");
                version = result.As<string>();
            }
            catch (PythonException ex) when (ex.PythonExceptionType.EndsWith("PackageNotFoundError", StringComparison.Ordinal))
            {
                problems.Add($"'{requirement!.Name}' is not installed (required: '{requirement.Text}').");
                continue;
            }

            if (!requirement.IsSatisfiedBy(version))
            {
                problems.Add($"'{requirement.Name}' {version} is installed, but '{requirement.Text}' is required.");
                continue;
            }

            _report.AddPackage(requirement.Name, version);
            _logger.PackageFound(requirement.Name, version);
        }

        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "PyDotNet: RequiredPackages are not satisfied: " + string.Join(" ", problems));
        }
    }

    private void PreloadModules(PyInterpreter interpreter)
    {
        foreach (var module in _options.PreloadModules)
        {
            try
            {
                interpreter.ImportModule(module).Dispose();
            }
            catch (PythonException ex)
            {
                throw new InvalidOperationException(
                    $"PyDotNet: PreloadModules: importing '{module}' failed: {ex.Message}", ex);
            }

            _report.AddPreloadedModule(module);
            _logger.ModulePreloaded(module);
        }
    }

    /// <summary>
    /// Drains in-flight Python async work and releases the runtime's managed resources, if
    /// this service initialized the runtime.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A runtime the service didn't initialize (because <see cref="PyDotNetOptions.InitializeOnStartup"/>
    /// is <see langword="false"/>, or because it was already running when the host started)
    /// is left running: whoever initialized it shuts it down.
    /// </para>
    /// <para>
    /// <see cref="PyRuntime.Shutdown"/> blocks for up to
    /// <see cref="PyDotNetOptions.AsyncShutdownTimeout"/> while admitted operations finish,
    /// so it runs off the thread the host is stopping on.
    /// </para>
    /// <para>
    /// <paramref name="cancellationToken"/> is the host's: it fires when the host's own
    /// shutdown timeout (<c>HostOptions.ShutdownTimeout</c>) runs out. This method then
    /// returns, logging a warning that the drain was cut short, so the host's other services
    /// can stop; the drain carries on in the background for as long as the process lives.
    /// Set the host's timeout above <see cref="PyDotNetOptions.AsyncShutdownTimeout"/> to let
    /// the drain finish.
    /// </para>
    /// </remarks>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // Before draining, while the runtime and the host's logger factory are both alive.
        // Records logged after this point are dropped.
        Interlocked.Exchange(ref _loggingForwarder, null)?.Uninstall();

        if (!_initializedRuntime || PyRuntime.State != PyRuntimeState.Running)
        {
            return;
        }

        _initializedRuntime = false;

        _logger.Draining(_options.AsyncShutdownTimeout);

        var shutdown = Task.Run(PyRuntime.Shutdown, CancellationToken.None);
        try
        {
            await shutdown.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.DrainCutShort(_options.AsyncShutdownTimeout);

            // Still running; observe its outcome so a failure isn't an unobserved exception.
            _ = shutdown.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }
}
