"""Load PyDotNet into this Python process.

Importing the package starts the .NET runtime in-process and attaches PyDotNet to this
interpreter (reverse hosting, #105; Phase 1 is #173). Standard library only: the runtime
is reached through ctypes, nethost and hostfxr, with no compiler and no dependencies.

C# classes marked [PyExport] are loaded with load(), which returns the Python module the
assembly exports (Phase 2a, #175). The module is also importable by name afterwards.
A value whose .NET type is neither exported nor converted arrives as a Handle, which
Python can hold and pass back but not look inside (Phase 2b, #177).

The managed files (PyDotNet.Embedding.dll, its runtimeconfig.json, nethost) are found in
the directory named by the PYDOTNET_EMBEDDING_DIR environment variable, or in a _runtime
folder inside this package, which is where a wheel will put them.
"""

import atexit
import ctypes
import importlib
import os
import sys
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
    _NETHOST = "nethost.dll"

    def _to_char_t(text):
        return text

    def _char_t_buffer(size):
        return ctypes.create_unicode_buffer(size)

    def _from_char_t(value):
        return value
else:
    _char_t_p = ctypes.c_char_p
    _NETHOST = "libnethost.dylib" if sys.platform == "darwin" else "libnethost.so"

    def _to_char_t(text):
        return os.fsencode(text)

    def _char_t_buffer(size):
        return ctypes.create_string_buffer(size)

    def _from_char_t(value):
        return os.fsdecode(value)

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


class _GetHostfxrParameters(ctypes.Structure):
    _fields_ = [
        ("size", ctypes.c_size_t),
        ("assembly_path", _char_t_p),
        ("dotnet_root", _char_t_p),
    ]


def runtime_directory():
    """The directory the managed files are loaded from."""
    configured = os.environ.get("PYDOTNET_EMBEDDING_DIR")
    if configured:
        return os.path.abspath(configured)
    return os.path.join(os.path.dirname(os.path.abspath(__file__)), "_runtime")


def _hresult(rc):
    return f"0x{rc & 0xFFFFFFFF:08X}"


class _Runtime:
    """The loaded runtime and the entry points resolved from it."""

    def __init__(self, directory):
        assembly = os.path.join(directory, _ASSEMBLY + ".dll")
        config = os.path.join(directory, _ASSEMBLY + ".runtimeconfig.json")
        nethost_path = os.path.join(directory, _NETHOST)

        for path in (assembly, config, nethost_path):
            if not os.path.isfile(path):
                raise ImportError(
                    f"pydotnet: {path} not found. Build src/PyDotNet.Embedding and set "
                    "PYDOTNET_EMBEDDING_DIR to its output directory.")

        hostfxr = ctypes.CDLL(self._locate_hostfxr(nethost_path, assembly))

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

    @staticmethod
    def _locate_hostfxr(nethost_path, assembly):
        nethost = ctypes.CDLL(nethost_path)
        get_hostfxr_path = nethost.get_hostfxr_path
        get_hostfxr_path.restype = ctypes.c_int32
        get_hostfxr_path.argtypes = [
            ctypes.c_void_p, ctypes.POINTER(ctypes.c_size_t), ctypes.POINTER(_GetHostfxrParameters),
        ]

        params = _GetHostfxrParameters(
            ctypes.sizeof(_GetHostfxrParameters), _to_char_t(assembly), None)
        size = ctypes.c_size_t(1024)
        buffer = _char_t_buffer(size.value)
        rc = get_hostfxr_path(buffer, ctypes.byref(size), ctypes.byref(params))
        if rc != 0:
            raise ImportError(
                f"pydotnet: no .NET runtime found ({_hresult(rc)}). Install .NET, or set DOTNET_ROOT.")
        return _from_char_t(buffer.value)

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
