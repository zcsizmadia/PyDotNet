using PyDotNet.Matplotlib.Tests.Infrastructure;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Matplotlib.Tests;

/// <summary>Zero-copy <see cref="ReadOnlyMemory{T}"/> and PyObject inputs (#209).</summary>
public sealed class ZeroCopyInputTests
{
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

    private static string Read(PyObject obj, string method)
    {
        using var fn = obj.GetAttr(method);
        using var values = fn.Call();
        using var tolist = values.GetAttr("tolist");
        using var list = tolist.Call();
        using var str = _interp!.Evaluate("str");
        using var text = str.Call(list);
        return text.As<string>();
    }

    private static PyObject First(Axes axes, string attribute)
    {
        using var items = axes.AsPyObject().GetAttr(attribute);
        return items[0];
    }

    [Test]
    public async Task Plot_FromMemory_DrawsTheValues()
    {
        using var fig = _plt!.Figure();
        double[] x = [1, 2, 3, 4];
        double[] y = [10, 20, 30, 40];

        fig.Axes.Plot(x.AsMemory(1, 3), y.AsMemory(1, 3), new LineOptions { Marker = "o" });

        using var line = First(fig.Axes, "lines");
        await Assert.That(Read(line, "get_xdata")).IsEqualTo("[2.0, 3.0, 4.0]");
        await Assert.That(Read(line, "get_ydata")).IsEqualTo("[20.0, 30.0, 40.0]");
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Scatter_FromMemory_SetsTheOffsets()
    {
        using var fig = _plt!.Figure();
        ReadOnlyMemory<double> x = new double[] { 1, 2 };
        ReadOnlyMemory<double> y = new double[] { 5, 6 };

        fig.Axes.Scatter(x, y, color: "red");

        using var points = First(fig.Axes, "collections");
        await Assert.That(Read(points, "get_offsets")).IsEqualTo("[[1.0, 5.0], [2.0, 6.0]]");
    }

    [Test]
    public async Task MismatchedLengths_Throw()
    {
        using var fig = _plt!.Figure();
        ReadOnlyMemory<double> three = new double[3];
        ReadOnlyMemory<double> two = new double[2];

        await Assert.That(() => fig.Axes.Plot(three, two)).Throws<ArgumentException>();
        await Assert.That(() => fig.Axes.Imshow(three, 2, 2)).Throws<ArgumentException>();
    }

    [Test]
    public async Task Imshow_FromMemory_IsRowMajor()
    {
        using var fig = _plt!.Figure();
        ReadOnlyMemory<double> data = new double[] { 1, 2, 3, 4, 5, 6 };

        using var image = fig.Axes.Imshow(data, rows: 2, cols: 3, new HeatmapOptions { ColorMap = "magma" });

        await Assert.That(Read(image.AsPyObject(), "get_array")).IsEqualTo("[[1.0, 2.0, 3.0], [4.0, 5.0, 6.0]]");
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Imshow_FromAPythonArray_UsesItAsIs()
    {
        using var fig = _plt!.Figure();
        using var array = _interp!.Evaluate("__import__('numpy').arange(6.0).reshape(3, 2)");

        using var image = fig.Axes.Imshow(array);

        await Assert.That(Read(image.AsPyObject(), "get_array")).IsEqualTo("[[0.0, 1.0], [2.0, 3.0], [4.0, 5.0]]");
    }

    [Test]
    public async Task Imshow_From2DArray_StillMatches()
    {
        using var fig = _plt!.Figure();
        var data = new double[,] { { 1, 2 }, { 3, 4 } };

        using var image = fig.Axes.Imshow(data, new HeatmapOptions());

        await Assert.That(Read(image.AsPyObject(), "get_array")).IsEqualTo("[[1.0, 2.0], [3.0, 4.0]]");
    }

    [Test]
    public async Task SubplotAxes_DisposedFirst_TheFigureStillRenders()
    {
        var (fig, axes) = _plt!.Subplots(1, 2, widthInches: 4, heightInches: 2);
        using (fig)
        {
            double[] x = [1, 2, 3];
            axes[0, 0].Plot(x.AsMemory(), x.AsMemory());
            using var twin = axes[0, 1].Twinx();
            twin.Plot(x.AsMemory(), x.AsMemory());
            foreach (var ax in axes)
            {
                ax.Dispose();
            }

            await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
        }
    }
}
