using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Types;
using PyDotNet.Matplotlib.Internal;

namespace PyDotNet.Matplotlib;

/// <summary>
/// Wraps a <c>matplotlib.axes.Axes</c> and exposes typed plot methods, axis
/// labelling, and decorations.
/// </summary>
/// <remarks>
/// Obtain instances via <see cref="Figure.Axes"/>. Disposing a figure from
/// <see cref="MatplotlibModule.Figure"/> disposes its axes. The axes grid from
/// <see cref="MatplotlibModule.Subplots"/> and the axes from <see cref="Twinx"/> are not
/// owned by the figure: dispose them yourself.
/// </remarks>
public sealed class Axes : IDisposable
{
    private readonly PyObject _ax;
    private readonly PinnedBuffers _pins;
    private bool _disposed;

    // The pins belong to the figure, shared by all its axes, and are released when the
    // figure is disposed, not the axes: in a subplot grid an Axes can be disposed first.
    internal Axes(PyObject ax, PinnedBuffers pins)
    {
        _ax = ax;
        _pins = pins;
    }

    // ── Zero-copy inputs ──────────────────────────────────────────────────

    /// <summary>
    /// Draws a line chart (<c>ax.plot</c>) from .NET memory without boxing each value into a
    /// Python list: the memory is pinned and handed to Matplotlib as a NumPy view, and stays
    /// pinned until the figure is disposed. Don't change it before then.
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="y">Y-axis values, as many as <paramref name="x"/>.</param>
    /// <param name="options">Markers, line style and the other <see cref="LineOptions"/>, or <see langword="null"/>.</param>
    public void Plot(ReadOnlyMemory<double> x, ReadOnlyMemory<double> y, LineOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireSameLength(x.Length, y.Length);
        using var xs = _pins.AsNumpy(x, x.Length);
        using var ys = _pins.AsNumpy(y, y.Length);
        CallAxesMethod("plot", [xs, ys], options?.ToKwargs());
    }

    /// <summary>
    /// Draws a scatter chart (<c>ax.scatter</c>) from .NET memory without boxing; see
    /// <see cref="Plot(ReadOnlyMemory{double}, ReadOnlyMemory{double}, LineOptions?)"/> for how
    /// the memory is held.
    /// </summary>
    public void Scatter(ReadOnlyMemory<double> x, ReadOnlyMemory<double> y, string? color = null, string? label = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireSameLength(x.Length, y.Length);
        using var xs = _pins.AsNumpy(x, x.Length);
        using var ys = _pins.AsNumpy(y, y.Length);
        var kwargs = new Dictionary<string, object?>();
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }
        CallAxesMethod("scatter", [xs, ys], kwargs);
    }

    /// <summary>
    /// Displays row-major <paramref name="data"/> of <paramref name="rows"/> × <paramref name="cols"/>
    /// as a heatmap (<c>ax.imshow</c>) without copying it into Python lists; the memory stays
    /// pinned until the figure is disposed.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="data"/> doesn't hold <paramref name="rows"/> × <paramref name="cols"/> values.</exception>
    public AxesImage Imshow(ReadOnlyMemory<double> data, int rows, int cols, HeatmapOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cols);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (data.Length != (long)rows * cols)
        {
            throw new ArgumentException($"{data.Length} values given for a {rows} x {cols} image.", nameof(data));
        }

        using var image = _pins.AsNumpy(data, rows, cols);
        return ImshowCore(image, options ?? new HeatmapOptions());
    }

    /// <summary>
    /// Displays any 2-D array-like Python object as a heatmap (<c>ax.imshow</c>), such as a
    /// NumPy array from <c>PyDotNet.NumPy</c>'s <c>NdArray.AsPyObject()</c>, without converting
    /// it. The caller still owns <paramref name="array"/>.
    /// </summary>
    public AxesImage Imshow(PyObject array, HeatmapOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(array);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return ImshowCore(array, options ?? new HeatmapOptions());
    }

    /// <summary>
    /// Draws <paramref name="z"/> as a grid of coloured cells (<c>ax.pcolormesh</c>), one cell per
    /// value, with row 0 at the bottom. Unlike <see cref="Imshow(double[,], HeatmapOptions)"/>, cells
    /// keep their aspect to the axes' data scale.
    /// </summary>
    /// <param name="z">The values, rows × columns.</param>
    /// <param name="colorMap">Colour map name.</param>
    /// <param name="vMin">Value at the bottom of the colour scale, or <see langword="null"/> for the data minimum.</param>
    /// <param name="vMax">Value at the top of the colour scale, or <see langword="null"/> for the data maximum.</param>
    public QuadMesh Pcolormesh(double[,] z, string colorMap = "viridis", double? vMin = null, double? vMax = null)
    {
        ArgumentNullException.ThrowIfNull(z);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var values = Grid(z);
        return PcolormeshCore([values], colorMap, vMin, vMax);
    }

    /// <summary>
    /// Draws <paramref name="z"/> as coloured cells at the given coordinates (<c>ax.pcolormesh(x, y, z, shading="auto")</c>):
    /// <paramref name="x"/> has one value per column and <paramref name="y"/> one per row (cell
    /// centres), or one more each (cell edges).
    /// </summary>
    public QuadMesh Pcolormesh(double[] x, double[] y, double[,] z, string colorMap = "viridis", double? vMin = null, double? vMax = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentNullException.ThrowIfNull(z);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var xs = _pins.AsNumpy(x, x.Length);
        using var ys = _pins.AsNumpy(y, y.Length);
        using var values = Grid(z);
        return PcolormeshCore([xs, ys, values], colorMap, vMin, vMax);
    }

    /// <summary>
    /// Draws contour lines, or filled contours with <see cref="ContourOptions.Filled"/>, of
    /// <paramref name="z"/> (<c>ax.contour</c> / <c>ax.contourf</c>), with row 0 at the bottom.
    /// </summary>
    public ContourSet Contour(double[,] z, ContourOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(z);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var values = Grid(z);
        return ContourCore([values], options ?? new ContourOptions());
    }

    /// <summary>
    /// Draws contours of <paramref name="z"/> at the given coordinates: <paramref name="x"/> has
    /// one value per column and <paramref name="y"/> one per row.
    /// </summary>
    public ContourSet Contour(double[] x, double[] y, double[,] z, ContourOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentNullException.ThrowIfNull(z);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var xs = _pins.AsNumpy(x, x.Length);
        using var ys = _pins.AsNumpy(y, y.Length);
        using var values = Grid(z);
        return ContourCore([xs, ys, values], options ?? new ContourOptions());
    }

    private PyObject Grid(double[,] z)
    {
        var flat = new double[z.Length];
        Buffer.BlockCopy(z, 0, flat, 0, flat.Length * sizeof(double));
        return _pins.AsNumpy(flat, z.GetLength(0), z.GetLength(1));
    }

    private QuadMesh PcolormeshCore(object?[] args, string colorMap, double? vMin, double? vMax)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(colorMap);
        var kwargs = new Dictionary<string, object?> { ["cmap"] = colorMap, ["shading"] = "auto" };
        if (vMin is { } min) { kwargs["vmin"] = min; }
        if (vMax is { } max) { kwargs["vmax"] = max; }
        using var fn = _ax.GetAttr("pcolormesh");
        return new QuadMesh(fn.Call(args, kwargs));
    }

    private ContourSet ContourCore(object?[] args, ContourOptions options)
    {
        using var fn = _ax.GetAttr(options.Filled ? "contourf" : "contour");
        var kwargs = options.ToKwargs();
        return new ContourSet(kwargs.Count == 0 ? fn.Call(args) : fn.Call(args, kwargs));
    }

    private AxesImage ImshowCore(PyObject image, HeatmapOptions options)
    {
        var kwargs = new Dictionary<string, object?> { ["cmap"] = options.ColorMap, ["aspect"] = options.Aspect };
        if (options.VMin is { } vmin) { kwargs["vmin"] = vmin; }
        if (options.VMax is { } vmax) { kwargs["vmax"] = vmax; }
        if (options.Interpolation is not null) { kwargs["interpolation"] = options.Interpolation; }
        if (options.Origin is not null) { kwargs["origin"] = options.Origin; }

        using var imshow = _ax.GetAttr("imshow");
        return new AxesImage(imshow.Call([image], kwargs));
    }

    private static void RequireSameLength(int x, int y)
    {
        if (x != y)
        {
            throw new ArgumentException($"x has {x} values and y has {y}; they must match.");
        }
    }

    // ── Plot types ────────────────────────────────────────────────────────

    /// <summary>
    /// Draws a line chart (<c>ax.plot</c>).
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="y">Y-axis values.</param>
    /// <param name="color">Optional line colour (any matplotlib colour string).</param>
    /// <param name="label">Optional legend label.</param>
    /// <param name="lineStyle">Optional line style: <c>"-"</c>, <c>"--"</c>, <c>":"</c>, <c>"-."</c>.</param>
    public void Plot(
        double[] x, double[] y,
        string? color = null, string? label = null, string? lineStyle = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (color     is not null) { kwargs["color"]     = color; }
        if (label     is not null) { kwargs["label"]     = label; }
        if (lineStyle is not null) { kwargs["linestyle"] = lineStyle; }

        CallAxesMethod("plot", [x, y], kwargs);
    }

    /// <summary>
    /// Draws a line chart (<c>ax.plot</c>) with markers, widths and the other
    /// <see cref="LineOptions"/>.
    /// </summary>
    public void Plot(double[] x, double[] y, LineOptions options)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("plot", [x, y], options.ToKwargs());
    }

    /// <summary>
    /// Draws a stacked area chart (<c>ax.stackplot</c>): each series in
    /// <paramref name="series"/> is drawn on top of the ones before it.
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="series">One array of Y values per layer, each as long as <paramref name="x"/>.</param>
    /// <param name="labels">Optional legend label per layer.</param>
    public void Stackplot(double[] x, double[][] series, string[]? labels = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(series);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (labels is not null) { kwargs["labels"] = labels; }
        CallAxesMethod("stackplot", [x, series], kwargs);
    }

    /// <summary>
    /// Draws one violin per array in <paramref name="data"/> (<c>ax.violinplot</c>), showing
    /// each distribution's shape, at X positions 1, 2, ….
    /// </summary>
    /// <param name="data">One array of values per violin.</param>
    /// <param name="labels">Optional label under each violin.</param>
    /// <param name="showMedians">Whether to mark each median.</param>
    public void Violinplot(double[][] data, string[]? labels = null, bool showMedians = true)
    {
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);

        CallAxesMethod("violinplot", [data], new Dictionary<string, object?> { ["showmedians"] = showMedians });
        if (labels is not null)
        {
            SetXTicks([.. Enumerable.Range(1, data.Length).Select(i => (double)i)], labels);
        }
    }

    /// <summary>
    /// Draws a line chart over dates (<c>ax.plot</c>); the X axis becomes a date axis.
    /// </summary>
    /// <remarks>
    /// Each <see cref="DateTime"/> is plotted at its wall-clock value, whatever its
    /// <see cref="DateTime.Kind"/>: no time zone conversion happens. Convert to one time zone
    /// before plotting; for <see cref="DateTimeOffset"/> values, pass
    /// <see cref="DateTimeOffset.UtcDateTime"/> or <see cref="DateTimeOffset.DateTime"/>.
    /// Use <see cref="SetXDateFormat"/> to choose how dates are labelled.
    /// </remarks>
    /// <param name="x">Dates for the X axis.</param>
    /// <param name="y">Y-axis values.</param>
    /// <param name="color">Optional line colour (any matplotlib colour string).</param>
    /// <param name="label">Optional legend label.</param>
    /// <param name="lineStyle">Optional line style: <c>"-"</c>, <c>"--"</c>, <c>":"</c>, <c>"-."</c>.</param>
    public void Plot(
        DateTime[] x, double[] y,
        string? color = null, string? label = null, string? lineStyle = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (color     is not null) { kwargs["color"]     = color; }
        if (label     is not null) { kwargs["label"]     = label; }
        if (lineStyle is not null) { kwargs["linestyle"] = lineStyle; }

        // As a list of datetime.datetime, which Matplotlib recognises as dates.
        CallAxesMethod("plot", [x.Cast<object>().ToList(), y], kwargs);
    }

    /// <summary>
    /// Labels a date X axis with <paramref name="format"/>, a <c>strftime</c> format such as
    /// <c>%Y-%m-%d</c> or <c>%b %d %H:%M</c> (<c>mdates.DateFormatter</c>).
    /// </summary>
    /// <param name="format">A Python <c>strftime</c> format.</param>
    public void SetXDateFormat(string format)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var gil = new GilScope();
        var dates = NativeMethods.PyImport_ImportModule("matplotlib.dates");
        if (dates == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        using var datesModule = PyObject.FromNewReference(dates);
        using var formatterType = datesModule.GetAttr("DateFormatter");
        using var formatter = formatterType.Call(format);
        using var xaxis = _ax.GetAttr("xaxis");
        using var setFormatter = xaxis.GetAttr("set_major_formatter");
        using var _ = setFormatter.Call(formatter);
    }

    /// <summary>
    /// Draws a scatter chart (<c>ax.scatter</c>).
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="y">Y-axis values.</param>
    /// <param name="color">Optional marker colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void Scatter(
        double[] x, double[] y,
        string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("scatter", [x, y], kwargs);
    }

    /// <summary>
    /// Draws a bar chart (<c>ax.bar</c>).
    /// </summary>
    /// <param name="categories">Category labels for the X axis.</param>
    /// <param name="values">Bar heights.</param>
    /// <param name="color">Optional bar colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void Bar(
        string[] categories, double[] values,
        string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(values);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("bar", [categories, values], kwargs);
    }

    /// <summary>
    /// Draws a bar chart (<c>ax.bar</c>) with <see cref="BarOptions"/>; set
    /// <see cref="BarOptions.Bottom"/> to stack it on another series.
    /// </summary>
    public void Bar(string[] categories, double[] values, BarOptions options)
    {
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (options.Bottom is not null) { kwargs["bottom"] = options.Bottom; }
        if (options.Width is { } width) { kwargs["width"] = width; }
        if (options.Color is not null) { kwargs["color"] = options.Color; }
        if (options.Label is not null) { kwargs["label"] = options.Label; }

        CallAxesMethod("bar", [categories, values], kwargs);
    }

    /// <summary>
    /// Draws a horizontal bar chart (<c>ax.barh</c>): categories on the Y axis.
    /// </summary>
    /// <param name="categories">Category labels for the Y axis.</param>
    /// <param name="values">Bar lengths.</param>
    /// <param name="color">Optional bar colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void Barh(
        string[] categories, double[] values,
        string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(values);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?>();
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("barh", [categories, values], kwargs);
    }

    /// <summary>
    /// Draws a horizontal line across the axes at <paramref name="y"/> (<c>ax.axhline</c>),
    /// for thresholds and baselines.
    /// </summary>
    /// <param name="y">Y position, in data coordinates.</param>
    /// <param name="color">Optional line colour.</param>
    /// <param name="lineStyle">Optional line style: <c>"-"</c>, <c>"--"</c>, <c>":"</c>, <c>"-."</c>.</param>
    /// <param name="label">Optional legend label.</param>
    public void AxHLine(double y, string? color = null, string? lineStyle = null, string? label = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("axhline", [y], LineKwargs(color, lineStyle, label));
    }

    /// <summary>
    /// Draws a vertical line across the axes at <paramref name="x"/> (<c>ax.axvline</c>).
    /// </summary>
    /// <param name="x">X position, in data coordinates.</param>
    /// <param name="color">Optional line colour.</param>
    /// <param name="lineStyle">Optional line style: <c>"-"</c>, <c>"--"</c>, <c>":"</c>, <c>"-."</c>.</param>
    /// <param name="label">Optional legend label.</param>
    public void AxVLine(double x, string? color = null, string? lineStyle = null, string? label = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("axvline", [x], LineKwargs(color, lineStyle, label));
    }

    private static Dictionary<string, object?> LineKwargs(string? color, string? lineStyle, string? label)
    {
        var kwargs = new Dictionary<string, object?>();
        if (color is not null) { kwargs["color"] = color; }
        if (lineStyle is not null) { kwargs["linestyle"] = lineStyle; }
        if (label is not null) { kwargs["label"] = label; }
        return kwargs;
    }

    /// <summary>
    /// Draws a histogram (<c>ax.hist</c>).
    /// </summary>
    /// <param name="values">Data values.</param>
    /// <param name="bins">Number of bins (default 10).</param>
    /// <param name="color">Optional bar colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void Hist(
        double[] values, int bins = 10,
        string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["bins"] = bins };
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("hist", [values], kwargs);
    }

    /// <summary>
    /// Shades the area between two curves (<c>ax.fill_between</c>).
    /// Useful for confidence intervals and range bands.
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="y1">Lower boundary values.</param>
    /// <param name="y2">Upper boundary values.</param>
    /// <param name="alpha">Opacity of the fill (0–1, default 0.3).</param>
    /// <param name="color">Optional fill colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void FillBetween(
        double[] x, double[] y1, double[] y2,
        double alpha = 0.3, string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y1);
        ArgumentNullException.ThrowIfNull(y2);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["alpha"] = alpha };
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("fill_between", [x, y1, y2], kwargs);
    }

    /// <summary>
    /// Plots data with error bars (<c>ax.errorbar</c>).
    /// </summary>
    /// <param name="x">X-axis values.</param>
    /// <param name="y">Y-axis values.</param>
    /// <param name="yErr">Symmetric error for each point.</param>
    /// <param name="fmt">Format string (e.g. <c>"o"</c>, <c>"s-"</c>). Defaults to no connecting line.</param>
    /// <param name="color">Optional colour.</param>
    /// <param name="label">Optional legend label.</param>
    public void ErrorBar(
        double[] x, double[] y, double[] yErr,
        string fmt = "o", string? color = null, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentNullException.ThrowIfNull(yErr);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["yerr"] = yErr, ["fmt"] = fmt };
        if (color is not null) { kwargs["color"] = color; }
        if (label is not null) { kwargs["label"] = label; }

        CallAxesMethod("errorbar", [x, y], kwargs);
    }

    /// <summary>
    /// Plots data with vertical and/or horizontal error bars (<c>ax.errorbar</c>).
    /// </summary>
    public void ErrorBar(double[] x, double[] y, ErrorBarOptions options)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["fmt"] = options.Format };
        if (options.YErr is not null) { kwargs["yerr"] = options.YErr; }
        if (options.XErr is not null) { kwargs["xerr"] = options.XErr; }
        if (options.CapSize is { } cap) { kwargs["capsize"] = cap; }
        if (options.Color is not null) { kwargs["color"] = options.Color; }
        if (options.Label is not null) { kwargs["label"] = options.Label; }

        CallAxesMethod("errorbar", [x, y], kwargs);
    }

    /// <summary>
    /// Displays a 2-D array as an image / heatmap (<c>ax.imshow</c>).
    /// </summary>
    /// <param name="data">2-D data array (rows × cols).</param>
    /// <param name="colorMap">Matplotlib colormap name (default <c>"viridis"</c>).</param>
    /// <param name="aspect">Aspect ratio: <c>"auto"</c> or <c>"equal"</c> (default <c>"auto"</c>).</param>
    public void Imshow(double[,] data, string colorMap = "viridis", string aspect = "auto")
    {
        using var image = Imshow(data, new HeatmapOptions { ColorMap = colorMap, Aspect = aspect });
    }

    /// <summary>
    /// Draws a 2-D array as a heatmap (<c>ax.imshow</c>) with <paramref name="options"/>, and
    /// returns the image, which <see cref="Figure.Colorbar(AxesImage, string?)"/> takes.
    /// </summary>
    /// <param name="data">Row-major 2-D data; row 0 is at the top unless <see cref="HeatmapOptions.Origin"/> says otherwise.</param>
    /// <param name="options">Colour map, scale, interpolation and origin.</param>
    public AxesImage Imshow(double[,] data, HeatmapOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        int rows = data.GetLength(0);
        int cols = data.GetLength(1);

        // One flat copy (a rectangular array can't be handed over as Memory<double>), then
        // zero-copy from there, rather than a jagged copy and a Python list of lists.
        var flat = new double[data.Length];
        Buffer.BlockCopy(data, 0, flat, 0, flat.Length * sizeof(double));

        using var image = _pins.AsNumpy(flat, rows, cols);
        return ImshowCore(image, options);
    }

    /// <summary>
    /// Draws a box-and-whisker plot (<c>ax.boxplot</c>).
    /// </summary>
    /// <param name="data">One array of values per box.</param>
    /// <param name="labels">Labels for each box.</param>
    public void BoxPlot(double[][] data, string[] labels)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(labels);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["tick_labels"] = labels };
        CallAxesMethod("boxplot", [data], kwargs);
    }

    /// <summary>
    /// Draws a pie chart (<c>ax.pie</c>).
    /// </summary>
    /// <param name="values">Wedge sizes (need not be normalised).</param>
    /// <param name="labels">Label for each wedge.</param>
    /// <param name="autopct">
    /// Format string for in-wedge percentages (e.g. <c>"%1.1f%%"</c>).
    /// Pass <see langword="null"/> to suppress percentage labels.
    /// </param>
    public void Pie(double[] values, string[] labels, string? autopct = "%1.1f%%")
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(labels);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["labels"] = labels };
        if (autopct is not null) { kwargs["autopct"] = autopct; }

        CallAxesMethod("pie", [values], kwargs);
    }

    /// <summary>
    /// Draws vertical lines at each x position (<c>ax.vlines</c>).
    /// </summary>
    /// <param name="x">X positions for the lines.</param>
    /// <param name="yMin">Lower y bound for each line.</param>
    /// <param name="yMax">Upper y bound for each line.</param>
    /// <param name="color">Optional line colour.</param>
    /// <param name="lineWidth">Line width in points (default 1.0).</param>
    public void VLines(
        double[] x, double yMin, double yMax,
        string? color = null, double lineWidth = 1.0)
    {
        ArgumentNullException.ThrowIfNull(x);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["linewidth"] = lineWidth };
        if (color is not null) { kwargs["colors"] = color; }

        CallAxesMethod("vlines", [x, yMin, yMax], kwargs);
    }

    // ── Decorations ───────────────────────────────────────────────────────

    /// <summary>Sets the plot title (<c>ax.set_title</c>).</summary>
    public void SetTitle(string title)
    {
        ArgumentNullException.ThrowIfNull(title);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_title", [title]);
    }

    /// <summary>Sets the X-axis label (<c>ax.set_xlabel</c>).</summary>
    public void SetXLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_xlabel", [label]);
    }

    /// <summary>Sets the Y-axis label (<c>ax.set_ylabel</c>).</summary>
    public void SetYLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_ylabel", [label]);
    }

    /// <summary>
    /// Displays a legend for all plotted series that have a <c>label</c> set.
    /// </summary>
    public void Legend()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("legend", []);
    }

    /// <summary>
    /// Displays a legend at <paramref name="location"/> (<c>ax.legend(loc=...)</c>):
    /// <c>"best"</c>, <c>"upper right"</c>, <c>"lower left"</c>, <c>"center"</c> and the other
    /// Matplotlib location strings.
    /// </summary>
    /// <param name="location">A Matplotlib legend location.</param>
    public void Legend(string location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(location);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("legend", [], new Dictionary<string, object?> { ["loc"] = location });
    }

    /// <summary>
    /// Places X ticks at <paramref name="positions"/>, labelled with <paramref name="labels"/>
    /// if given (<c>ax.set_xticks</c>), and rotates the labels by
    /// <paramref name="rotation"/> degrees if given, which helps long category names fit.
    /// </summary>
    public void SetXTicks(double[] positions, string[]? labels = null, double? rotation = null)
        => SetTicks("x", positions, labels, rotation);

    /// <summary>
    /// Places Y ticks at <paramref name="positions"/>, labelled with <paramref name="labels"/>
    /// if given (<c>ax.set_yticks</c>), rotated by <paramref name="rotation"/> degrees if given.
    /// </summary>
    public void SetYTicks(double[] positions, string[]? labels = null, double? rotation = null)
        => SetTicks("y", positions, labels, rotation);

    /// <summary>Rotates the existing X tick labels by <paramref name="degrees"/> (<c>ax.tick_params(axis='x', labelrotation=...)</c>).</summary>
    public void RotateXTickLabels(double degrees)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("tick_params", [], new Dictionary<string, object?> { ["axis"] = "x", ["labelrotation"] = degrees });
    }

    private void SetTicks(string axis, double[] positions, string[]? labels, double? rotation)
    {
        ArgumentNullException.ThrowIfNull(positions);
        ObjectDisposedException.ThrowIf(_disposed, this);

        CallAxesMethod($"set_{axis}ticks", [positions]);
        if (labels is not null)
        {
            CallAxesMethod($"set_{axis}ticklabels", [labels]);
        }

        if (rotation is { } degrees)
        {
            CallAxesMethod("tick_params", [], new Dictionary<string, object?> { ["axis"] = axis, ["labelrotation"] = degrees });
        }
    }

    /// <summary>
    /// Calls any <c>Axes</c> method by name, for those this wrapper doesn't cover, and returns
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
        using var fn = _ax.GetAttr(method);
        return kwargs is null or { Count: 0 } ? fn.Call(args) : fn.Call(args, kwargs);
    }

    /// <summary>
    /// Returns the underlying <c>matplotlib.axes.Axes</c>, for calls this wrapper doesn't
    /// cover. It shares these axes' lifetime; do not dispose it.
    /// </summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _ax;
    }

    /// <summary>
    /// Shows or hides the background grid (<c>ax.grid</c>).
    /// </summary>
    /// <param name="visible"><see langword="true"/> to show (default), <see langword="false"/> to hide.</param>
    public void Grid(bool visible = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("grid", [visible]);
    }

    /// <summary>
    /// Sets the X-axis display range (<c>ax.set_xlim</c>).
    /// </summary>
    public void SetXLim(double min, double max)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_xlim", [min, max]);
    }

    /// <summary>
    /// Sets the Y-axis display range (<c>ax.set_ylim</c>).
    /// </summary>
    public void SetYLim(double min, double max)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_ylim", [min, max]);
    }

    /// <summary>
    /// Sets the X-axis scale (<c>ax.set_xscale</c>).
    /// </summary>
    /// <param name="scale">Scale type: <c>"linear"</c>, <c>"log"</c>, <c>"symlog"</c>, <c>"logit"</c>.</param>
    public void SetXScale(string scale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scale);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_xscale", [scale]);
    }

    /// <summary>
    /// Sets the Y-axis scale (<c>ax.set_yscale</c>).
    /// </summary>
    /// <param name="scale">Scale type: <c>"linear"</c>, <c>"log"</c>, <c>"symlog"</c>, <c>"logit"</c>.</param>
    public void SetYScale(string scale)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scale);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CallAxesMethod("set_yscale", [scale]);
    }

    /// <summary>
    /// Adds a text annotation at the data coordinates (<c>ax.annotate</c>).
    /// </summary>
    /// <param name="text">The annotation text.</param>
    /// <param name="x">X data coordinate of the annotation point.</param>
    /// <param name="y">Y data coordinate of the annotation point.</param>
    public void Annotate(string text, double x, double y)
    {
        ArgumentNullException.ThrowIfNull(text);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var kwargs = new Dictionary<string, object?> { ["xy"] = new double[] { x, y } };
        CallAxesMethod("annotate", [text], kwargs);
    }

    /// <summary>
    /// Creates a twin <see cref="Axes"/> that shares the X axis and has an independent right Y axis
    /// (<c>ax.twinx()</c>). The caller is responsible for disposing the returned axes.
    /// </summary>
    public Axes Twinx()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var gil = new GilScope();
        var fn = NativeMethods.PyObject_GetAttrString(_ax.Handle, "twinx");
        if (fn == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var axHandle = NativeMethods.PyObject_CallObject(fn, IntPtr.Zero);
            if (axHandle == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            return new Axes(PyObject.FromNewReference(axHandle), _pins);
        }
        finally
        {
            NativeMethods.Py_DecRef(fn);
        }
    }

    // ── Internal helpers ──────────────────────────────────────────────────

    private void CallAxesMethod(string name, object?[] args, IDictionary<string, object?>? kwargs = null)
    {
        using var gil = new GilScope();

        var func = NativeMethods.PyObject_GetAttrString(_ax.Handle, name);
        if (func == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var result = kwargs is null or { Count: 0 }
                ? PyModule.CallInternal(func, args)
                : PyModule.CallWithKwargsInternal(func, args, kwargs);

            result.Dispose();
        }
        finally
        {
            NativeMethods.Py_DecRef(func);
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
        _ax.Dispose();
    }
}
