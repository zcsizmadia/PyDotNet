# API reference

Generated from the source. Every public type and member in PyDotNet carries XML
documentation — the build enforces it, so nothing here is an empty stub.

## Core runtime — `PyDotNet`

| Namespace | What lives there |
|---|---|
| `PyDotNet.Runtime` | `PyRuntime`, `PyInterpreter`, `PyRuntimeOptions`, `PyIsolationOptions` — lifecycle and configuration |
| `PyDotNet.Types` | `PyObject`, `PyModule`, `PyBuffer`, `PyMemoryView`, `PyTensor`, the typed collections and the async primitives |
| `PyDotNet` | `PyConversionAttribute` — names types whose conversions NativeAOT needs generated |
| `PyDotNet.Iterators` | `PyIterator` — iterating Python iterables and async iterables from .NET |
| `PyDotNet.DataFrames` | `ArrowExport`, `ArrowInterface`, `PyArrowBridge` — the Arrow C interfaces, in core (not the `PyDotNet.DataFrames` package) |
| `PyDotNet.Exports` | `[PyExport]`, `[PyModule]`, `[PyName]`, `[PyIgnore]` and `PyHandle` — exporting C# classes to a Python process |
| `PyDotNet.Exceptions` | `PythonException` and the typed subclasses it is caught by, `PyRuntimeException`, `PyInteropException` |
| `PyDotNet.Native` | `PythonLibraryLocator` and the interop surface |

## Plugin packages

| Namespace | Package |
|---|---|
| `PyDotNet.NumPy` | `PyDotNet.NumPy` |
| `PyDotNet.DataFrames` | `PyDotNet.DataFrames` (pandas and Polars; core's Arrow types share the namespace) |
| `PyDotNet.Torch` | `PyDotNet.Torch` |
| `PyDotNet.Matplotlib` | `PyDotNet.Matplotlib` |
| `PyDotNet.Arrow` | `PyDotNet.Arrow` |
| `PyDotNet.Extensions.Hosting` | `PyDotNet.Extensions.Hosting` |

## Starting points

Most applications begin with three types, all in `PyDotNet.Runtime`:

- **`PyRuntime`** — initialize once, per process
- **`PyRuntimeOptions`** — which interpreter, and what it may see
- **`PyInterpreter`** — import modules and run code

For pointing PyDotNet at a virtual environment or isolating the interpreter, see
[Virtual environments and isolation](../../docs/virtual-environments.md). In an application
with a host, `services.AddPyDotNet()` does the lifecycle instead — see
[Hosting and dependency injection](../../docs/hosting.md).
