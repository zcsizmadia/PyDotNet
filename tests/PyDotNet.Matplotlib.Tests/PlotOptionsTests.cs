using PyDotNet.Matplotlib.Tests.Infrastructure;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Matplotlib.Tests;

/// <summary>Plot options, stacked bars, stackplot, violinplot, ticks and Call (#210).</summary>
public sealed class PlotOptionsTests
{
    private static readonly double[] X = [1, 2, 3];
    private static readonly double[] Y = [2, 4, 3];
    private static readonly double[] Err = [0.1, 0.2, 0.3];
    private static readonly string[] Categories = ["a", "b", "c"];
    private static readonly double[] Lower = [1, 2, 3];
    private static readonly double[] Upper = [4, 5, 6];
    private static readonly double[][] Layers = [[1, 2, 3], [3, 2, 1]];
    private static readonly string[] LayerLabels = ["first", "second"];
    private static readonly double[][] Samples = [[1, 2, 2, 3, 4], [5, 6, 6, 7, 9]];
    private static readonly string[] SampleLabels = ["before", "after"];
    private static readonly double[] TickPositions = [1, 2, 3];
    private static readonly string[] TickLabels = ["one", "two", "three"];

    private static PyInterpreter? _interp;
    private static MatplotlibModule? _plt;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
        _plt = MatplotlibModule.Import(_interp);
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _plt?.Dispose();
        _plt = null;
        _interp?.Dispose();
        _interp = null;
    }

    private static T Get<T>(PyObject obj, string method)
    {
        using var fn = obj.GetAttr(method);
        using var result = fn.Call();
        return result.As<T>();
    }

    private static PyObject Item(Axes axes, string attribute, long index)
    {
        using var items = axes.AsPyObject().GetAttr(attribute);
        return items[index];
    }

    private static long Count(Axes axes, string attribute)
    {
        using var items = axes.AsPyObject().GetAttr(attribute);
        return items.Length;
    }

    [Test]
    public async Task Plot_WithLineOptions_SetsMarkerSizeStyleAndWidth()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X, Y, new LineOptions { Marker = "o", MarkerSize = 9, LineStyle = "--", LineWidth = 3, Color = "red", Label = "series", Alpha = 0.5 });

        using var line = Item(fig.Axes, "lines", 0);
        await Assert.That(Get<string>(line, "get_marker")).IsEqualTo("o");
        await Assert.That(Get<double>(line, "get_markersize")).IsEqualTo(9d);
        await Assert.That(Get<string>(line, "get_linestyle")).IsEqualTo("--");
        await Assert.That(Get<double>(line, "get_linewidth")).IsEqualTo(3d);
        await Assert.That(Get<string>(line, "get_label")).IsEqualTo("series");
        await Assert.That(Get<double>(line, "get_alpha")).IsEqualTo(0.5);
    }

    [Test]
    public async Task Bar_WithBottom_StacksOnTheFirstSeries()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Bar(Categories, Lower, new BarOptions { Label = "base" });
        fig.Axes.Bar(Categories, Upper, new BarOptions { Bottom = Lower, Width = 0.5, Color = "orange", Label = "top" });

        using var topFirst = Item(fig.Axes, "patches", 3);
        await Assert.That(Count(fig.Axes, "patches")).IsEqualTo(6L);
        await Assert.That(Get<double>(topFirst, "get_y")).IsEqualTo(1d);
        await Assert.That(Get<double>(topFirst, "get_height")).IsEqualTo(4d);
        await Assert.That(Get<double>(topFirst, "get_width")).IsEqualTo(0.5);
    }

    [Test]
    public async Task ErrorBar_WithXErrAndYErr_DrawsBothBarSets()
    {
        using var fig = _plt!.Figure();
        fig.Axes.ErrorBar(X, Y, new ErrorBarOptions { XErr = Err, YErr = Err, CapSize = 3, Format = "s", Label = "measured" });

        // An errorbar container holds the data line, the caps, and one LineCollection per error direction.
        using var containers = fig.Axes.AsPyObject().GetAttr("containers");
        using var container = containers[0];
        using var barLines = container[2];
        await Assert.That(barLines.Length).IsEqualTo(2L);
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Stackplot_DrawsOneLayerPerSeries()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Stackplot(X, Layers, LayerLabels);

        await Assert.That(Count(fig.Axes, "collections")).IsEqualTo(2L);
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Violinplot_LabelsEachViolin()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Violinplot(Samples, SampleLabels);

        using var axes = fig.Axes.AsPyObject();
        using var labels = axes.GetAttr("get_xticklabels").Call();
        using var first = labels[0];
        await Assert.That(labels.Length).IsEqualTo(2L);
        await Assert.That(Get<string>(first, "get_text")).IsEqualTo("before");
    }

    [Test]
    public async Task SetXTicks_LabelsAndRotates()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X, Y);
        fig.Axes.SetXTicks(TickPositions, TickLabels, rotation: 45);

        using var axes = fig.Axes.AsPyObject();
        using var labels = axes.GetAttr("get_xticklabels").Call();
        using var last = labels[2];
        await Assert.That(Get<string>(last, "get_text")).IsEqualTo("three");
        await Assert.That(Get<double>(last, "get_rotation")).IsEqualTo(45d);
    }

    [Test]
    public async Task Call_ReachesMethodsTheWrapperDoesNotCover()
    {
        using var fig = _plt!.Figure();
        using var _ = fig.Axes.Call("set_xlim", [0.0, 10.0]);
        using var __ = fig.Call("set_size_inches", [4.0, 2.0]);

        using var limits = fig.Axes.Call("get_xlim", []);
        using var upper = limits[1];
        using var size = fig.Call("get_size_inches", []);
        using var width = size[0];
        await Assert.That(upper.As<double>()).IsEqualTo(10d);
        await Assert.That(width.As<double>()).IsEqualTo(4d);
    }
}
