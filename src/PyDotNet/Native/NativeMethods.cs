using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

// CA2101 fires when string P/Invoke parameters don't use LPWStr/LPTStr.
// We intentionally use LPUTF8Str which is the correct marshaling for the Python C API
// (all CPython string arguments expect UTF-8). LPUTF8Str is not recognized by the rule.
#pragma warning disable CA2101

namespace PyDotNet.Native;

/// <summary>
/// Low-level P/Invoke declarations for the CPython C API.
/// The DLL import resolver is registered by <see cref="PyDotNet.Runtime.PyRuntime"/>
/// during initialization and redirects the logical name "python" to the discovered
/// platform-specific shared library.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class NativeMethods
{
    internal const string PythonDll = "python";

    // ── Lifecycle ──────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void Py_Initialize();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int Py_IsInitialized();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void Py_Finalize();

    // ── Thread state / GIL ────────────────────────────────────────────────

    /// <summary>Saves thread state and releases the GIL. Returns the saved state pointer.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyEval_SaveThread();

    /// <summary>Restores a previously saved thread state and re-acquires the GIL.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyEval_RestoreThread(IntPtr threadState);

    /// <summary>Ensures the current thread holds the GIL. Returns opaque state for <see cref="PyGILState_Release"/>.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyGILState_Ensure();

    /// <summary>Releases the GIL acquired via <see cref="PyGILState_Ensure"/>.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyGILState_Release(int state);

    // ── Reference counting ────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void Py_IncRef(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void Py_DecRef(IntPtr obj);

    // ── Import ─────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyImport_ImportModule(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyImport_AddModule(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);


    // ── Module helpers ─────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyModule_GetDict(IntPtr module);

    // ── Object protocol ────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_GetAttrString(
        IntPtr obj,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string attrName);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_SetAttrString(
        IntPtr obj,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string attrName,
        IntPtr value);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_HasAttrString(
        IntPtr obj,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string attrName);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_CallObject(IntPtr callable, IntPtr args);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_Call(IntPtr callable, IntPtr args, IntPtr kwargs);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe IntPtr PyObject_Vectorcall(
        IntPtr callable,
        IntPtr* args,
        nuint nargsf,
        IntPtr kwnames);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_Str(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_Repr(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_IsTrue(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_Type(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyCallable_Check(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe int PyObject_GetBuffer(IntPtr obj, PyBufferStruct* view, int flags);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe void PyBuffer_Release(PyBufferStruct* view);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe int PyBuffer_IsContiguous(PyBufferStruct* view, byte order);

    /// <summary>
    /// Creates a Python <c>memoryview</c> from a caller-filled <see cref="PyBufferStruct"/>.
    /// Python makes a shallow copy of the struct; the caller must keep the raw data and any
    /// format/shape/strides pointers alive for as long as the returned memoryview is in use.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe IntPtr PyMemoryView_FromBuffer(PyBufferStruct* view);

    /// <summary>
    /// Fills <paramref name="view"/> as a one-dimensional buffer of unsigned bytes over
    /// <paramref name="buf"/>, owned by <paramref name="obj"/>, which it increments. Fails
    /// with <c>BufferError</c> if <paramref name="flags"/> asks to write a read-only buffer.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe int PyBuffer_FillInfo(PyBufferStruct* view, IntPtr obj, void* buf, nint len, int readOnly, int flags);

    // ── Types ──────────────────────────────────────────────────────────────

    /// <summary>Creates a heap type from <paramref name="spec"/>. Returns a new reference.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern unsafe IntPtr PyType_FromSpec(PyTypeSpec* spec);

    // ── Unicode ────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyUnicode_FromString(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string s);

    /// <summary>
    /// Returns a pointer into the string's internal UTF-8 buffer, or
    /// <see cref="IntPtr.Zero"/> on error.
    /// </summary>
    /// <remarks>
    /// Forwards to <see cref="PyUnicode_AsUTF8AndSize"/> rather than importing
    /// CPython's <c>PyUnicode_AsUTF8</c>, which is outside the Limited API while its
    /// sized counterpart has been in the Stable ABI since 3.10. Both return the same
    /// pointer; only the length is dropped, which no caller here reads.
    /// </remarks>
    internal static IntPtr PyUnicode_AsUTF8(IntPtr obj) =>
        PyUnicode_AsUTF8AndSize(obj, out _);

    /// <summary>
    /// Returns a pointer directly into the Python string's internal UTF-8 buffer and
    /// stores the byte length (not character count) in <paramref name="size"/>.
    /// The pointer is valid while the GIL is held and the string object is alive.
    /// Returns <see cref="IntPtr.Zero"/> and sets an exception on error.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyUnicode_AsUTF8AndSize(IntPtr obj, out nint size);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyUnicode_GetLength(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyUnicode_FromOrdinal(int ordinal);

    // ── Long (integer) ─────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyLong_FromLong(long v);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern long PyLong_AsLong(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyLong_FromLongLong(long v);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern long PyLong_AsLongLong(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyLong_FromUnsignedLongLong(ulong v);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern ulong PyLong_AsUnsignedLongLong(IntPtr obj);

    // ── Float ──────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyFloat_FromDouble(double v);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double PyFloat_AsDouble(IntPtr obj);

    // ── Bool ───────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyBool_FromLong(long v);

    // ── Numeric operators ─────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_Add(IntPtr o1, IntPtr o2);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_Subtract(IntPtr o1, IntPtr o2);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_Multiply(IntPtr o1, IntPtr o2);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_TrueDivide(IntPtr o1, IntPtr o2);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_MatrixMultiply(IntPtr o1, IntPtr o2);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyNumber_Negative(IntPtr o1);

    // ── Bytes ──────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyBytes_FromStringAndSize(IntPtr v, nint len);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyBytes_AsStringAndSize(IntPtr obj, out IntPtr buffer, out nint length);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyBytes_Size(IntPtr obj);

    // ── Tuple ──────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyTuple_New(nint len);

    /// <remarks>Steals a reference to <paramref name="item"/>.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyTuple_SetItem(IntPtr tuple, nint pos, IntPtr item);

    /// <remarks>Returns a borrowed reference.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyTuple_GetItem(IntPtr tuple, nint pos);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyTuple_Size(IntPtr tuple);

    // ── List ───────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyList_New(nint len);

    /// <remarks>Steals a reference to <paramref name="item"/>.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyList_SetItem(IntPtr list, nint index, IntPtr item);

    /// <remarks>Returns a borrowed reference.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyList_GetItem(IntPtr list, nint index);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyList_Size(IntPtr list);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyList_Append(IntPtr list, IntPtr item);

    /// <summary>Inserts an item at <paramref name="index"/>, shifting later items right.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyList_Insert(IntPtr list, nint index, IntPtr item);

    /// <summary>Removes the item at <paramref name="index"/>, shifting later items left.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PySequence_DelItem(IntPtr sequence, nint index);

    // ── Dict ───────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_New();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyDict_SetItem(IntPtr dict, IntPtr key, IntPtr val);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyDict_SetItemString(
        IntPtr dict,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key,
        IntPtr val);

    /// <remarks>Returns a borrowed reference, or null if key not found (no exception set).</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_GetItem(IntPtr dict, IntPtr key);

    /// <remarks>Returns a borrowed reference.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_GetItemString(
        IntPtr dict,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyDict_Size(IntPtr dict);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_Keys(IntPtr dict);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_Values(IntPtr dict);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyDict_Items(IntPtr dict);

    // ── Sequence protocol ──────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PySequence_Check(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PySequence_Length(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PySequence_GetItem(IntPtr obj, nint i);

    // ── Mapping protocol ───────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyMapping_Check(IntPtr obj);

    // ── Error handling ─────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyErr_Occurred();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyErr_Fetch(out IntPtr ptype, out IntPtr pvalue, out IntPtr ptraceback);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyErr_NormalizeException(ref IntPtr exc, ref IntPtr val, ref IntPtr tb);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyErr_Clear();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyErr_Print();

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void PyErr_SetString(
        IntPtr exceptionType,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string message);

    // ── Code execution ─────────────────────────────────────────────────────

    // PyRun_SimpleString is deliberately not bound: it prints the traceback to stderr and
    // clears the error, and treats SystemExit as a request to end the host process. Run
    // statements through PythonCode.TryRunInMainModule instead.

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyRun_String(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string str,
        int start,
        IntPtr globals,
        IntPtr locals);

    /// <summary>
    /// Compiles a Python source string into a code object.
    /// <paramref name="start"/> must be one of <see cref="PyConstants.FileInput"/>,
    /// <see cref="PyConstants.EvalInput"/>, or <see cref="PyConstants.SingleInput"/>.
    /// Returns a new reference to the code object, or <see cref="IntPtr.Zero"/> on error.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr Py_CompileString(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string str,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string filename,
        int start);

    /// <summary>
    /// Evaluates a pre-compiled code object in the given <paramref name="globals"/> and
    /// <paramref name="locals"/> dictionaries. Returns a new reference, or
    /// <see cref="IntPtr.Zero"/> on error.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyEval_EvalCode(IntPtr co, IntPtr globals, IntPtr locals);

    // ── Mapping protocol – string key helpers ─────────────────────────────

    /// <remarks>Returns a new reference, or null on error.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_GetItem(IntPtr obj, IntPtr key);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_SetItem(IntPtr obj, IntPtr key, IntPtr value);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_DelItem(IntPtr obj, IntPtr key);

    /// <summary>Returns the number of items (len(obj)), or -1 on error.</summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern nint PyObject_Size(IntPtr obj);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyObject_IsInstance(IntPtr inst, IntPtr cls);

    // ── Iterator protocol ──────────────────────────────────────────────────

    /// <remarks>Returns a new iterator reference, or null if obj is not iterable.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyObject_GetIter(IntPtr obj);

    /// <remarks>Returns next item (new ref). Returns null when exhausted; check PyErr_Occurred() for errors.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyIter_Next(IntPtr iter);

    // ── Complex numbers ────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyComplex_FromDoubles(double real, double imag);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double PyComplex_RealAsDouble(IntPtr op);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern double PyComplex_ImagAsDouble(IntPtr op);

    // ── Slice ──────────────────────────────────────────────────────────────

    /// <remarks>Any of start, stop, step may be <see cref="IntPtr.Zero"/> to use Python None.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PySlice_New(IntPtr start, IntPtr stop, IntPtr step);

    // ── C functions (used to expose .NET delegates as Python callables) ────

    /// <summary>
    /// Wraps a <c>PyMethodDef</c> as a callable Python object. <paramref name="self"/> is
    /// passed back as the first argument on every call, which is how the trampoline finds
    /// the delegate it belongs to.
    /// </summary>
    /// <remarks>
    /// CPython stores the <c>PyMethodDef</c> pointer rather than copying it, so the block
    /// must outlive the returned callable.
    /// </remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyCFunction_NewEx(IntPtr methodDef, IntPtr self, IntPtr module);

    // ── Capsule (used by DLPack) ───────────────────────────────────────────

    /// <remarks>Returns the pointer inside the capsule, or null if the name does not match.</remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyCapsule_GetPointer(
        IntPtr capsule,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    /// <summary>Overload accepting a pre-pinned UTF-8 name pointer.</summary>
    [DllImport(PythonDll, EntryPoint = "PyCapsule_GetPointer", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyCapsule_GetPointerRaw(IntPtr capsule, IntPtr namePtr);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyCapsule_IsValid(
        IntPtr capsule,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    /// <summary>Overload accepting a pre-pinned UTF-8 name pointer.</summary>
    [DllImport(PythonDll, EntryPoint = "PyCapsule_IsValid", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyCapsule_IsValidRaw(IntPtr capsule, IntPtr namePtr);

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyCapsule_CheckExact(IntPtr obj);

    /// <summary>
    /// Creates a PyCapsule wrapping <paramref name="pointer"/> under the given <paramref name="name"/>.
    /// <paramref name="destructor"/> is called when the capsule is GC-ed by Python; pass
    /// <see cref="IntPtr.Zero"/> if no destructor is needed.
    /// Returns a new reference.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyCapsule_New(
        IntPtr pointer,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? name,
        IntPtr destructor);

    /// <summary>Overload accepting a pre-pinned UTF-8 name pointer (avoids marshal lifetime issues).</summary>
    [DllImport(PythonDll, EntryPoint = "PyCapsule_New", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyCapsule_NewRaw(
        IntPtr pointer,
        IntPtr namePtr,
        IntPtr destructor);

    /// <summary>
    /// Renames a capsule. CPython keeps <paramref name="namePtr"/>, so it must stay valid for
    /// the capsule's lifetime. Returns 0 on success.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyCapsule_SetName(IntPtr capsule, IntPtr namePtr);

    // ── sys module ─────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PySys_GetObject(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    // ── Weak references ────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new weak reference to <paramref name="ob"/>.
    /// <paramref name="callback"/> may be <see cref="IntPtr.Zero"/> for no callback.
    /// Returns a new reference, or null if <paramref name="ob"/> does not support
    /// weak references (e.g. integers).
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyWeakref_NewRef(IntPtr ob, IntPtr callback);

    /// <summary>
    /// Returns the referent of the weak reference as a <em>borrowed</em> reference.
    /// Returns <c>Py_None</c> if the referent has been garbage-collected.
    /// </summary>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr PyWeakref_GetObject(IntPtr weakRef);

    /// <summary>
    /// Stores a <em>strong</em> reference to the referent in <paramref name="obj"/>.
    /// Returns 1 when the referent is alive, 0 when it has been collected, and -1 on
    /// error with a Python exception set.
    /// </summary>
    /// <remarks>
    /// Added in CPython 3.13, and the replacement for
    /// <see cref="PyWeakref_GetObject"/>, which 3.15 removes. Call only when
    /// <see cref="PyDotNet.Runtime.PyRuntime.SupportsWeakrefGetRef"/> is set: below
    /// 3.13 the symbol does not exist and binding it throws at the first call.
    /// </remarks>
    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int PyWeakref_GetRef(IntPtr weakRef, out IntPtr obj);

    // ── Version ────────────────────────────────────────────────────────────

    [DllImport(PythonDll, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr Py_GetVersion();

}
