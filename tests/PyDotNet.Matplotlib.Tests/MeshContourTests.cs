using PyDotNet.Matplotlib.Tests.Infrastructure;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Matplotlib.Tests;

/// <summary>Pcolormesh, Contour and colour bars for them (#209).</summary>
public sealed class MeshContourTests
{
    // z[r, c] = r * 3 + c
    private static readonly double[,] Z = { { 0, 1, 2 }, { 3, 4, 5 } };
    private static readonly double[] Columns = [10, 20, 30];
    private static readonly double[] Rows = [100, 200];
    private static readonly double[] Edges = [0, 1, 2, 3];
    private static readonly double[] RowEdges = [0, 1, 2];
    private static readonly double[] ExactLevels = [1, 2.5, 4];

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

    private static string Text(PyObject obj, string method)
    {
        using var fn = obj.GetAttr(method);
        using var values = fn.Call();
        using var tolist = values.GetAttr("tolist");
        using var list = tolist.Call();
        using var str = _interp!.Evaluate("str");
        using var text = str.Call(list);
        return text.As<string>();
    }

    private static long AxesCount(Figure fig)
    {
        using var axes = fig.AsPyObject().GetAttr("axes");
        return axes.Length;
    }

    [Test]
    public async Task Pcolormesh_DrawsOneCellPerValue_WithTheScale()
    {
        using var fig = _plt!.Figure();
        using var mesh = fig.Axes.Pcolormesh(Z, "plasma", vMin: 0, vMax: 10);

        using var clim = mesh.AsPyObject().GetAttr("get_clim").Call();
        using var hi = clim[1];
        await Assert.That(Text(mesh.AsPyObject(), "get_array")).IsEqualTo("[[0.0, 1.0, 2.0], [3.0, 4.0, 5.0]]");
        await Assert.That(hi.As<double>()).IsEqualTo(10d);
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Pcolormesh_WithCentresOrEdges_SetsTheAxisRange()
    {
        using var centred = _plt!.Figure();
        using var byCentre = centred.Axes.Pcolormesh(Columns, Rows, Z);
        using var edged = _plt.Figure();
        using var byEdge = edged.Axes.Pcolormesh(Edges, RowEdges, Z);

        using var centreLim = centred.Axes.Call("get_xlim", []);
        using var edgeLim = edged.Axes.Call("get_xlim", []);
        using var centreLow = centreLim[0];
        using var edgeHigh = edgeLim[1];

        await Assert.That(centreLow.As<double>()).IsEqualTo(5d);   // half a cell left of the first centre
        await Assert.That(edgeHigh.As<double>()).IsEqualTo(3d);
    }

    [Test]
    public async Task Contour_LinesWithExactLevels_AndLabels()
    {
        using var fig = _plt!.Figure();
        using var lines = fig.Axes.Contour(Z, new ContourOptions { LevelValues = ExactLevels, Color = "black" });
        lines.Label(fontSize: 8, format: "%.1f");

        using var labels = lines.AsPyObject().GetAttr("labelTexts");
        await Assert.That(lines.Levels).IsEquivalentTo(ExactLevels);
        await Assert.That(labels.Length).IsGreaterThan(0L);
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Contour_FilledAtCoordinates_WithALevelCount()
    {
        using var fig = _plt!.Figure();
        using var bands = fig.Axes.Contour(Columns, Rows, Z, new ContourOptions { Filled = true, Levels = 4, ColorMap = "viridis" });

        using var filled = bands.AsPyObject().GetAttr("filled");
        await Assert.That(filled.As<bool>()).IsTrue();
        await Assert.That(bands.Levels.Length).IsGreaterThanOrEqualTo(2);
    }

    [Test]
    public async Task Colorbar_AcceptsMeshAndContours()
    {
        using var fig = _plt!.Figure();
        using var mesh = fig.Axes.Pcolormesh(Z);
        using var bands = fig.Axes.Contour(Z, new ContourOptions { Filled = true });

        fig.Colorbar(mesh, label: "value");
        fig.Colorbar(bands);

        await Assert.That(AxesCount(fig)).IsEqualTo(3L);
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }
}
