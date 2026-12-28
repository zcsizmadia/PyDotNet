using System.ComponentModel;

namespace PyDotNet.Arrow;

/// <summary>
/// Arrow data imported from Python for one call of an exported method. Used by generated
/// code: the wrapper disposes it when the method returns, which hands the buffers back to
/// Python, unless the method returned it, in which case its export owns it.
/// </summary>
/// <typeparam name="T">A <c>RecordBatch</c> or <c>IArrowArrayStream</c>.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyArrowArgument<T> : IDisposable, PyArrowInterop.ILent
    where T : class, IDisposable
{
    private bool _handedOver;
    private bool _disposed;

    internal PyArrowArgument(T? value) => Value = value;

    /// <summary>The imported data, or null for <c>None</c>.</summary>
    public T? Value { get; }

    object? PyArrowInterop.ILent.Value => Value;

    void PyArrowInterop.ILent.HandOver() => _handedOver = true;

    /// <summary>Releases the data, unless the method returned it.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        PyArrowInterop.Return(this);
        if (!_handedOver)
        {
            Value?.Dispose();
        }
    }
}
