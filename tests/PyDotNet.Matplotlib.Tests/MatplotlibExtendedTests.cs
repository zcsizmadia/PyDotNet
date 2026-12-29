using PyDotNet.Matplotlib.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.Matplotlib.Tests;

/// <summary>
/// Extended integration tests for the new <see cref="Axes"/> and <see cref="Figure"/> methods:
/// FillBetween, ErrorBar, Imshow, BoxPlot, Pie, VLines, SetXScale, SetYScale, Annotate, Twinx,
/// Figure.Tight, Figure.SaveToPdf, and MatplotlibModule.Subplots.
/// </summary>
[NotInParallel]
public sealed class MatplotlibExtendedTests
{
    // ── Test data ─────────────────────────────────────────────────────────

    private static readonly double[] X5   = [1.0, 2.0, 3.0, 4.0, 5.0];
    private static readonly double[] Y5   = [1.0, 4.0, 9.0, 16.0, 25.0];
    private static readonly double[] Err5 = [0.1, 0.2, 0.3, 0.2, 0.1];
    private static readonly double[] Lower5 = [0.8, 3.5, 8.0, 15.0, 24.0];
    private static readonly double[] Upper5 = [1.2, 4.5, 10.0, 17.0, 26.0];
    private static readonly double[,] Heatmap4x4 = new double[4, 4] {
        { 1, 2, 3, 4 }, { 5, 6, 7, 8 }, { 9, 10, 11, 12 }, { 13, 14, 15, 16 }
    };
    private static readonly double[]   PieVals  = [40.0, 30.0, 20.0, 10.0];
    private static readonly string[]   PieCats  = ["A", "B", "C", "D"];
    private static readonly double[][] BoxData  = [new[] { 1.0, 2.0, 3.0 }, new[] { 4.0, 5.0, 6.0 }];
    private static readonly string[]   BoxLabels = ["Group1", "Group2"];
    private static readonly double[]   VX       = [1.0, 3.0, 5.0];

    // ── Infrastructure ────────────────────────────────────────────────────

    private static PyInterpreter?    _interp;
    private static MatplotlibModule? _plt;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
        _plt    = MatplotlibModule.Import(_interp);
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _plt?.Dispose();
        _plt    = null;
        _interp?.Dispose();
        _interp = null;
    }

    // ── FillBetween ───────────────────────────────────────────────────────

    [Test]
    public async Task FillBetween_ValidData_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.FillBetween(X5, Lower5, Upper5, alpha: 0.3, color: "blue", label: "band");
        await Assert.That(fig).IsNotNull();
    }

    // ── ErrorBar ──────────────────────────────────────────────────────────

    [Test]
    public async Task ErrorBar_ValidData_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.ErrorBar(X5, Y5, Err5, fmt: "o", color: "red", label: "data");
        await Assert.That(fig).IsNotNull();
    }

    // ── Imshow ────────────────────────────────────────────────────────────

    [Test]
    public async Task Imshow_4x4Heatmap_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Imshow(Heatmap4x4, colorMap: "hot", aspect: "auto");
        await Assert.That(fig).IsNotNull();
    }

    // ── BoxPlot ───────────────────────────────────────────────────────────

    [Test]
    public async Task BoxPlot_TwoGroups_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.BoxPlot(BoxData, BoxLabels);
        await Assert.That(fig).IsNotNull();
    }

    // ── Pie ───────────────────────────────────────────────────────────────

    [Test]
    public async Task Pie_FourSlices_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Pie(PieVals, PieCats);
        await Assert.That(fig).IsNotNull();
    }

    // ── VLines ────────────────────────────────────────────────────────────

    [Test]
    public async Task VLines_ValidPositions_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.VLines(VX, 0.0, 1.0, color: "green", lineWidth: 2.0);
        await Assert.That(fig).IsNotNull();
    }

    // ── SetXScale / SetYScale ─────────────────────────────────────────────

    [Test]
    public async Task SetXScale_Log_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        fig.Axes.SetXScale("log");
        await Assert.That(fig).IsNotNull();
    }

    [Test]
    public async Task SetYScale_Log_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        fig.Axes.SetYScale("log");
        await Assert.That(fig).IsNotNull();
    }

    // ── Annotate ─────────────────────────────────────────────────────────

    [Test]
    public async Task Annotate_ValidCoords_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        fig.Axes.Annotate("Peak", 5.0, 25.0);
        await Assert.That(fig).IsNotNull();
    }

    // ── Twinx ────────────────────────────────────────────────────────────

    [Test]
    public async Task Twinx_ReturnsNewAxes()
    {
        using var fig  = _plt!.Figure();
        using var twin = fig.Axes.Twinx();

        await Assert.That(twin).IsNotNull();
        twin.Plot(X5, Y5, color: "red");
    }

    // ── Figure.Tight ─────────────────────────────────────────────────────

    [Test]
    public async Task Tight_DoesNotThrow()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        fig.Tight();
        await Assert.That(fig).IsNotNull();
    }

    // ── Figure.SaveToPdf ─────────────────────────────────────────────────

    [Test]
    public async Task SaveToPdf_ReturnsPdfBytes()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        var bytes = fig.SaveToPdf();

        await Assert.That(bytes).IsNotNull();
        await Assert.That(bytes.Length).IsGreaterThan(0);
        // PDF magic number: %PDF
        await Assert.That(bytes[0]).IsEqualTo((byte)0x25); // '%'
        await Assert.That(bytes[1]).IsEqualTo((byte)0x50); // 'P'
        await Assert.That(bytes[2]).IsEqualTo((byte)0x44); // 'D'
        await Assert.That(bytes[3]).IsEqualTo((byte)0x46); // 'F'
    }

    // ── Subplots ─────────────────────────────────────────────────────────

    [Test]
    public async Task Subplots_2x2_ReturnsFourAxes()
    {
        var (fig, axes) = _plt!.Subplots(2, 2);
        using (fig)
        {
            await Assert.That(axes.GetLength(0)).IsEqualTo(2);
            await Assert.That(axes.GetLength(1)).IsEqualTo(2);

            foreach (var ax in axes)
            {
                ax.Plot(X5, Y5);
            }

            // Dispose grid axes before Figure
            foreach (var ax in axes) { ax.Dispose(); }
        }
    }

    [Test]
    public async Task Subplots_1x3_ReturnsThreeAxes()
    {
        var (fig, axes) = _plt!.Subplots(1, 3);
        using (fig)
        {
            await Assert.That(axes.GetLength(0)).IsEqualTo(1);
            await Assert.That(axes.GetLength(1)).IsEqualTo(3);

            foreach (var ax in axes) { ax.Dispose(); }
        }
    }

    [Test]
    public async Task Subplots_CanSaveToPng()
    {
        var (fig, axes) = _plt!.Subplots(2, 2);
        using (fig)
        {
            axes[0, 0].Plot(X5, Y5, label: "top-left");
            axes[0, 1].Scatter(X5, Y5, color: "red", label: "top-right");
            axes[1, 0].Bar(PieCats, PieVals, color: "green");
            axes[1, 1].Hist(Y5, bins: 5);

            fig.Tight();
            var bytes = fig.SaveToPng();
            await Assert.That(bytes.Length).IsGreaterThan(0);

            foreach (var ax in axes) { ax.Dispose(); }
        }
    }

    // ── Save options and stream output (#210) ─────────────────────────────

    private static (int Width, int Height) PngSize(byte[] png) =>
        (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
         System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));

    [Test]
    public async Task SaveToBytes_WithoutTightBoundingBox_IsExactlyFigureSizeTimesDpi()
    {
        using var fig = _plt!.Figure(widthInches: 4, heightInches: 3, dpi: 100);
        fig.Axes.Plot(X5, Y5);

        var exact = fig.SaveToBytes("png", new SaveOptions { Dpi = 50, TightBoundingBox = false });
        var trimmed = fig.SaveToBytes("png", new SaveOptions { Dpi = 50 });

        await Assert.That(PngSize(exact)).IsEqualTo((200, 150));
        await Assert.That(PngSize(trimmed).Width).IsLessThan(200);
    }

    [Test]
    public async Task SaveToBytes_TransparentAndFaceColor_ChangeTheImage()
    {
        using var fig = _plt!.Figure(widthInches: 2, heightInches: 2);
        fig.Axes.Plot(X5, Y5);

        var plain = fig.SaveToBytes("png", new SaveOptions { Dpi = 40 });
        var transparent = fig.SaveToBytes("png", new SaveOptions { Dpi = 40, Transparent = true });
        var black = fig.SaveToBytes("png", new SaveOptions { Dpi = 40, FaceColor = "black" });

        await Assert.That(transparent.AsSpan().SequenceEqual(plain)).IsFalse();
        await Assert.That(black.AsSpan().SequenceEqual(plain)).IsFalse();
    }

    [Test]
    public async Task SaveTo_WritesToTheStream_AndLeavesItOpen()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        using var stream = new MemoryStream();

        fig.SaveTo(stream, "svg");
        await fig.SaveToAsync(stream, "png", new SaveOptions { Dpi = 30 });

        // Still writable, and holds the SVG followed by the PNG.
        stream.WriteByte(0);
        var text = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        await Assert.That(text).Contains("<svg");
        await Assert.That(text).Contains("PNG");
    }

    // ── Figure title, layout, escape hatch (#210) ─────────────────────────

    [Test]
    public async Task SupTitle_SetsTheFigureTitle()
    {
        using var fig = _plt!.Figure();
        fig.SupTitle("Quarterly revenue");

        using var getSupTitle = fig.AsPyObject().GetAttr("get_suptitle");
        using var title = getSupTitle.Call();
        await Assert.That(title.As<string>()).IsEqualTo("Quarterly revenue");
    }

    [Test]
    public async Task UseConstrainedLayout_SetsTheLayoutEngine()
    {
        using var fig = _plt!.Figure();
        fig.UseConstrainedLayout();

        using var getEngine = fig.AsPyObject().GetAttr("get_layout_engine");
        using var engine = getEngine.Call();
        using var type = engine.GetAttr("__class__");
        using var name = type.GetAttr("__name__");
        await Assert.That(name.As<string>()).IsEqualTo("ConstrainedLayoutEngine");
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    // ── Barh, reference lines, legend location (#210) ─────────────────────

    private static long Count(Axes axes, string attribute)
    {
        using var items = axes.AsPyObject().GetAttr(attribute);
        return items.Length;
    }

    [Test]
    public async Task Barh_DrawsOneBarPerCategory()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Barh(PieCats, PieVals, color: "teal", label: "share");

        await Assert.That(Count(fig.Axes, "patches")).IsEqualTo(4L);
    }

    [Test]
    public async Task AxHLineAndAxVLine_AddReferenceLines()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5);
        fig.Axes.AxHLine(10, color: "red", lineStyle: "--", label: "threshold");
        fig.Axes.AxVLine(3);

        await Assert.That(Count(fig.Axes, "lines")).IsEqualTo(3L);
    }

    [Test]
    public async Task Legend_AtALocation_IsPlacedThere()
    {
        using var fig = _plt!.Figure();
        fig.Axes.Plot(X5, Y5, label: "squares");
        fig.Axes.Legend("upper left");

        using var getLegend = fig.Axes.AsPyObject().GetAttr("get_legend");
        using var legend = getLegend.Call();
        using var loc = legend.GetAttr("_loc");
        await Assert.That(loc.As<int>()).IsEqualTo(2); // matplotlib's code for "upper left"
    }

    // ── Heatmap options, colorbar, dates (#209) ───────────────────────────

    [Test]
    public async Task Imshow_WithOptions_ReturnsTheImage_WithScaleAndOrigin()
    {
        using var fig = _plt!.Figure();
        using var image = fig.Axes.Imshow(Heatmap4x4, new HeatmapOptions
        {
            ColorMap = "coolwarm",
            VMin = 0,
            VMax = 20,
            Interpolation = "nearest",
            Origin = "lower",
        });

        using var getClim = image.AsPyObject().GetAttr("get_clim");
        using var clim = getClim.Call();
        using var low = clim[0];
        using var high = clim[1];
        using var origin = image.AsPyObject().GetAttr("origin");
        using var cmap = image.AsPyObject().GetAttr("cmap");
        using var cmapName = cmap.GetAttr("name");

        await Assert.That(low.As<double>()).IsEqualTo(0d);
        await Assert.That(high.As<double>()).IsEqualTo(20d);
        await Assert.That(origin.As<string>()).IsEqualTo("lower");
        await Assert.That(cmapName.As<string>()).IsEqualTo("coolwarm");
    }

    [Test]
    public async Task Colorbar_AddsAnAxes_WithTheLabel()
    {
        using var fig = _plt!.Figure();
        using var image = fig.Axes.Imshow(Heatmap4x4, new HeatmapOptions());

        fig.Colorbar(image, label: "temperature");

        using var axes = fig.AsPyObject().GetAttr("axes");
        await Assert.That(axes.Length).IsEqualTo(2L);
        using var bar = axes[1];
        using var getYLabel = bar.GetAttr("get_ylabel");
        using var ylabel = getYLabel.Call();
        await Assert.That(ylabel.As<string>()).IsEqualTo("temperature");
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }

    [Test]
    public async Task Plot_WithDates_UsesADateAxis_AndTheFormat()
    {
        using var fig = _plt!.Figure();
        DateTime[] days =
        [
            new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            new(2026, 1, 2),
            new(2026, 1, 3, 12, 0, 0, DateTimeKind.Local),
        ];

        fig.Axes.Plot(days, [1.0, 3.0, 2.0], label: "orders");
        fig.Axes.SetXDateFormat("%Y-%m-%d");

        using var lines = fig.Axes.AsPyObject().GetAttr("lines");
        using var line = lines[0];
        using var getXData = line.GetAttr("get_xdata");
        using var xdata = getXData.Call();
        using var first = xdata[0];
        using var iso = first.GetAttr("isoformat");
        using var firstText = iso.Call();

        using var xaxis = fig.Axes.AsPyObject().GetAttr("xaxis");
        using var getFormatter = xaxis.GetAttr("get_major_formatter");
        using var formatter = getFormatter.Call();
        using var fmt = formatter.GetAttr("fmt");

        // Wall-clock values, whatever the Kind.
        await Assert.That(firstText.As<string>()).IsEqualTo("2026-01-01T00:00:00");
        await Assert.That(fmt.As<string>()).IsEqualTo("%Y-%m-%d");
        await Assert.That(fig.SaveToPng(dpi: 30).Length).IsGreaterThan(0);
    }
}
