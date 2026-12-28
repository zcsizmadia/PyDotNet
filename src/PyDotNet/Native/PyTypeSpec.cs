using System.Runtime.InteropServices;

namespace PyDotNet.Native;

/// <summary>Mirrors the C-level <c>PyType_Spec</c> struct, for <c>PyType_FromSpec</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct PyTypeSpec
{
    /// <summary>The type's dotted name, NUL-terminated UTF-8. Must outlive the type.</summary>
    public IntPtr Name;

    /// <summary>Instance size in bytes; zero inherits the base's.</summary>
    public int BasicSize;

    /// <summary>Item size of variable-size objects; zero for fixed-size ones.</summary>
    public int ItemSize;

    /// <summary>The <c>Py_TPFLAGS_*</c> flags.</summary>
    public uint Flags;

    /// <summary>The slots, ended by one whose <see cref="PyTypeSlot.Slot"/> is zero.</summary>
    public PyTypeSlot* Slots;

    /// <summary><c>Py_TPFLAGS_BASETYPE</c>: the type can be subclassed.</summary>
    internal const uint BaseTypeFlag = 1u << 10;

    /// <summary><c>Py_TPFLAGS_DEFAULT</c>.</summary>
    internal const uint DefaultFlags = 1u << 18;

    /// <summary>The <c>Py_bf_getbuffer</c> slot.</summary>
    internal const int GetBufferSlot = 1;
}

/// <summary>Mirrors the C-level <c>PyType_Slot</c> struct.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct PyTypeSlot
{
    /// <summary>The slot's id, such as <see cref="PyTypeSpec.GetBufferSlot"/>.</summary>
    public int Slot;

    /// <summary>The function or value for the slot.</summary>
    public IntPtr Function;
}
