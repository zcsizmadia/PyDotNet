"""Phase 0 of #105 (tracked in #169): start the CLR from Python and call C#.

Standard library only (ctypes); no clr_loader, no cffi, no compiler:

    Python -> ctypes -> nethost -> hostfxr -> load_assembly_and_get_function_pointer
           -> [UnmanagedCallersOnly] C#

Usage:
    python spike.py <build output directory of PyDotNet.Spikes.ReverseHosting>

Exits non-zero, naming the step, on the first failure.
"""

import ctypes
import os
import sys
import sysconfig

ASSEMBLY_NAME = "PyDotNet.Spikes.ReverseHosting"
TYPE_NAME = f"PyDotNet.Spikes.ReverseHosting.Exports, {ASSEMBLY_NAME}"

IS_WINDOWS = sys.platform == "win32"

# hostfxr strings are char_t: UTF-16 wchar_t on Windows, UTF-8 char elsewhere.
if IS_WINDOWS:
    char_t_p = ctypes.c_wchar_p

    def to_char_t(text):
        return text

    def char_t_buffer(size):
        return ctypes.create_unicode_buffer(size)

    NETHOST = "nethost.dll"
else:
    char_t_p = ctypes.c_char_p

    def to_char_t(text):
        return os.fsencode(text)

    def char_t_buffer(size):
        return ctypes.create_string_buffer(size)

    NETHOST = "libnethost.dylib" if sys.platform == "darwin" else "libnethost.so"

# The runtime delegate uses CORECLR_DELEGATE_CALLTYPE, which is __stdcall on Windows. That
# only matters on 32-bit x86, but stating it costs nothing.
DELEGATE_FUNCTYPE = ctypes.WINFUNCTYPE if IS_WINDOWS else ctypes.CFUNCTYPE

# hostfxr_delegate_type.hdt_load_assembly_and_get_function_pointer
HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER = 5

# Passed as delegate_type_name to say the target is [UnmanagedCallersOnly].
UNMANAGEDCALLERSONLY_METHOD = ctypes.c_void_p(-1 & (2 ** (8 * ctypes.sizeof(ctypes.c_void_p)) - 1))

STATUS_NAMES = {
    0: "Success",
    1: "Success_HostAlreadyInitialized",
    2: "Success_DifferentRuntimeProperties",
}

step_number = 0


def step(title):
    global step_number
    step_number += 1
    print(f"[{step_number}] {title}", flush=True)


def fail(message):
    print(f"FAIL: {message}", flush=True)
    raise SystemExit(1)


def status(rc):
    rc &= 0xFFFFFFFF
    return STATUS_NAMES.get(rc, f"0x{rc:08X}")


class GetHostfxrParameters(ctypes.Structure):
    _fields_ = [
        ("size", ctypes.c_size_t),
        ("assembly_path", char_t_p),
        ("dotnet_root", char_t_p),
    ]


def describe_interpreter():
    free_threaded = bool(sysconfig.get_config_var("Py_GIL_DISABLED"))
    gil = "free-threaded" if free_threaded else "GIL"
    return f"Python {sys.version.split()[0]} ({gil}) on {sys.platform}"


def main():
    if len(sys.argv) != 2:
        fail("usage: python spike.py <build output directory>")

    out_dir = os.path.abspath(sys.argv[1])
    assembly_path = os.path.join(out_dir, ASSEMBLY_NAME + ".dll")
    runtime_config = os.path.join(out_dir, ASSEMBLY_NAME + ".runtimeconfig.json")
    nethost_path = os.path.join(out_dir, NETHOST)

    print(describe_interpreter(), flush=True)

    for path in (assembly_path, runtime_config, nethost_path):
        if not os.path.isfile(path):
            fail(f"missing {path}; build the spike project first")

    # nethost -> hostfxr path
    step("Locate hostfxr through nethost")
    nethost = ctypes.CDLL(nethost_path)
    get_hostfxr_path = nethost.get_hostfxr_path
    get_hostfxr_path.restype = ctypes.c_int32
    get_hostfxr_path.argtypes = [
        ctypes.c_void_p,
        ctypes.POINTER(ctypes.c_size_t),
        ctypes.POINTER(GetHostfxrParameters),
    ]

    params = GetHostfxrParameters(
        ctypes.sizeof(GetHostfxrParameters), to_char_t(assembly_path), None)
    size = ctypes.c_size_t(1024)
    buffer = char_t_buffer(size.value)
    rc = get_hostfxr_path(buffer, ctypes.byref(size), ctypes.byref(params))
    if rc != 0:
        fail(f"get_hostfxr_path returned {status(rc)}")

    hostfxr_path = buffer.value if IS_WINDOWS else os.fsdecode(buffer.value)
    print(f"    hostfxr: {hostfxr_path}", flush=True)

    # hostfxr -> runtime
    step("Initialize the runtime from the runtimeconfig.json")
    hostfxr = ctypes.CDLL(hostfxr_path)

    initialize = hostfxr.hostfxr_initialize_for_runtime_config
    initialize.restype = ctypes.c_int32
    initialize.argtypes = [char_t_p, ctypes.c_void_p, ctypes.POINTER(ctypes.c_void_p)]

    get_delegate = hostfxr.hostfxr_get_runtime_delegate
    get_delegate.restype = ctypes.c_int32
    get_delegate.argtypes = [ctypes.c_void_p, ctypes.c_int32, ctypes.POINTER(ctypes.c_void_p)]

    close = hostfxr.hostfxr_close
    close.restype = ctypes.c_int32
    close.argtypes = [ctypes.c_void_p]

    context = ctypes.c_void_p()
    rc = initialize(to_char_t(runtime_config), None, ctypes.byref(context))
    if (rc & 0xFFFFFFFF) not in (0, 1, 2) or not context:
        fail(f"hostfxr_initialize_for_runtime_config returned {status(rc)}")
    print(f"    {status(rc)}", flush=True)

    # runtime -> load_assembly_and_get_function_pointer
    step("Get load_assembly_and_get_function_pointer")
    load_pointer = ctypes.c_void_p()
    rc = get_delegate(context, HDT_LOAD_ASSEMBLY_AND_GET_FUNCTION_POINTER, ctypes.byref(load_pointer))
    close(context)
    if rc != 0 or not load_pointer:
        fail(f"hostfxr_get_runtime_delegate returned {status(rc)}")

    load_assembly_and_get_function_pointer = DELEGATE_FUNCTYPE(
        ctypes.c_int32,
        char_t_p, char_t_p, char_t_p, ctypes.c_void_p, ctypes.c_void_p,
        ctypes.POINTER(ctypes.c_void_p),
    )(load_pointer.value)

    def export(method, functype):
        pointer = ctypes.c_void_p()
        rc = load_assembly_and_get_function_pointer(
            to_char_t(assembly_path), to_char_t(TYPE_NAME), to_char_t(method),
            UNMANAGEDCALLERSONLY_METHOD, None, ctypes.byref(pointer))
        if rc != 0 or not pointer:
            fail(f"load_assembly_and_get_function_pointer({method}) returned {status(rc)}")
        return functype(pointer.value)

    # The trivial call.
    step("Call C#: Exports.Add(2, 40)")
    add = export("Add", ctypes.CFUNCTYPE(ctypes.c_int32, ctypes.c_int32, ctypes.c_int32))
    result = add(2, 40)
    if result != 42:
        fail(f"Add returned {result}, expected 42")
    print(f"    {result}", flush=True)

    step("Call C#: Exports.Describe")
    describe = export(
        "Describe", ctypes.CFUNCTYPE(ctypes.c_int32, ctypes.c_char_p, ctypes.c_int32))
    text = ctypes.create_string_buffer(256)
    length = describe(text, len(text))
    if length < 0:
        fail(f"Describe returned {length}")
    print(f"    {text.raw[:length].decode('utf-8')}", flush=True)

    # C# reaching the interpreter that hosts it. ctypes.pythonapi wraps the handle of
    # the running interpreter's symbols: sys.dllhandle on Windows, dlopen(NULL) elsewhere,
    # which works whether libpython is shared or linked into the executable.
    step("Call C#: Exports.HostIsInitialized(<host interpreter handle>)")
    host_is_initialized = export(
        "HostIsInitialized", ctypes.CFUNCTYPE(ctypes.c_int32, ctypes.c_void_p))
    result = host_is_initialized(ctypes.pythonapi._handle)
    if result != 1:
        fail(f"HostIsInitialized returned {result}, expected 1 "
             "(-1: Py_IsInitialized not exported through the host handle)")
    print(f"    Py_IsInitialized() = {result}, resolved through the host's own handle", flush=True)

    # A second initialization, as a second extension loading the CLR would do. It must
    # attach to the running runtime rather than fail or start another.
    step("Initialize again: a second loader in the same process")
    second = ctypes.c_void_p()
    rc = initialize(to_char_t(runtime_config), None, ctypes.byref(second))
    if (rc & 0xFFFFFFFF) not in (1, 2) or not second:
        fail(f"second hostfxr_initialize_for_runtime_config returned {status(rc)}, "
             "expected Success_HostAlreadyInitialized")
    close(second)
    print(f"    {status(rc)}", flush=True)

    print("PASS", flush=True)


if __name__ == "__main__":
    main()
