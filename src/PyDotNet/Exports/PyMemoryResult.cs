using System.Buffers;
using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// A <see cref="Memory{T}"/> or <see cref="ReadOnlyMemory{T}"/> crossing to Python as a
/// <c>memoryview</c> over the same memory, without copying. Used by generated code for an
/// exported method's result.
/// </summary>
/// <remarks>
/// The memory is pinned when the result is converted, and stays pinned until Python
/// releases the last view of it: the <c>memoryview</c>, slices and casts of it, or an
/// array such as NumPy's laid over it.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class PyMemoryResult
{
    private protected PyMemoryResult(char format, int itemSize, bool readOnly)
    {
        Format = format;
        ItemSize = itemSize;
        ReadOnly = readOnly;
    }

    /// <summary>The element's <c>struct</c> format character.</summary>
    internal char Format { get; }

    /// <summary>The element's size in bytes.</summary>
    internal int ItemSize { get; }

    /// <summary>Whether Python may not write to it.</summary>
    internal bool ReadOnly { get; }

    /// <summary>The number of elements.</summary>
    internal abstract int Length { get; }

    /// <summary>Marks <paramref name="memory"/> for conversion to a writable <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static PyMemoryResult Wrap<T>(Memory<T> memory)
        where T : unmanaged => new Typed<T>(memory, readOnly: false);

    /// <summary>Marks <paramref name="memory"/> for conversion to a read-only <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static PyMemoryResult Wrap<T>(ReadOnlyMemory<T> memory)
        where T : unmanaged => new Typed<T>(memory, readOnly: true);

    /// <summary>A task's result, marked for conversion to a writable <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static async Task<PyMemoryResult> WrapAsync<T>(Task<Memory<T>> task)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(task);
        return Wrap(await task.ConfigureAwait(false));
    }

    /// <summary>A task's result, marked for conversion to a read-only <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static async Task<PyMemoryResult> WrapAsync<T>(Task<ReadOnlyMemory<T>> task)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(task);
        return Wrap(await task.ConfigureAwait(false));
    }

    /// <summary>A task's result, marked for conversion to a writable <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static async Task<PyMemoryResult> WrapAsync<T>(ValueTask<Memory<T>> task)
        where T : unmanaged => Wrap(await task.ConfigureAwait(false));

    /// <summary>A task's result, marked for conversion to a read-only <c>memoryview</c>.</summary>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    public static async Task<PyMemoryResult> WrapAsync<T>(ValueTask<ReadOnlyMemory<T>> task)
        where T : unmanaged => Wrap(await task.ConfigureAwait(false));

    /// <summary>Pins the memory.</summary>
    internal abstract MemoryHandle Pin();

    private sealed class Typed<T>(ReadOnlyMemory<T> memory, bool readOnly)
        : PyMemoryResult(FormatOf(), System.Runtime.CompilerServices.Unsafe.SizeOf<T>(), readOnly)
        where T : unmanaged
    {
        internal override int Length => memory.Length;

        internal override MemoryHandle Pin() => memory.Pin();

        private static char FormatOf() =>
            typeof(T) == typeof(byte) ? 'B'
            : typeof(T) == typeof(sbyte) ? 'b'
            : typeof(T) == typeof(short) ? 'h'
            : typeof(T) == typeof(ushort) ? 'H'
            : typeof(T) == typeof(int) ? 'i'
            : typeof(T) == typeof(uint) ? 'I'
            : typeof(T) == typeof(long) ? 'q'
            : typeof(T) == typeof(ulong) ? 'Q'
            : typeof(T) == typeof(float) ? 'f'
            : typeof(T) == typeof(double) ? 'd'
            : typeof(T) == typeof(bool) ? '?'
            : typeof(T) == typeof(Half) ? 'e'
            : throw new NotSupportedException(
                $"Memory of {typeof(T).Name} cannot cross to Python as a memoryview: its elements must be a primitive number.");
    }
}
