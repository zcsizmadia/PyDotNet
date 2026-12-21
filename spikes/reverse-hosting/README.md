# Reverse hosting spike (Phase 0)

The go/no-go check for [#105](https://github.com/zcsizmadia/PyDotNet/issues/105), tracked in
[#169](https://github.com/zcsizmadia/PyDotNet/issues/169): can a Python process start the CLR
and call C# using **only the standard library**, with no C code and no compiler?

```
Python → ctypes → nethost → hostfxr → load_assembly_and_get_function_pointer → [UnmanagedCallersOnly] C#
```

This is a spike, not a package. It has no PyDotNet reference and is not part of the solution.

## Run it

```bash
dotnet build spikes/reverse-hosting -c Release -o spikes/reverse-hosting/out
python -I spikes/reverse-hosting/spike.py spikes/reverse-hosting/out
```

`-I` runs Python in isolated mode, so nothing outside the standard library can be imported
by accident. CI runs the same two commands on Windows, Linux x64 and arm64, and macOS, each
with a GIL and a free-threaded Python 3.14
([workflow](../../.github/workflows/reverse-hosting-spike.yml)).

## What it checks

| Step | What it proves |
|---|---|
| Locate hostfxr through nethost | `nethost`, shipped next to the assembly as a wheel would ship it, finds the installed runtime |
| Initialize from `runtimeconfig.json` | hostfxr starts a runtime inside a process it does not own |
| Call `Exports.Add`, `Exports.Describe` | A C# `[UnmanagedCallersOnly]` method runs and returns a value |
| Call `Exports.HostIsInitialized` | C# reaches the interpreter that is hosting it, through the host's own library handle |
| Initialize again | A second loader in the same process attaches to the running runtime instead of failing |

The `HostIsInitialized` step matters most for Phase 1. Embedded, PyDotNet loads libpython by
path. Hosted, the interpreter is already in the process, and on Linux the `python` executable
is often statically linked, so a path-loaded libpython would be a second, uninitialized copy.
Resolving symbols through the handle `ctypes.pythonapi` wraps (`sys.dllhandle` on Windows,
`dlopen(NULL)` elsewhere) reaches the interpreter that is actually running.
