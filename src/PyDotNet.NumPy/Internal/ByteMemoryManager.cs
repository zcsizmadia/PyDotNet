using System.Buffers;
using System.Runtime.InteropServices;

namespace PyDotNet.NumPy.Internal;

/// <summary>
/// The bytes of a <see cref="Memory{T}"/>, as a <see cref="Memory{T}"/> of <see langword="byte"/>
/// over the same storage, for element types Python has no buffer format for, such as
/// <see cref="System.Numerics.Complex"/>, or <see cref="Half"/> before Python 3.12. Pinning it pins the original memory.
/// </summary>
internal sealed class ByteMemoryManager<T> : MemoryManager<byte>
    where T : unmanaged
{
    private readonly Memory<T> _memory;

    internal ByteMemoryManager(Memory<T> memory)
    {
        _memory = memory;
    }

    public override Span<byte> GetSpan() => MemoryMarshal.AsBytes(_memory.Span);

    public override unsafe MemoryHandle Pin(int elementIndex = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(elementIndex, _memory.Length * sizeof(T));
        var handle = _memory.Pin();
        return new MemoryHandle((byte*)handle.Pointer + elementIndex, default, new Unpinner(handle));
    }

    public override void Unpin()
    {
        // Each Pin returns a handle that releases its own pin.
    }

    protected override void Dispose(bool disposing)
    {
        // Owns nothing: the original memory's owner keeps it alive.
    }

    private sealed class Unpinner(MemoryHandle handle) : IPinnable
    {
        private MemoryHandle _handle = handle;

        public MemoryHandle Pin(int elementIndex) => throw new NotSupportedException();

        public void Unpin() => _handle.Dispose();
    }
}
