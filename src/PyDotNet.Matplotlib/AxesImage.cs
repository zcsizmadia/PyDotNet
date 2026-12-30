using PyDotNet.Types;

namespace PyDotNet.Matplotlib;

/// <summary>
/// An image drawn by <see cref="Axes.Imshow(double[,], HeatmapOptions)"/>: a
/// <c>matplotlib.image.AxesImage</c>. Pass it to <see cref="Figure.Colorbar(AxesImage, string?)"/> to add a
/// colour scale.
/// </summary>
/// <remarks>
/// Disposing it releases this handle only; the image stays on the axes.
/// </remarks>
public sealed class AxesImage : IColorMappable, IDisposable
{
    private readonly PyObject _image;
    private bool _disposed;

    internal AxesImage(PyObject image)
    {
        _image = image;
    }

    /// <summary>
    /// Returns the underlying <c>AxesImage</c>, for calls this wrapper doesn't cover. It shares
    /// this handle's lifetime; do not dispose it.
    /// </summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _image;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _image.Dispose();
    }
}
