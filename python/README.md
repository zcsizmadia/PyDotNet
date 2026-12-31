# pydotnet

Load [PyDotNet](https://github.com/zcsizmadia/PyDotNet) into a Python process and call C#
classes exported to Python: Python owns the process, and .NET is started inside it (reverse
hosting, [#105](https://github.com/zcsizmadia/PyDotNet/issues/105)). Install
`pydotnet-host`, import `pydotnet`. It needs .NET 10 or later installed (the runtime, not
the SDK).

Exported methods take and return Python's own data without copying where the data allows:
buffers and NumPy arrays as `Span<T>`, .NET `Memory<T>` lent back as a `memoryview`, DLPack
tensors (PyTorch, JAX, CuPy), Arrow tables (pyarrow, Polars, pandas), and `Task` results
awaitable from `asyncio`.

This is not general .NET access: only the classes an assembly exports at build time are
reachable. To load arbitrary assemblies at run time, use
[`pythonnet`](https://github.com/pythonnet/pythonnet). See
[What this is not](https://zcsizmadia.github.io/PyDotNet/guides/exports.html#what-this-is-not).

```python
import pydotnet                         # starts .NET and attaches PyDotNet to this interpreter
pydotnet.evaluate("sum(range(10))")     # '45', evaluated from C# through PyDotNet

calc = pydotnet.load("Calc.dll")        # C# classes marked [PyExport]
calc.Calculator(10).add(5)
```

`load()` returns the Python module the assembly exports, and the module is importable by
name afterwards. A value whose .NET type is neither exported nor converted arrives as a
`pydotnet.Handle`. Python can pass it back to
.NET but not look inside it. `python -m pydotnet stubgen Calc.dll -o typings/` writes the module's
`.pyi` stub, which the source generator produced when the assembly was built. See
[Exporting C# classes to Python](https://zcsizmadia.github.io/PyDotNet/guides/exports.html).

The loader is the Python standard library only: `ctypes` and `hostfxr`. There is no
compiled component and no dependency, which is why it does not use `clr_loader`.
`clr_loader` depends on `cffi`, which ships only version-specific compiled wheels. So the
wheel is `py3-none-any`: one file for every Python version and platform.

## Installing

```bash
pip install pydotnet-host
```

The distribution is `pydotnet-host` (the name `pydotnet` on PyPI belongs to an unrelated
project); the package it installs is still `import pydotnet`. Each
[GitHub release](https://github.com/zcsizmadia/PyDotNet/releases) also carries the wheel.
To build it from a checkout instead:

```bash
python -I python/build_wheel.py --out dist     # needs the .NET SDK
pip install dist/pydotnet_host-*-py3-none-any.whl
```

The wheel carries PyDotNet's managed files, built for .NET 10 and set to run on the newest
.NET installed. It finds a .NET for the interpreter's own architecture where the `dotnet`
host itself looks: `DOTNET_ROOT_<ARCH>` and `DOTNET_ROOT`, the registered install location,
then the default folder (with the `dotnet` command on `PATH` tried just before it). So x64
Python on an ARM64 machine uses the x64 .NET. Set `DOTNET_ROOT` if .NET is somewhere else.

## How it binds to this interpreter

Embedded, PyDotNet loads libpython by path. Hosted, the interpreter is already running,
and a path-loaded libpython could be a second, uninitialized copy: on Linux, `python` is
often statically linked. `import pydotnet` passes the handle this interpreter's own
symbols resolve through (`ctypes.pythonapi`: `sys.dllhandle` on Windows, `dlopen(NULL)`
elsewhere), and every PyDotNet P/Invoke binds to that.

At exit, an `atexit` hook detaches PyDotNet before the interpreter is finalized. It
releases every Python reference .NET holds and stops PyDotNet touching the interpreter
again, so a .NET finalizer that runs later does not call into a finalized interpreter.

## Development

```bash
dotnet build src/PyDotNet.Embedding -c Release -f net11.0
export PYDOTNET_EMBEDDING_DIR="$PWD/src/PyDotNet.Embedding/bin/Release/net11.0"

python -I python/tests/test_hosting.py -v

dotnet build tests/PyDotNet.Hosting.TestLibrary -c Release -f net11.0
export PYDOTNET_TEST_LIBRARY="$PWD/tests/PyDotNet.Hosting.TestLibrary/bin/Release/net11.0/PyDotNet.Hosting.TestLibrary.dll"
python -I python/tests/test_exports.py -v
```

`PYDOTNET_EMBEDDING_DIR` names the directory holding `PyDotNet.Embedding.dll` and its
`runtimeconfig.json`. Without it, the package looks in its own `_runtime` folder, where the
wheel puts them.

The tests use only `unittest` and run in CI on Windows, Linux x64 and arm64, and macOS,
each with a GIL and a free-threaded Python
([workflow](https://github.com/zcsizmadia/PyDotNet/blob/main/.github/workflows/reverse-hosting.yml)).
