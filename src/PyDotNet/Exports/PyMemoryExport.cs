using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using PyDotNet.Exceptions;
using PyDotNet.Native;

namespace PyDotNet.Exports;

/// <summary>
/// Lends .NET memory to Python as a <c>memoryview</c> without copying, pinned for as long
/// as Python holds a view of it.
/// </summary>
/// <remarks>
/// <para>
/// A <c>memoryview</c> needs an object that exports a buffer and owns the memory. That
/// object is an instance of <c>_pydotnet_exports._Memory</c>, a Python subclass of a
/// native type defined here whose only slot is <c>bf_getbuffer</c>. The instance holds a
/// capsule over the pin; when Python frees the last view, the instance goes, the capsule's
/// destructor runs, and the memory is unpinned.
/// </para>
/// <para>
/// The native type adds no fields, so nothing here depends on the size of a Python object
/// header, which differs between builds. Python's own <c>__buffer__</c> would make the
/// native type unnecessary, but it needs Python 3.12.
/// </para>
/// </remarks>
internal static unsafe class PyMemoryExport
{
    /// <summary>The native base's name in the helper module.</summary>
    internal const string BaseName = "_MemoryBase";

    /// <summary>The attribute of a <c>_Memory</c> instance that holds its pin capsule.</summary>
    private const string CapsuleAttribute = "_pydotnet_memory";

    // Pinned for the process: CPython keeps both pointers.
    private static readonly byte[] _typeName = "_pydotnet_exports._MemoryBase\0"u8.ToArray();
    private static readonly GCHandle _typeNamePin = GCHandle.Alloc(_typeName, GCHandleType.Pinned);
    private static readonly byte[] _capsuleName = "pydotnet_memory\0"u8.ToArray();
    private static readonly GCHandle _capsuleNamePin = GCHandle.Alloc(_capsuleName, GCHandleType.Pinned);

    // An empty memory pins to a null pointer, which NumPy refuses; lend this instead.
    private static readonly byte[] _empty = new byte[1];
    private static readonly GCHandle _emptyPin = GCHandle.Alloc(_empty, GCHandleType.Pinned);

    /// <summary>
    /// Creates the native base type. Returns a new reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr CreateBaseType()
    {
        var slots = stackalloc PyTypeSlot[2];
        slots[0] = new PyTypeSlot
        {
            Slot = PyTypeSpec.GetBufferSlot,
            Function = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, PyBufferStruct*, int, int>)&GetBuffer,
        };
        slots[1] = default;

        var spec = new PyTypeSpec
        {
            Name = _typeNamePin.AddrOfPinnedObject(),
            Flags = PyTypeSpec.DefaultFlags | PyTypeSpec.BaseTypeFlag,
            Slots = slots,
        };

        var type = NativeMethods.PyType_FromSpec(&spec);
        if (type == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Could not create the type that lends .NET memory to Python.");
        }

        return type;
    }

    /// <summary>
    /// Pins <paramref name="memory"/> and returns a <c>memoryview</c> over it, through the
    /// helper's <c>_memoryview(capsule, format)</c>. Returns a new reference. The caller
    /// holds the GIL.
    /// </summary>
    internal static IntPtr ToMemoryView(PyMemoryResult memory, IntPtr factory)
    {
        if (factory == IntPtr.Zero)
        {
            throw new PyInteropException(
                "Memory cannot cross to Python in this interpreter: no exported module has been loaded.");
        }

        var capsule = NewCapsule(memory);

        // From here the capsule owns the pin: releasing it unpins.
        try
        {
            var args = NativeMethods.PyTuple_New(2);
            if (args == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            try
            {
                NativeMethods.Py_IncRef(capsule);
                _ = NativeMethods.PyTuple_SetItem(args, 0, capsule); // steals

                var format = NativeMethods.PyUnicode_FromString(memory.Format.ToString());
                if (format == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                }

                _ = NativeMethods.PyTuple_SetItem(args, 1, format); // steals

                var view = NativeMethods.PyObject_CallObject(factory, args);
                if (view == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                    throw new PyInteropException("Could not lend memory to Python.");
                }

                return view;
            }
            finally
            {
                NativeMethods.Py_DecRef(args);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(capsule);
        }
    }

    /// <summary>
    /// Pins <paramref name="memory"/> and returns a capsule that owns the pin: its
    /// destructor unpins. Returns a new reference.
    /// </summary>
    private static IntPtr NewCapsule(PyMemoryResult memory)
    {
        var pinned = new Pinned(memory);
        var handle = default(GCHandle);
        try
        {
            handle = GCHandle.Alloc(pinned);
            var capsule = NativeMethods.PyCapsule_NewRaw(
                GCHandle.ToIntPtr(handle),
                _capsuleNamePin.AddrOfPinnedObject(),
                (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&CapsuleDestructor);

            if (capsule == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
                throw new PyInteropException("PyCapsule_New returned null while lending memory to Python.");
            }

            return capsule;
        }
        catch
        {
            // Unpin first, so nothing after it can leave the memory pinned.
            pinned.Dispose();
            if (handle.IsAllocated)
            {
                handle.Free();
            }

            throw;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int GetBuffer(IntPtr self, PyBufferStruct* view, int flags)
    {
        // Python holds the GIL, and an exception must not cross into it.
        try
        {
            var capsule = NativeMethods.PyObject_GetAttrString(self, CapsuleAttribute);
            if (capsule == IntPtr.Zero)
            {
                return -1;
            }

            var pointer = NativeMethods.PyCapsule_GetPointerRaw(capsule, _capsuleNamePin.AddrOfPinnedObject());

            // The instance holds the capsule, so the pin outlives this reference.
            NativeMethods.Py_DecRef(capsule);
            if (pointer == IntPtr.Zero)
            {
                return -1;
            }

            var pinned = (Pinned)GCHandle.FromIntPtr(pointer).Target!;
            return NativeMethods.PyBuffer_FillInfo(view, self, pinned.Pointer, pinned.ByteLength, pinned.ReadOnly ? 1 : 0, flags);
        }
        catch (Exception ex)
        {
            Marshaling.DelegateBridge.SetError("BufferError", ex.Message);
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CapsuleDestructor(IntPtr capsule)
    {
        var pointer = NativeMethods.PyCapsule_GetPointerRaw(capsule, _capsuleNamePin.AddrOfPinnedObject());
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return;
        }

        var handle = GCHandle.FromIntPtr(pointer);
        if (handle.IsAllocated)
        {
            (handle.Target as Pinned)?.Dispose();
            handle.Free();
        }
    }

    /// <summary>Pinned memory and what a buffer over it needs.</summary>
    private sealed class Pinned : IDisposable
    {
        private MemoryHandle _handle;

        internal Pinned(PyMemoryResult memory)
        {
            ByteLength = (nint)memory.Length * memory.ItemSize;
            ReadOnly = memory.ReadOnly;
            _handle = memory.Pin();
            Pointer = ByteLength == 0 || _handle.Pointer is null
                ? (void*)_emptyPin.AddrOfPinnedObject()
                : _handle.Pointer;
        }

        internal void* Pointer { get; }

        internal nint ByteLength { get; }

        internal bool ReadOnly { get; }

        public void Dispose() => _handle.Dispose();
    }
}
