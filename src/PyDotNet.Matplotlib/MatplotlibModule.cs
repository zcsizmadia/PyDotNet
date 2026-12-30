using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;
using PyDotNet.Matplotlib.Internal;

namespace PyDotNet.Matplotlib;

/// <summary>
/// Main entry point for the PyDotNet Matplotlib plugin.
/// Imports <c>matplotlib</c> with the headless <c>Agg</c> backend and exposes
/// typed factory methods for creating <see cref="Figure"/> instances.
/// </summary>
/// <remarks>
/// <para>
/// Create an instance with <see cref="Import"/>:
/// <code>
/// using var interp = PyRuntime.CreateInterpreter();
/// using var plt = MatplotlibModule.Import(interp);
/// using var fig = plt.Figure();
/// fig.Axes.Plot(x, y, color: "steelblue", label: "Series A");
/// fig.Axes.SetTitle("My Chart");
/// byte[] png = fig.SaveToPng(dpi: 150);
/// </code>
/// </para>
/// <para>
/// The <c>Agg</c> backend is activated on the first import and persists for the
/// lifetime of the Python runtime. It is safe to call <see cref="Import"/> multiple
/// times from different interpreters in the same process.
/// </para>
/// <para>
/// <b>Python API coverage:</b> ~30 operations across <c>matplotlib</c>, <c>Figure</c>,
/// and <c>Axes</c>. Covers figure creation and subplot grids; line, scatter, bar, histogram,
/// fill-between, error-bar, image, box, pie and vertical-line plots; axis labels, title,
/// legend, grid, limits, scales, annotations and twin axes; and PNG, SVG and PDF rendering.
/// Notable gaps: color bars, 3-D plots, animation.
/// </para>
/// </remarks>
public sealed class MatplotlibModule : IDisposable
{
    private readonly PyModule _matplotlib;
    private readonly PyModule _figure;
    private bool _disposed;

    private MatplotlibModule(PyModule matplotlib, PyModule figure)
    {
        _matplotlib = matplotlib;
        _figure = figure;
    }

    /// <summary>
    /// Imports <c>matplotlib</c> (with the <c>Agg</c> backend) and <c>matplotlib.figure</c>
    /// via <paramref name="interpreter"/> and returns a new <see cref="MatplotlibModule"/>.
    /// </summary>
    /// <remarks>
    /// Figures are created as <c>matplotlib.figure.Figure</c> objects, not through
    /// <c>pyplot</c>. Pyplot keeps a global registry of figures and numbers new ones without
    /// a lock, so two threads creating figures at once could be handed the same figure.
    /// </remarks>
    /// <param name="interpreter">A live interpreter created with <see cref="PyRuntime.CreateInterpreter"/>.</param>
    /// <exception cref="PyInteropException">Thrown when <c>matplotlib</c> is not installed.</exception>
    public static MatplotlibModule Import(PyInterpreter interpreter)
    {
        ArgumentNullException.ThrowIfNull(interpreter);

        // Switch to Agg before anything imports pyplot so there is no attempt to connect
        // to a display server. Calling use() after pyplot is already imported raises
        // a warning and has no effect, so we guard with a check.
        interpreter.Execute("""
            import matplotlib as _pdn_mpl
            if _pdn_mpl.get_backend().lower() != 'agg':
                _pdn_mpl.use('Agg')
            """);

        var matplotlib = interpreter.ImportModule("matplotlib");
        var figure = interpreter.ImportModule("matplotlib.figure");
        return new MatplotlibModule(matplotlib, figure);
    }

    // ── Figure factory ────────────────────────────────────────────────────

    /// <summary>
    /// Creates a new <see cref="Figure"/> with a single <see cref="Axes"/> subplot.
    /// </summary>
    /// <param name="widthInches">Figure width in inches (default 10).</param>
    /// <param name="heightInches">Figure height in inches (default 6).</param>
    /// <param name="dpi">Resolution for raster formats in dots per inch (default 100).</param>
    public Figure Figure(double widthInches = 10.0, double heightInches = 6.0, int dpi = 100)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var fig = NewFigure(widthInches, heightInches, dpi);
        try
        {
            using var subplots = fig.GetAttr("subplots");
            var ax = subplots.Call();
            var pins = new PinnedBuffers();
            return new Figure(fig, new Axes(ax, pins), pins);
        }
        catch
        {
            fig.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates a grid of <paramref name="rows"/> × <paramref name="cols"/> subplots.
    /// </summary>
    /// <param name="rows">Number of subplot rows.</param>
    /// <param name="cols">Number of subplot columns.</param>
    /// <param name="widthInches">Figure width in inches (default 12).</param>
    /// <param name="heightInches">Figure height in inches (default 8).</param>
    /// <param name="dpi">Resolution for raster formats in dots per inch (default 100).</param>
    /// <returns>
    /// A tuple containing the <see cref="Figure"/> and a [rows, cols] grid of <see cref="Axes"/>.
    /// The <see cref="Figure"/> does <b>not</b> own the axes; dispose each <see cref="Axes"/> in the grid
    /// before disposing the <see cref="Figure"/>.
    /// </returns>
    public (Figure Figure, Axes[,] Axes) Subplots(
        int rows, int cols,
        double widthInches = 12.0, double heightInches = 8.0, int dpi = 100)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(cols, 1);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var fig = NewFigure(widthInches, heightInches, dpi);
        try
        {
            // squeeze=False guarantees axes is always a 2-D ndarray regardless of shape.
            using var subplots = fig.GetAttr("subplots");
            using var axes = subplots.Call([rows, cols], new Dictionary<string, object?> { ["squeeze"] = false });

            using var gil = new GilScope();

            // Build the C# Axes[rows, cols] grid by indexing into the numpy 2-D array.
            var pins = new PinnedBuffers();
            var axesGrid = new Axes[rows, cols];
            for (int r = 0; r < rows; r++)
            {
                var rowHandle = NativeMethods.PySequence_GetItem(axes.Handle, r);
                if (rowHandle == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
                try
                {
                    for (int c = 0; c < cols; c++)
                    {
                        var axHandle = NativeMethods.PySequence_GetItem(rowHandle, c);
                        if (axHandle == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
                        axesGrid[r, c] = new Axes(PyObject.FromNewReference(axHandle), pins);
                    }
                }
                finally
                {
                    NativeMethods.Py_DecRef(rowHandle);
                }
            }

            // Figure gets axes[0,0] as its primary Axes, but does NOT own the grid (ownsAxes=false).
            return (new Figure(fig, axesGrid[0, 0], pins, ownsAxes: false), axesGrid);
        }
        catch
        {
            fig.Dispose();
            throw;
        }
    }

    /// <summary><c>matplotlib.figure.Figure(figsize=(w, h), dpi=dpi)</c>, outside pyplot's registry.</summary>
    private PyObject NewFigure(double widthInches, double heightInches, int dpi) =>

        // The C# ValueTuple is converted to a Python tuple by TypeConverter (ITuple handler).
        _figure.Call(
            "Figure",
            [],
            new Dictionary<string, object?> { ["figsize"] = (widthInches, heightInches), ["dpi"] = dpi });

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _figure.Dispose();
        _matplotlib.Dispose();
    }
}
