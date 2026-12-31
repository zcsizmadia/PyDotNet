"""Load PyDotNet into this Python process.

Importing the package starts the .NET runtime in-process and attaches PyDotNet to this
interpreter (reverse hosting, #105; Phase 1 is #173). Standard library only: the runtime
is reached through ctypes and hostfxr, with no compiler and no dependencies.

C# classes marked [PyExport] are loaded with load(), which returns the Python module the
assembly exports (Phase 2a, #175). The module is also importable by name afterwards.
A value whose .NET type is neither exported nor converted arrives as a Handle, which
Python can hold and pass back but not look inside (Phase 2b, #177).

The managed files (PyDotNet.Embedding.dll and its runtimeconfig.json) are found in the
directory named by the PYDOTNET_EMBEDDING_DIR environment variable, or in the _runtime
folder inside this package, where the wheel puts them. The .NET runtime is found where
the dotnet host itself looks: DOTNET_ROOT, the dotnet command on PATH, the registered
install location, then the default one.
"""

import atexit
import ctypes
import importlib
import os
import platform
import shutil
import sys
import sysconfig
import threading
import typing as _typing

__all__ = [
    "ArrowArrayExportable",
    "ArrowStream",
    "ArrowStreamExportable",
    "DLPackArray",
    "DLPackExportable",
    "Handle",
    "evaluate",
    "load",
    "runtime_directory",
    "stub",
]

_ASSEMBLY = "PyDotNet.Embedding"
_TYPE = f"PyDotNet.Embedding.EntryPoints, {_ASSEMBLY}"

_IS_WINDOWS = sys.platform == "win32"

if _IS_WINDOWS:
    _char_t_p = ctypes.c_wchar_p
    _HOSTFXR = "hostfxr.dll"

    def _to_char_t(text):
        return text

else:
    _char_t_p = ctypes.c_char_p
    _HOSTFXR = "libhostfxr.dylib" if sys.platform == "darwin" else "libhostfxr.so"

    def _to_char_t(text):
        return os.fsencode(text)


# CORECLR_DELEGATE_CALLTYPE is __stdcall on Windows; only 32-bit x86 tells the difference.
_DELEGATE_FUNCTYPE = ctypes.WINFUNCTYPE if _IS_WINDOWS else ctypes.CFUNCTYPE

_HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER = 5
_UNMANAGEDCALLERSONLY_METHOD = ctypes.c_void_p(-1 & (2 ** (8 * ctypes.sizeof(ctypes.c_void_p)) - 1))

# Entry point signatures, matching PyDotNet.Embedding.EntryPoints.
_SIGNATURES = {
    "Attach": (ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int32),
    "Detach": (ctypes.c_char_p, ctypes.c_int32),
    "Evaluate": (ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int32),
    "Retain": (ctypes.c_char_p, ctypes.c_int32, ctypes.c_char_p, ctypes.c_int32),
    "Load": (ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int32),
    "Stub": (ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int32),
}


def runtime_directory():
    """The directory the managed files are loaded from."""
    configured = os.environ.get("PYDOTNET_EMBEDDING_DIR")
    if configured:
        return os.path.abspath(configured)
    return os.path.join(os.path.dirname(os.path.abspath(__file__)), "_runtime")


def _hresult(rc):
    return f"0x{rc & 0xFFFFFFFF:08X}"


def _architecture():
    """The .NET name of this process's architecture: x64, x86, arm64 or arm.

    The process's, not the machine's: x64 Python emulated on ARM64 needs an x64 .NET. On
    Windows, platform.machine() asks WMI from Python 3.12 on and gets the native CPU even in
    an emulated process, so the interpreter's own platform tag decides there. Elsewhere
    uname reports the process's architecture (x86_64 under Rosetta), and the pointer size
    tells a 32-bit process on a 64-bit kernel.
    """
    if _IS_WINDOWS:
        tag = sysconfig.get_platform().lower()
        return {"win-arm64": "arm64", "win32": "x86"}.get(tag, "x64")
    machine = platform.machine().lower()
    if machine in ("arm64", "aarch64", "armv8l"):
        return "arm64" if ctypes.sizeof(ctypes.c_void_p) == 8 else "arm"
    if machine.startswith("arm"):
        return "arm"
    return "x64" if ctypes.sizeof(ctypes.c_void_p) == 8 else "x86"


def _dotnet_roots():
    """Where .NET may be installed, in the order the dotnet host itself looks.

    The environment, then the registered install location, then the default one. `dotnet`
    on PATH, which the host itself never consults, comes before the default only as a last
    resort for installs nothing registered (dotnet-install.sh into ~/.dotnet, say); on a
    machine with both architectures, PATH holds the native one.
    """
    arch = _architecture()
    for name in (f"DOTNET_ROOT_{arch.upper()}", "DOTNET_ROOT"):
        if os.environ.get(name):
            yield os.environ[name]

    if _IS_WINDOWS:
        try:
            import winreg
            key = rf"SOFTWARE\dotnet\Setup\InstalledVersions\{arch}"
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key, 0, winreg.KEY_READ | winreg.KEY_WOW64_32KEY) as handle:
                yield winreg.QueryValueEx(handle, "InstallLocation")[0]
        except OSError:
            pass
    else:
        for name in (f"install_location_{arch}", "install_location"):
            try:
                with open(os.path.join("/etc/dotnet", name), encoding="utf-8") as handle:
                    location = handle.readline().strip()
                if location:
                    yield location
            except OSError:
                pass

    dotnet = shutil.which("dotnet")
    if dotnet:
        yield os.path.dirname(os.path.realpath(dotnet))

    # The default locations. An x64 .NET on an ARM64 machine installs into an x64
    # subfolder of the native one; it exists only there, so it is simply tried first.
    if _IS_WINDOWS:
        program_files = os.environ.get("ProgramFiles(x86)" if arch == "x86" else "ProgramFiles", r"C:\Program Files")
        if arch == "x64":
            yield os.path.join(program_files, "dotnet", "x64")
        yield os.path.join(program_files, "dotnet")
    elif sys.platform == "darwin":
        if arch == "x64":
            yield "/usr/local/share/dotnet/x64"
        yield "/usr/local/share/dotnet"
    else:
        yield "/usr/share/dotnet"
        yield "/usr/lib/dotnet"
        yield "/usr/local/share/dotnet"


def _version_key(name):
    """Orders host/fxr folder names as versions: 11.0.0 above 11.0.0-rc.2 above 10.0.5."""
    release, _, prerelease = name.partition("-")
    numbers = []
    for part in release.split("."):
        if not part.isdigit():
            return None
        numbers.append(int(part))
    return (numbers, not prerelease, prerelease)


def _hostfxr_candidates(searched):
    """Each .NET installation's newest hostfxr, in search order. Appends each root to searched."""
    seen = set()
    for root in _dotnet_roots():
        normalized = os.path.normcase(os.path.abspath(root))
        if normalized in seen:
            continue
        seen.add(normalized)
        searched.append(root)
        fxr = os.path.join(root, "host", "fxr")
        try:
            names = os.listdir(fxr)
        except OSError:
            continue
        versions = sorted(
            (key, name) for name in names if (key := _version_key(name)) is not None)
        for _, name in reversed(versions):
            path = os.path.join(fxr, name, _HOSTFXR)
            if os.path.isfile(path):
                yield path
                break


def _load_hostfxr():
    """Loads the first hostfxr that loads: one built for another architecture doesn't."""
    searched, failures = [], []
    for path in _hostfxr_candidates(searched):
        try:
            return ctypes.CDLL(path)
        except OSError as error:
            failures.append(f"{path}: {error}")
    detail = "; could not load: " + "; ".join(failures) if failures else ""
    raise ImportError(
        f"pydotnet: no .NET runtime for {_architecture()} found. Install .NET 10 or later from "
        "https://dot.net, or set DOTNET_ROOT to where it is installed. Searched: "
        + ", ".join(searched) + detail)


class _Runtime:
    """The loaded runtime and the entry points resolved from it."""

    def __init__(self, directory):
        assembly = os.path.join(directory, _ASSEMBLY + ".dll")
        config = os.path.join(directory, _ASSEMBLY + ".runtimeconfig.json")
        for path in (assembly, config):
            if not os.path.isfile(path):
                raise ImportError(
                    f"pydotnet: {path} not found. Reinstall pydotnet, or build "
                    "src/PyDotNet.Embedding and set PYDOTNET_EMBEDDING_DIR to its output directory.")

        hostfxr = _load_hostfxr()

        initialize = hostfxr.hostfxr_initialize_for_runtime_config
        initialize.restype = ctypes.c_int32
        initialize.argtypes = [_char_t_p, ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)]

        get_delegate = hostfxr.hostfxr_get_runtime_delegate
        get_delegate.restype = ctypes.c_int32
        get_delegate.argtypes = [ctypes.c_void_p, ctypes.c_int32, ctypes.POINTER(ctypes.c_void_p)]

        close = hostfxr.hostfxr_close
        close.restype = ctypes.c_int32
        close.argtypes = [ctypes.c_void_p]

        # 0 starts a runtime; 1 and 2 attach to one another component already started.
        context = ctypes.c_void_p()
        rc = initialize(_to_char_t(config), None, ctypes.byref(context))
        if (rc & 0xFFFFFFFF) not in (0, 1, 2) or not context:
            raise ImportError(f"pydotnet: hostfxr_initialize_for_runtime_config failed ({_hresult(rc)})")

        try:
            pointer = ctypes.c_void_p()
            rc = get_delegate(context, _HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER, ctypes.byref(pointer))
            if rc != 0 or not pointer:
                raise ImportError(f"pydotnet: hostfxr_get_runtime_delegate failed ({_hresult(rc)})")
        finally:
            close(context)

        load = _DELEGATE_FUNCTYPE(
            ctypes.c_int32, _char_t_p, _char_t_p, _char_t_p, ctypes.c_void_p, ctypes.c_void_p,
            ctypes.POINTER(ctypes.c_void_p),
        )(pointer.value)

        self._functions = {}
        for name, argtypes in _SIGNATURES.items():
            address = ctypes.c_void_p()
            rc = load(_to_char_t(assembly), _to_char_t(_TYPE), _to_char_t(name),
                      _UNMANAGEDCALLERSONLY_METHOD, None, ctypes.byref(address))
            if rc != 0 or not address:
                raise ImportError(f"pydotnet: cannot resolve EntryPoints.{name} ({_hresult(rc)})")
            # CFUNCTYPE, not PYFUNCTYPE: ctypes releases the GIL around the call, so the C#
            # side acquires it through PyDotNet like any other .NET thread would.
            self._functions[name] = ctypes.CFUNCTYPE(ctypes.c_int32, *argtypes)(address.value)

    def call(self, name, *args):
        """Calls an entry point that writes a message or result into a trailing buffer.

        Returns (status, text). Grows the buffer when the entry point asks for more.
        """
        capacity = 4096
        while True:
            buffer = ctypes.create_string_buffer(capacity)
            status = self._functions[name](*args, buffer, capacity)
            if status < -1:
                capacity = -status
                continue
            if status == -1:
                return status, buffer.value.decode("utf-8", "replace")
            if status > 0:
                return status, buffer.raw[:status].decode("utf-8")
            return status, ""


_lock = threading.Lock()
_runtime = None


def _start():
    global _runtime
    with _lock:
        if _runtime is not None:
            return _runtime

        runtime = _Runtime(runtime_directory())

        # ctypes.pythonapi wraps the handle this interpreter's own symbols resolve through:
        # sys.dllhandle on Windows, dlopen(NULL) elsewhere. PyDotNet binds every P/Invoke
        # to it, which reaches this interpreter even when python is statically linked.
        status, message = runtime.call("Attach", ctypes.pythonapi._handle)
        if status != 0:
            raise ImportError(f"pydotnet: attach failed: {message}")

        # Registered after a successful attach, so it runs before the interpreter is
        # finalized and while it can still take the references PyDotNet releases.
        atexit.register(_detach, runtime)
        _runtime = runtime
        return runtime


def _detach(runtime):
    status, message = runtime.call("Detach")
    if status != 0:
        print(f"pydotnet: detach failed: {message}", file=sys.stderr)


def evaluate(expression):
    """Evaluates a Python expression from C#, through PyDotNet, and returns str() of it.

    A round trip that exists to demonstrate the path works: Python calls C#, and C# uses
    PyDotNet's bindings against this interpreter.
    """
    status, text = _runtime.call("Evaluate", expression.encode("utf-8"))
    if status < 0:
        raise RuntimeError(text)
    return text


def load(path):
    """Loads a .NET assembly built with [PyExport] classes and returns its Python module.

    The module is named by the assembly's [assembly: PyModule] attribute, or after the
    assembly, and can be imported by that name once loaded. Loading the same assembly
    again returns the same module.
    """
    status, text = _runtime.call("Load", os.fsencode(os.path.abspath(path)))
    if status < 0:
        raise ImportError(f"pydotnet: cannot load {path}: {text}")
    return importlib.import_module(text)


def stub(path):
    """Returns (module_name, stub_text): the .pyi stub generated when the assembly was built."""
    status, text = _runtime.call("Stub", os.fsencode(os.path.abspath(path)))
    if status < 0:
        raise ImportError(f"pydotnet: cannot read the stub of {path}: {text}")
    module, _, body = text.partition("\n")
    return module, body


def _retain(expression, abandoned=0):
    """Keeps a .NET reference to the result alive, and abandons more to the finalizer.

    For tests only: lets one exit the interpreter while .NET holds Python references.
    """
    status, text = _runtime.call("Retain", expression.encode("utf-8"), abandoned)
    if status < 0:
        raise RuntimeError(text)


_start()

# Defined by PyDotNet in the interpreter when it attaches.
from _pydotnet_exports import ArrowStream, DLPackArray, Handle  # noqa: E402


@_typing.runtime_checkable
class ArrowArrayExportable(_typing.Protocol):
    """Anything that exports one Arrow record batch, such as a pyarrow.RecordBatch."""

    def __arrow_c_array__(self, requested_schema: object | None = None) -> tuple[object, object]: ...


@_typing.runtime_checkable
class ArrowStreamExportable(_typing.Protocol):
    """Anything that exports an Arrow stream: a pyarrow Table or RecordBatchReader, a
    Polars DataFrame, a pandas DataFrame (2.2 and later), or a pydotnet.ArrowStream."""

    def __arrow_c_stream__(self, requested_schema: object | None = None) -> object: ...


@_typing.runtime_checkable
class DLPackExportable(_typing.Protocol):
    """Anything a DLPack consumer can read: a NumPy array, a PyTorch tensor, a JAX array,
    or a pydotnet.DLPackArray."""

    def __dlpack__(self, *, stream: object | None = None) -> object: ...

    def __dlpack_device__(self) -> tuple[int, int]: ...
