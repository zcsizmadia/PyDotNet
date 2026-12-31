---
_layout: landing
---

# PyDotNet

A modern, high-performance, async-aware, zero-copy interop runtime for hosting Python inside .NET.

PyDotNet embeds CPython directly inside your .NET process. No subprocess, no sockets, no
serialisation — just raw function calls across the language boundary with full GIL
awareness and optional zero-copy memory sharing.

> **Which way round?** Mostly, .NET is the host: your application is a .NET process
> that starts and owns a CPython interpreter, and calls and data flow both ways across
> that boundary. The other way round, a Python process can load .NET and call C#
> classes you export at build time: `pip install pydotnet-host`, then `import pydotnet`
> (see [Exporting C# classes to Python](../docs/exports.md)). To load arbitrary assemblies
> from Python, use [`pythonnet`](https://github.com/pythonnet/pythonnet).

```csharp
PyRuntime.Initialize();

using var interpreter = PyRuntime.CreateInterpreter();
using var math = interpreter.ImportModule("math");
using var result = math.Call("sqrt", 144.0);

Console.WriteLine(result.As<double>());   // 12
```

## Where to start

| | |
|---|---|
| **[API reference](apidoc/index.md)** | Every public type and member, generated from the source |
| **[Virtual environments and isolation](../docs/virtual-environments.md)** | Point PyDotNet at a venv; control what the interpreter can see |
| **[Async hosting](../docs/async-hosting.md)** | Driving Python `asyncio` from .NET tasks in production |
| **[Exception handling](../docs/exceptions.md)** | Catching Python errors by type, and following their causes |
| **[Callbacks](../docs/callbacks.md)** | Passing .NET methods to Python as callables |
| **[Hosting and dependency injection](../docs/hosting.md)** | AddPyDotNet, configuration binding, and the health check |
| **[Exporting C# classes to Python](../docs/exports.md)** | The other direction: a Python process calling C# you export (`pip install pydotnet-host`) |
| **[Performance](../docs/performance.md)** | Benchmarks, and where the zero-copy paths apply |
| **[NativeAOT and trimming](../docs/native-aot.md)** | Publishing with `PublishAot`, and the conversions generated at build time |
| **[Observability](../docs/observability.md)** | OpenTelemetry traces and metrics |

## Plugin packages

Typed, idiomatic C# wrappers for popular Python libraries, built on the core runtime:

| Package | Guide |
|---|---|
| `PyDotNet.NumPy` | [NumPy](../docs/numpy.md) |
| `PyDotNet.DataFrames` | [Pandas and Polars](../docs/dataframes.md) |
| `PyDotNet.Torch` | [PyTorch](../docs/torch.md) |
| `PyDotNet.Matplotlib` | [Matplotlib](../docs/matplotlib.md) |
| `PyDotNet.Arrow` | [Apache Arrow](../docs/arrow.md) |
| `PyDotNet.Extensions.Hosting` | [Hosting and dependency injection](../docs/hosting.md) |

## Supported versions

.NET 10 and 11 · CPython 3.11 through 3.15, standard or free-threaded builds ·
Windows, Linux (x64 and arm64), macOS (Apple Silicon)

> The full narrative documentation — installation, quick start, marshaling, buffers,
> DLPack, the async bridge and more — lives in the
> [README](https://github.com/zcsizmadia/PyDotNet#readme).
