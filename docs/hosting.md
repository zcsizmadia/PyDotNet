# Hosting and dependency injection

`PyDotNet.Extensions.Hosting` wires the runtime into a `Microsoft.Extensions.Hosting`
application: startup and shutdown belong to the host, the interpreter settings come from
configuration, and `PyInterpreter` is injectable.

```bash
dotnet add package PyDotNet.Extensions.Hosting
```

```csharp
builder.Services.AddPyDotNet();
builder.Services.AddHealthChecks().AddPyDotNet();
```

That is the whole integration. Without it, hosting PyDotNet means hand-rolling an
`IHostedService` and remembering to call `PyRuntime.Shutdown()` on every exit path —
including the ones that are easy to forget.

## What `AddPyDotNet` registers

| Registration | Lifetime | Purpose |
|---|---|---|
| `PyDotNetHostedService` | singleton `IHostedService` | Initializes at startup, drains at shutdown |
| `PyInterpreter` | scoped | Injectable, disposed with the scope |
| `PyDotNetOptions` | `IOptions<>` | Bound from the `PyDotNet` configuration section |

Everything uses `TryAdd`, so a library registering PyDotNet and an application registering
it again produce one hosted service, not two.

## Configuration

Settings bind from the `PyDotNet` section, so a deployment can change which interpreter is
used without a rebuild — which is the setting most likely to differ between environments:

```json
{
  "PyDotNet": {
    "VirtualEnvironmentPath": "/srv/app/.venv",
    "AdditionalSysPaths": [ "/opt/myapp/python" ],
    "SysPathPlacement": "Prepend",
    "MaximumConcurrentAsyncOperations": 64,
    "AsyncShutdownTimeout": "00:00:10",
    "RequiredPackages": [ "numpy>=2,<3", "pandas" ],
    "PreloadModules": [ "numpy", "app.model" ],
    "Isolation": {
      "Isolated": true
    }
  }
}
```

The interpreter and isolation options are described under [Virtual environments and
isolation](virtual-environments.md). The rest are runtime settings a server cares about,
and four that only mean something to a host:

| Setting | Default | Effect |
|---|---|---|
| `ReleaseGilAfterInit` | `true` | Releases the GIL once initialization finishes, so thread-pool threads can each take it |
| `MaximumConcurrentAsyncOperations` | 256 | How many Python async operations are admitted at once |
| `InitializeOnStartup` | `true` | Set false when something else in the process owns initialization; the health check and injection still apply, and the host leaves shutdown to that owner |
| `UseHostLogger` | `true` | Hands the host's `ILoggerFactory` to PyDotNet before `Initialize` |
| `AsyncShutdownTimeout` | 30s | How long the drain waits for in-flight Python async work |
| `RequiredPackages` | none | Packages, with optional versions, that must be installed; checked at startup (see below) |
| `PreloadModules` | none | Modules imported at startup, in order (see below) |
| `ForwardPythonLogging` | `false` | Forwards Python `logging` records to `ILogger` (see below) |
| `PythonLoggingMinimumLevel` | `Information` | The lowest level forwarded |

The settings are validated when the host starts, before any hosted service runs, and every
problem is reported at once in an `OptionsValidationException` that names the setting: an
out-of-range number, contradictory isolation flags, a malformed requirement or an empty
module name. Whether paths such as `VirtualEnvironmentPath` exist is checked by
`Initialize` instead, because validation also runs whenever the options are read, possibly
on a machine without them.

Other overloads bind a different section, or apply code after binding:

```csharp
services.AddPyDotNet("Interop:Python");

services.AddPyDotNet(options => options.VirtualEnvironmentPath = resolvedVenv);

services.AddPyDotNet(configuration.GetSection("Anywhere"));
```

The `configure` delegate runs **after** binding, so code overrides `appsettings.json` for
what it sets and leaves the rest deployable. That ordering is what lets an application pin
the one setting it must control without taking over the others.

### Why a separate options type

`PyRuntimeOptions` is init-only. Every setting on it is read by CPython once, during
initialization, and cannot be changed afterwards — a type that could be mutated later would
misrepresent what it controls. That is the right shape for the runtime and the wrong shape
for the options pattern, which hands a mutable instance to each `Configure` callback in
turn.

`PyDotNetOptions` is that mutable form. It binds from configuration, passes through any
`configure` delegate, and is converted once at startup — after which the runtime type is
immutable again, and the settings genuinely are.

## Using the interpreter

`PyInterpreter` is registered scoped, so it can be injected and is disposed with the scope
that created it:

```csharp
app.MapGet("/summary", (PyInterpreter python) =>
{
    using var result = python.Evaluate("analytics.summarise()");
    return result.As<string>();
});
```

Outside a request, take a scope explicitly:

```csharp
using var scope = scopeFactory.CreateScope();
var python = scope.ServiceProvider.GetRequiredService<PyInterpreter>();
```

An interpreter is a cheap handle on the process-wide runtime, so creating one per scope
costs almost nothing. Resolving one before the host has started throws, because the runtime
is not initialized yet — register hosted services that use Python **after** `AddPyDotNet`,
and the host starts them in that order. That ordering holds only while the host starts its
services one at a time, the default: with `HostOptions.ServicesStartConcurrently` set, a
later service can run before the runtime is up.

## Startup and shutdown

**Startup** hands the host's `ILoggerFactory` to PyDotNet, initializes the runtime, and logs
the effective configuration — which interpreter was resolved, which version, what was
applied. Any virtual environment mismatch is logged as a warning. PyDotNet's default logger
discards everything, so without this that warning goes nowhere.

Then it checks **`RequiredPackages`** through `importlib.metadata`, and imports
**`PreloadModules`**:

- A missing package, a wrong version or a module that fails to import fails startup with
  an `InvalidOperationException` saying which, instead of the first request that needs it
  failing. A runtime the host initialized is shut down again first.
- The first request doesn't pay for importing a large module.
- Nothing is ever installed: this is a check, not pip.

Requirements take a subset of PEP 440: `==`, `!=`, `>=`, `<=`, `>`, `<`, `~=` and
`==X.Y.*`, joined by commas (`numpy>=2,<3`). Versions are compared on their release numbers;
pre-release and local tags are ignored, and extras and environment markers aren't accepted.
The versions found, and the modules preloaded, appear in the health check and in
`PyDotNetStartupReport`, which can be injected.

**Shutdown** stops admitting Python async work, waits up to `AsyncShutdownTimeout` for
in-flight operations to finish, and releases the runtime's managed resources. It runs off
the thread the host is stopping on, because the drain blocks. It happens only if the
service initialized the runtime: one initialized elsewhere (`InitializeOnStartup = false`,
or already running when the host started) is left to its owner.

The host's own shutdown timeout applies on top. If it runs out first, the service stops
waiting, logs a warning that the drain was cut short, and returns so the host's other
services can stop; the drain carries on in the background until it finishes or the process
exits. To let it finish, set the host's timeout above `AsyncShutdownTimeout`:

```csharp
builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(15));
builder.Services.AddPyDotNet(o => o.AsyncShutdownTimeout = TimeSpan.FromSeconds(10));
```

See [Production async hosting](async-hosting.md) for what the drain actually waits on.

## Background coroutines

`PyBackgroundService` runs an `async def` function for the life of the host, as a
`BackgroundService`:

```csharp
builder.Services.AddPyDotNet(o => o.AdditionalSysPaths.Add("python"));
builder.Services.AddPyBackgroundService("app.worker", "consume_queue");
```

```python
# python/app/worker.py
async def consume_queue():
    async with connect() as queue:      # cleaned up when the host stops
        async for message in queue:
            await handle(message)
```

- **Stopping.** When the host stops, the coroutine's task is cancelled: `CancelledError` is
  raised at its current `await`, and the service stops once the coroutine has finished, after
  its `except CancelledError` and `finally` blocks. That has to fit in the host's
  `ShutdownTimeout`.
- **Returning.** If the coroutine returns, its service stops and the host carries on.
- **Raising.** An exception goes to the host's `BackgroundServiceExceptionBehavior`, which by
  default logs it and stops the host.
- **Order.** Register it after `AddPyDotNet`. The host starts services in order, so the runtime
  is up first, and stops them in reverse, so the coroutine is cancelled before the runtime
  drains.

Each `AddPyBackgroundService` call adds a service, so several coroutines can run side by side.
To pass arguments, derive from it:

```csharp
public sealed class Consumer(IOptions<QueueOptions> options, ILogger<Consumer> logger)
    : PyBackgroundService("app.worker", "consume_queue", logger)
{
    protected override object?[] GetArguments() => [options.Value.QueueName];
}

builder.Services.AddHostedService<Consumer>();
```

## Python logging

Python libraries log through the `logging` module, which in a host goes to stderr
unstructured, or nowhere. With `ForwardPythonLogging` on, a handler on Python's root
logger forwards each record to `ILogger`:

| Python record | `ILogger` |
|---|---|
| Logger name (`app.orders`, `root`) | Category `python.app.orders`, `python.root` |
| `DEBUG`, `INFO`, `WARNING`, `ERROR`, `CRITICAL` | `Debug`, `Information`, `Warning`, `Error`, `Critical`; below `DEBUG` is `Trace` |
| `record.getMessage()` | The message, as `{Message}` |
| `exc_info` (`log.exception(...)`) | A `PythonException` with the type, message and traceback |

```csharp
builder.Services.AddPyDotNet(o =>
{
    o.ForwardPythonLogging = true;
    o.PythonLoggingMinimumLevel = LogLevel.Debug;
});

// The host's filters apply on top, per category.
builder.Logging.AddFilter("python.urllib3", LogLevel.Warning);
```

Python's root logger is lowered to `PythonLoggingMinimumLevel` if it is higher (its default
is `WARNING`), so `INFO` records reach the handler at all. Things to know:

- The handler is installed at startup, before `PreloadModules`, so what those modules log
  on import is forwarded. Records logged before that are not.
- It is removed when shutdown begins; records logged after that are dropped.
- It runs with the GIL held, on the thread that logged. A provider that writes
  synchronously to a slow sink holds up every Python thread while it does; the console
  provider and most others queue instead.

## Telemetry

The core library emits traces and metrics through an `ActivitySource` and a `Meter`, both
named `PyDotNet`: activities for imports, execution, evaluation and calls, and metrics for
operation counts, errors, latency, runtime transitions, and active interpreters, objects and
async operations. Nothing in the hosting package is needed to collect them:

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t.AddSource(PyRuntimeDiagnostics.ActivitySourceName))
    .WithMetrics(m => m.AddMeter(PyRuntimeDiagnostics.MeterName));
```

See [Observability](observability.md) for every instrument, its unit and its tags. For
Python's own `logging` output, see [Python logging](#python-logging) above.

## Health check

```csharp
builder.Services.AddHealthChecks().AddPyDotNet();

app.MapHealthChecks("/health");
```

| Status | Meaning |
|---|---|
| `Healthy` | The runtime is running |
| `Degraded` | Running, but the configured virtual environment appears to belong to a different Python installation than the library that was loaded |
| `Unhealthy` | The runtime is not running — never initialized, faulted, or already drained |

The check carries the resolved library path, Python version, GIL state, which
initialization API ran, and the virtual environment and `sys.path` settings that were
applied. Interpreter discovery has several fallbacks, so a deployment that starts
successfully may still not be running the interpreter its author intended — and that is
the sort of thing a health endpoint should be able to answer without anyone shelling into
the container. With `RequiredPackages` set it also carries each package's installed version
(`package:numpy` = `2.3.1`), and with `PreloadModules`, the modules imported.

The mismatch is `Degraded` rather than `Unhealthy` deliberately: the process is serving
requests, and the check is a path comparison that layouts vary enough to make advisory.
Failing a deployment over it would reject working setups; leaving it invisible is how it
goes unnoticed until an import fails in production.

For the full picture — `sys.path` in search order, `sys.prefix` against `sys.base_prefix` —
`PyRuntime.GetDiagnosticsReport()` returns it as text, which suits a separate diagnostics
endpoint or a startup log.

## Sample

```bash
dotnet run --project samples/PyDotNet.Sample.Hosting
```

A console host showing the registration, an injected interpreter, the health check output,
and the drain on shutdown. An ASP.NET Core application is the same three lines in
`Program.cs`, plus `MapHealthChecks`.
