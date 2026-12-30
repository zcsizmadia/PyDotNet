using PyDotNet.Types;

namespace PyDotNet.Matplotlib.Internal;

/// <summary>
/// The .NET buffers a figure's plots were given without copying, kept pinned until the
/// figure is disposed. Matplotlib copies the data it is given today, but a view it kept into
/// an unpinned buffer would read freed or moved memory, so the pins outlive every call.
/// </summary>
internal sealed class PinnedBuffers : IDisposable
{
    private readonly List<IDisposable> _pins = [];
    private bool _disposed;

    /// <summary>
    /// Wraps <paramref name="data"/> as a read-only, zero-copy <c>numpy.ndarray</c> of
    /// <paramref name="shape"/>, pinned until <see cref="Dispose"/>. The caller disposes the
    /// returned array object; the pin stays.
    /// </summary>
    public PyObject AsNumpy(ReadOnlyMemory<double> data, params long[] shape)
    {
        lock (_pins)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        var view = PyMemoryView<double>.From(data);
        try
        {
            using var numpy = ImportNumpy();
            using var frombuffer = numpy.GetAttr("frombuffer");
            using var flat = frombuffer.Call([view.PyObject], new Dictionary<string, object?> { ["dtype"] = "float64" });
            using var reshape = flat.GetAttr("reshape");
            var array = reshape.Call([shape]);

            lock (_pins)
            {
                if (_disposed)
                {
                    array.Dispose();
                    throw new ObjectDisposedException(nameof(PinnedBuffers));
                }

                _pins.Add(view);
            }

            return array;
        }
        catch
        {
            view.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        IDisposable[] pins;
        lock (_pins)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pins = [.. _pins];
            _pins.Clear();
        }

        foreach (var pin in pins)
        {
            pin.Dispose();
        }
    }

    private static PyObject ImportNumpy()
    {
        using var gil = new PyDotNet.Native.GilScope();
        var numpy = PyDotNet.Native.NativeMethods.PyImport_ImportModule("numpy");
        if (numpy == IntPtr.Zero)
        {
            PyDotNet.Exceptions.PythonException.ThrowIfPythonErrorOccurred();
        }

        return PyObject.FromNewReference(numpy);
    }
}
