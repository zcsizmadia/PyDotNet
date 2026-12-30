using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Types;
using PyDotNet.Matplotlib.Internal;

namespace PyDotNet.Matplotlib;

/// <summary>
/// Wraps a <c>matplotlib.figure.Figure</c> and exposes rendering to PNG/SVG
/// byte arrays, along with access to the primary <see cref="Matplotlib.Axes"/>.
/// </summary>
/// <remarks>
/// Obtain instances via <see cref="MatplotlibModule.Figure"/>. Disposing a
/// <see cref="Figure"/> closes the underlying matplotlib figure (freeing its
/// memory in the Python interpreter) and disposes the associated <see cref="Matplotlib.Axes"/>.
/// </remarks>
public sealed class Figure : IDisposable
{
    private readonly PyObject _fig;
    private readonly bool _ownsAxes;
    private readonly PinnedBuffers _pins;
    private bool _disposed;

    /// <summary>The primary subplot axes created with this figure.</summary>
    public Axes Axes { get; }

    internal Figure(PyObject fig, Axes axes, PinnedBuffers pins, bool ownsAxes = true)
    {
        _fig = fig;
        Axes = axes;
        _pins = pins;
        _ownsAxes = ownsAxes;
    }

    // ── Rendering ─────────────────────────────────────────────────────────

    /// <summary>
    /// Renders the figure to a PNG byte array.
    /// </summary>
    /// <param name="dpi">Dots per inch for the output image (default 150).</param>
    public byte[] SaveToPng(int dpi = 150) => SaveToBytes("png", dpi);

    /// <summary>
    /// Renders the figure to an SVG byte array.
    /// </summary>
    public byte[] SaveToSvg() => SaveToBytes("svg", dpi: 72);

    /// <summary>
    /// Renders the figure to a PDF byte array.
    /// </summary>
    public byte[] SaveToPdf() => SaveToBytes("pdf", dpi: 72);

    /// <summary>
    /// Sets a title over the whole figure (<c>fig.suptitle</c>), above the axes' own titles.
    /// </summary>
    /// <param name="title">The title text.</param>
    public void SupTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var suptitle = _fig.GetAttr("suptitle");
        using var _ = suptitle.Call(title);
    }

    /// <summary>
    /// Adds a colour bar for <paramref name="image"/> beside its axes (<c>fig.colorbar</c>),
    /// showing which colour stands for which value.
    /// </summary>
    /// <param name="image">An image from <see cref="Axes.Imshow(double[,], HeatmapOptions)"/>.</param>
    /// <param name="label">Optional label along the bar.</param>
    public void Colorbar(AxesImage image, string? label = null) => Colorbar((IColorMappable)image, label);

    /// <summary>
    /// Adds a colour scale for <paramref name="mappable"/>, such as a <see cref="QuadMesh"/> or
    /// <see cref="ContourSet"/>, next to its axes (<c>fig.colorbar</c>).
    /// </summary>
    /// <param name="mappable">What the colour scale describes.</param>
    /// <param name="label">An optional label along the bar.</param>
    public void Colorbar(IColorMappable mappable, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(mappable);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var colorbar = _fig.GetAttr("colorbar");
        using var bar = colorbar.Call(mappable.AsPyObject());
        if (label is not null)
        {
            using var setLabel = bar.GetAttr("set_label");
            using var _ = setLabel.Call(label);
        }
    }

    /// <summary>
    /// Switches the figure to the constrained layout engine
    /// (<c>fig.set_layout_engine('constrained')</c>), which keeps titles, labels, legends
    /// and color bars from overlapping as the figure is drawn. Unlike <see cref="Tight"/>,
    /// which adjusts once, it applies on every render.
    /// </summary>
    public void UseConstrainedLayout()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var setEngine = _fig.GetAttr("set_layout_engine");
        using var _ = setEngine.Call("constrained");
    }

    /// <summary>
    /// Calls any <c>Figure</c> method by name, for those this wrapper doesn't cover, and returns
    /// the result, which the caller disposes.
    /// </summary>
    /// <param name="method">The method name, such as <c>set_facecolor</c>.</param>
    /// <param name="args">Positional arguments.</param>
    /// <param name="kwargs">Keyword arguments, or <see langword="null"/>.</param>
    public PyObject Call(string method, object?[] args, IDictionary<string, object?>? kwargs = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentNullException.ThrowIfNull(args);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _fig.GetAttr(method);
        return kwargs is null or { Count: 0 } ? fn.Call(args) : fn.Call(args, kwargs);
    }

    /// <summary>
    /// Returns the underlying <c>matplotlib.figure.Figure</c>, for calls this wrapper doesn't
    /// cover. It shares this figure's lifetime; do not dispose it.
    /// </summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _fig;
    }

    /// <summary>
    /// Calls <c>fig.tight_layout()</c> to automatically adjust subplot parameters
    /// so that the subplots fit into the figure area without overlapping.
    /// </summary>
    public void Tight()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var gil = new GilScope();
        var result = CallNoArgMethod(_fig.Handle, "tight_layout");
        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        NativeMethods.Py_DecRef(result);
    }

    /// <summary>
    /// Renders the figure to a byte array in the given format.
    /// </summary>
    /// <remarks>
    /// Saves with <c>bbox_inches='tight'</c>, which trims the whitespace around the plot,
    /// so a PNG's pixel size is usually smaller than width × height × dpi.
    /// </remarks>
    /// <param name="format">Matplotlib output format: <c>"png"</c>, <c>"svg"</c>, <c>"pdf"</c>, etc.</param>
    /// <param name="dpi">Dots per inch (ignored for vector formats).</param>
    public byte[] SaveToBytes(string format = "png", int dpi = 150)
        => SaveToBytes(format, new SaveOptions { Dpi = dpi });

    /// <summary>
    /// Renders the figure to a byte array in the given format, with
    /// <paramref name="options"/> for resolution, transparency, background and trimming.
    /// </summary>
    /// <param name="format">Matplotlib output format: <c>"png"</c>, <c>"svg"</c>, <c>"pdf"</c>, etc.</param>
    /// <param name="options">How to save.</param>
    public byte[] SaveToBytes(string format, SaveOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var gil = new GilScope();

        // buf = io.BytesIO()
        var io = NativeMethods.PyImport_ImportModule("io");
        if (io == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr buf;
        try
        {
            buf = CallNoArgMethod(io, "BytesIO");
        }
        finally
        {
            NativeMethods.Py_DecRef(io);
        }

        if (buf == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            // fig.savefig(buf, format=format, dpi=dpi, bbox_inches='tight')
            CallSaveFig(buf, format, options);

            // buf.seek(0)
            SeekToStart(buf);

            // data = buf.read()
            return ReadBytes(buf);
        }
        finally
        {
            NativeMethods.Py_DecRef(buf);
        }
    }

    /// <summary>
    /// Renders the figure and writes it to <paramref name="destination"/>, for example an
    /// HTTP response body. The stream is written after the GIL is released.
    /// </summary>
    /// <param name="destination">A writable stream; it's left open.</param>
    /// <param name="format">Matplotlib output format: <c>"png"</c>, <c>"svg"</c>, <c>"pdf"</c>, etc.</param>
    /// <param name="options">How to save; <see langword="null"/> for the defaults.</param>
    public void SaveTo(Stream destination, string format = "png", SaveOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var bytes = SaveToBytes(format, options ?? new SaveOptions());
        destination.Write(bytes, 0, bytes.Length);
    }

    /// <summary>
    /// Renders the figure and writes it to <paramref name="destination"/> asynchronously.
    /// Rendering happens before the first await, holding the GIL; only the write is
    /// asynchronous.
    /// </summary>
    /// <param name="destination">A writable stream; it's left open.</param>
    /// <param name="format">Matplotlib output format: <c>"png"</c>, <c>"svg"</c>, <c>"pdf"</c>, etc.</param>
    /// <param name="options">How to save; <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public Task SaveToAsync(
        Stream destination,
        string format = "png",
        SaveOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var bytes = SaveToBytes(format, options ?? new SaveOptions());
        return destination.WriteAsync(bytes, cancellationToken).AsTask();
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private void CallSaveFig(IntPtr buf, string format, SaveOptions options)
    {
        var savefig = NativeMethods.PyObject_GetAttrString(_fig.Handle, "savefig");
        if (savefig == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            // Build kwargs: {format, dpi, transparent[, facecolor][, bbox_inches: 'tight']}
            var kw = NativeMethods.PyDict_New();

            var pyFormat = NativeMethods.PyUnicode_FromString(format);
            _ = NativeMethods.PyDict_SetItemString(kw, "format", pyFormat);
            NativeMethods.Py_DecRef(pyFormat);

            var pyDpi = NativeMethods.PyLong_FromLong(options.Dpi);
            _ = NativeMethods.PyDict_SetItemString(kw, "dpi", pyDpi);
            NativeMethods.Py_DecRef(pyDpi);

            var pyTransparent = NativeMethods.PyBool_FromLong(options.Transparent ? 1 : 0);
            _ = NativeMethods.PyDict_SetItemString(kw, "transparent", pyTransparent);
            NativeMethods.Py_DecRef(pyTransparent);

            if (options.FaceColor is not null)
            {
                var pyFace = NativeMethods.PyUnicode_FromString(options.FaceColor);
                _ = NativeMethods.PyDict_SetItemString(kw, "facecolor", pyFace);
                NativeMethods.Py_DecRef(pyFace);
            }

            if (options.TightBoundingBox)
            {
                var pyTight = NativeMethods.PyUnicode_FromString("tight");
                _ = NativeMethods.PyDict_SetItemString(kw, "bbox_inches", pyTight);
                NativeMethods.Py_DecRef(pyTight);
            }

            // args tuple: (buf,)
            var args = NativeMethods.PyTuple_New(1);
            NativeMethods.Py_IncRef(buf);
            _ = NativeMethods.PyTuple_SetItem(args, 0, buf); // steals ref

            var result = NativeMethods.PyObject_Call(savefig, args, kw);
            NativeMethods.Py_DecRef(args);
            NativeMethods.Py_DecRef(kw);

            if (result == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            NativeMethods.Py_DecRef(result);
        }
        finally
        {
            NativeMethods.Py_DecRef(savefig);
        }
    }

    private static void SeekToStart(IntPtr buf)
    {
        var seek = NativeMethods.PyObject_GetAttrString(buf, "seek");
        if (seek == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var args = NativeMethods.PyTuple_New(1);
            _ = NativeMethods.PyTuple_SetItem(args, 0, NativeMethods.PyLong_FromLong(0));
            var result = NativeMethods.PyObject_CallObject(seek, args);
            NativeMethods.Py_DecRef(args);
            if (result == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            NativeMethods.Py_DecRef(result);
        }
        finally
        {
            NativeMethods.Py_DecRef(seek);
        }
    }

    private static byte[] ReadBytes(IntPtr buf)
    {
        var read = NativeMethods.PyObject_GetAttrString(buf, "read");
        if (read == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr pyBytes;
        try
        {
            pyBytes = NativeMethods.PyObject_CallObject(read, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.Py_DecRef(read);
        }

        if (pyBytes == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var rc = NativeMethods.PyBytes_AsStringAndSize(pyBytes, out var ptr, out var size);
            if (rc < 0)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            var bytes = new byte[size];
            System.Runtime.InteropServices.Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally
        {
            NativeMethods.Py_DecRef(pyBytes);
        }
    }

    private static IntPtr CallNoArgMethod(IntPtr obj, string method)
    {
        var attr = NativeMethods.PyObject_GetAttrString(obj, method);
        if (attr == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            return NativeMethods.PyObject_CallObject(attr, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.Py_DecRef(attr);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsAxes)
        {
            Axes.Dispose();
        }

        ClosePyplotFigure();
        _fig.Dispose();

        // Last: the figure, which might still view this memory, is gone.
        _pins.Dispose();
    }

    // plt.subplots registers the figure with pyplot's figure manager, which holds it until
    // plt.close: without this every figure stayed alive for the life of the process.
    private void ClosePyplotFigure()
    {
        if (!PyDotNet.Runtime.PyRuntime.IsInitialized)
        {
            return;
        }

        using var gil = new GilScope();
        var pyplot = NativeMethods.PyImport_ImportModule("matplotlib.pyplot");
        if (pyplot == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return;
        }

        try
        {
            var close = NativeMethods.PyObject_GetAttrString(pyplot, "close");
            if (close == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return;
            }

            try
            {
                var args = NativeMethods.PyTuple_New(1);
                NativeMethods.Py_IncRef(_fig.Handle);
                _ = NativeMethods.PyTuple_SetItem(args, 0, _fig.Handle); // steals the reference
                var result = NativeMethods.PyObject_CallObject(close, args);
                NativeMethods.Py_DecRef(args);

                // Dispose must not throw; a figure that can't be closed is only a leak.
                if (result == IntPtr.Zero)
                {
                    NativeMethods.PyErr_Clear();
                }
                else
                {
                    NativeMethods.Py_DecRef(result);
                }
            }
            finally
            {
                NativeMethods.Py_DecRef(close);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(pyplot);
        }
    }
}
