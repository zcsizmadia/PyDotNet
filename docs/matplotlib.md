# PyDotNet.Matplotlib

A typed Matplotlib plugin for [PyDotNet](https://github.com/zcsizmadia/PyDotNet) — render line, scatter, bar, histogram, image and other charts to PNG, SVG, or PDF byte arrays from any .NET thread using the headless **Agg** backend.

## Installation

```bash
dotnet add package PyDotNet.Matplotlib
```

Matplotlib must be installed in the active Python environment:

```bash
pip install matplotlib
```

## Quick start

```csharp
using PyDotNet.Matplotlib;
using PyDotNet.Runtime;

PyRuntime.Initialize(new PyRuntimeOptions { ReleaseGilAfterInit = true });

using var interp = PyRuntime.CreateInterpreter();
using var plt    = MatplotlibModule.Import(interp);

double[] x = [1, 2, 3, 4, 5];
double[] y = [2.1, 3.5, 2.8, 4.2, 3.9];

using var fig = plt.Figure(widthInches: 10, heightInches: 5);
fig.Axes.Plot(x, y, color: "steelblue", label: "Sensor A");
fig.Axes.SetTitle("Sensor readings");
fig.Axes.SetXLabel("Time (s)");
fig.Axes.SetYLabel("Value");
fig.Axes.Legend();
fig.Axes.Grid(true);

byte[] png = fig.SaveToPng(dpi: 150);
await File.WriteAllBytesAsync("chart.png", png);

PyRuntime.Shutdown();
```

## Headless rendering

`MatplotlibModule.Import` activates the `Agg` backend. The Agg backend renders entirely in-process to a memory buffer with no dependency on a display server or GUI toolkit. This makes it safe to use in web servers, background services, and containers.

Figures are created as `matplotlib.figure.Figure` objects, not through `pyplot`, as Matplotlib recommends for servers. Pyplot keeps a global registry of figures, and numbering new ones isn't thread-safe, so two requests creating figures at the same moment could be handed the same figure. Figures created here aren't in that registry: `plt.gcf()` and `plt.show()` don't see them.

The backend switch is idempotent: if `Agg` is already active it is a no-op.

## API reference

### `MatplotlibModule`

| Member | Description |
|--------|-------------|
| `static Import(PyInterpreter)` | Activates the `Agg` backend and returns a new module wrapper. |
| `Figure(widthInches, heightInches, dpi)` | Creates a new `Figure` with one `Axes` subplot. |
| `Subplots(rows, cols, widthInches, heightInches, dpi)` | Creates a `rows`×`cols` grid of subplots. Returns `(Figure, Axes[,])`. Dispose each `Axes` before disposing the `Figure`. |

### `Figure`

| Member | Description |
|--------|-------------|
| `Axes` | The figure's `Axes`; for `Subplots`, the top-left one (`axes[0, 0]`). |
| `SaveToPng(int dpi = 150)` | Renders to PNG and returns the raw bytes. |
| `SaveToSvg()` | Renders to SVG and returns the raw bytes. |
| `SaveToPdf()` | Renders to PDF and returns the raw bytes (72 dpi). |
| `SaveToBytes(string format, int dpi)` | Generic render: `"png"`, `"svg"`, `"pdf"`, etc. By default the save methods trim surrounding whitespace (`bbox_inches='tight'`), so a PNG is usually smaller than width × height × dpi pixels. |
| `SaveToBytes(string format, SaveOptions options)` | Render with `SaveOptions`: `Dpi`, `Transparent`, `FaceColor`, and `TightBoundingBox` (set `false` for exactly width × height × dpi pixels). |
| `SaveTo(Stream, format, options?)` / `SaveToAsync(...)` | Render and write to a stream, such as an HTTP response body. The stream is left open. |
| `SupTitle(string)` | A title over the whole figure (`fig.suptitle`). |
| `Colorbar(AxesImage, label?)` | A colour scale beside a heatmap (`fig.colorbar`). |
| `Colorbar(IColorMappable, label?)` | The same for a `QuadMesh` from `Pcolormesh` or a `ContourSet` from `Contour`. |
| `UseConstrainedLayout()` | Switches to the constrained layout engine, which keeps labels, titles and legends from overlapping on every render. |
| `Tight()` | Calls `tight_layout()` to prevent labels and titles from being clipped. |
| `AsPyObject()` | The underlying `matplotlib.figure.Figure`, for anything not wrapped. Don't dispose it. |
| `Call(method, args, kwargs?)` | Call any `Figure` method by name; dispose the returned object. |
| `Dispose()` | Releases the figure. |

### `Axes`

#### Plot types

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `Plot(x, y, color?, label?, lineStyle?)` | `ax.plot(x, y, ...)` | Line chart. |
| `Plot(x, y, LineOptions)` | `ax.plot(x, y, ...)` | Line chart with `Marker`, `MarkerSize`, `LineStyle`, `LineWidth`, `Color`, `Label` and `Alpha`. |
| `Plot(ReadOnlyMemory<double> x, y, LineOptions?)` / `Scatter(ReadOnlyMemory<double> x, y, ...)` | `ax.plot` / `ax.scatter` | [Zero-copy](#large-series) line and scatter charts. |
| `Plot(DateTime[] x, y, ...)` | `ax.plot(dates, y, ...)` | Line chart over dates. Values are plotted at their wall-clock time, whatever their `Kind`; convert to one time zone first. |
| `SetXDateFormat(format)` | `xaxis.set_major_formatter(DateFormatter(...))` | Date labels, as a `strftime` format such as `%Y-%m-%d`. |
| `Scatter(x, y, color?, label?)` | `ax.scatter(x, y, ...)` | Scatter chart. |
| `Bar(categories, values, color?, label?)` | `ax.bar(cats, vals, ...)` | Bar chart with string category labels. |
| `Bar(categories, values, BarOptions)` | `ax.bar(cats, vals, bottom=..., ...)` | Bar chart with `Bottom` (to stack on another series), `Width`, `Color` and `Label`. |
| `Barh(categories, values, color?, label?)` | `ax.barh(cats, vals, ...)` | Horizontal bar chart, categories on the Y axis. |
| `AxHLine(y, color?, lineStyle?, label?)` / `AxVLine(x, ...)` | `ax.axhline(...)` / `ax.axvline(...)` | A horizontal or vertical reference line across the axes. |
| `Hist(values, bins, color?, label?)` | `ax.hist(vals, bins=...)` | Histogram. |
| `FillBetween(x, y1, y2, alpha?, color?, label?)` | `ax.fill_between(...)` | Shaded area between two curves. |
| `ErrorBar(x, y, yErr, fmt?, color?, label?)` | `ax.errorbar(...)` | Points with symmetric error bars. |
| `ErrorBar(x, y, ErrorBarOptions)` | `ax.errorbar(...)` | Error bars with `YErr` and/or `XErr`, `Format`, `CapSize`, `Color` and `Label`. |
| `Stackplot(x, series, labels?)` | `ax.stackplot(...)` | Stacked area chart, one layer per series. |
| `Violinplot(data, labels?, showMedians?)` | `ax.violinplot(...)` | One violin per array, at X positions 1, 2, …. |
| `Imshow(data, colorMap?, aspect?)` | `ax.imshow(...)` | 2-D array as image / heatmap (`double[,]`). |
| `Imshow(data, HeatmapOptions)` | `ax.imshow(...)` | Heatmap with `ColorMap`, `Aspect`, `VMin`/`VMax`, `Interpolation` and `Origin`; returns the `AxesImage` for `Figure.Colorbar`. |
| `Imshow(ReadOnlyMemory<double> data, rows, cols, HeatmapOptions?)` | `ax.imshow(...)` | Zero-copy heatmap from row-major memory. |
| `Imshow(PyObject array, HeatmapOptions?)` | `ax.imshow(array)` | Heatmap from any 2-D array-like, such as `NdArray.AsPyObject()`, passed as is. |
| `Pcolormesh(z, colorMap?, vMin?, vMax?)` / `Pcolormesh(x, y, z, ...)` | `ax.pcolormesh(..., shading="auto")` | Coloured cells, row 0 at the bottom; `x`/`y` are cell centres or edges. Returns a `QuadMesh` for `Colorbar`. |
| `Contour(z, ContourOptions?)` / `Contour(x, y, z, ContourOptions?)` | `ax.contour` / `ax.contourf` | Contour lines, or filled bands with `Filled = true`; `Levels` (a count) or `LevelValues`, `ColorMap` or one `Color`. Returns a `ContourSet` with `Levels` and `Label()`. |
| `BoxPlot(data, labels)` | `ax.boxplot(...)` | Box-and-whisker plot. |
| `Pie(values, labels, autopct?)` | `ax.pie(...)` | Pie chart with optional percentage labels. |
| `VLines(x, yMin, yMax, color?, lineWidth?)` | `ax.vlines(...)` | Vertical lines at each x position. |

#### Decorations

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `SetTitle(string)` | `ax.set_title(...)` | Figure title. |
| `SetXLabel(string)` | `ax.set_xlabel(...)` | X-axis label. |
| `SetYLabel(string)` | `ax.set_ylabel(...)` | Y-axis label. |
| `Legend()` | `ax.legend()` | Show legend for labelled series. |
| `Legend(string location)` | `ax.legend(loc=...)` | Legend at `"upper left"`, `"lower right"`, `"best"`, … |
| `SetXTicks(positions, labels?, rotation?)` / `SetYTicks(...)` | `ax.set_xticks(...)`, `set_xticklabels(...)` | Tick positions and labels, rotated by `rotation` degrees. |
| `RotateXTickLabels(degrees)` | `ax.tick_params(axis='x', labelrotation=...)` | Rotate the existing X labels, such as long category names. |
| `AsPyObject()` | — | The underlying `matplotlib.axes.Axes`, for anything not wrapped. Don't dispose it. |
| `Call(method, args, kwargs?)` | `ax.<method>(...)` | Call any `Axes` method by name; dispose the returned object. |
| `Grid(bool visible = true)` | `ax.grid(...)` | Toggle background grid. |
| `SetXLim(double min, double max)` | `ax.set_xlim(...)` | X-axis display range. |
| `SetYLim(double min, double max)` | `ax.set_ylim(...)` | Y-axis display range. |
| `SetXScale(string scale)` | `ax.set_xscale(...)` | Axis scale: `"linear"`, `"log"`, `"symlog"` or `"logit"`. |
| `SetYScale(string scale)` | `ax.set_yscale(...)` | Axis scale: `"linear"`, `"log"`, `"symlog"` or `"logit"`. |
| `Annotate(string text, double x, double y)` | `ax.annotate(...)` | Add a text annotation at `(x, y)`. |
| `Twinx()` | `ax.twinx()` | Create a second `Axes` sharing the x-axis (right y-axis). |

## Examples

### Line chart with two series

```csharp
using var fig = plt.Figure();
fig.Axes.Plot(x, y1, color: "steelblue",  label: "Series A", lineStyle: "-");
fig.Axes.Plot(x, y2, color: "tomato",     label: "Series B", lineStyle: "--");
fig.Axes.SetTitle("Comparison");
fig.Axes.Legend();
fig.Axes.Grid(true);

byte[] png = fig.SaveToPng(dpi: 150);
```

### Scatter chart

```csharp
using var fig = plt.Figure();
fig.Axes.Scatter(xs, ys, color: "mediumseagreen", label: "Points");
fig.Axes.SetTitle("Scatter");
fig.Axes.Legend();
byte[] png = fig.SaveToPng();
```

### Bar chart

```csharp
string[] products = ["Apples", "Bananas", "Cherries"];
double[] sales    = [120, 85, 200];

using var fig = plt.Figure(widthInches: 8, heightInches: 5);
fig.Axes.Bar(products, sales, color: "coral");
fig.Axes.SetTitle("Fruit sales Q1");
fig.Axes.SetYLabel("Units");
byte[] png = fig.SaveToPng();
```

Stacked, with rotated labels:

```csharp
double[] online = [40, 30, 90];
fig.Axes.Bar(products, sales, new BarOptions { Label = "Store" });
fig.Axes.Bar(products, online, new BarOptions { Bottom = sales, Label = "Online" });
fig.Axes.RotateXTickLabels(30);
fig.Axes.Legend();
```

### Histogram

```csharp
using var fig = plt.Figure();
fig.Axes.Hist(data, bins: 30, color: "slateblue");
fig.Axes.SetTitle("Distribution");
byte[] png = fig.SaveToPng();
```

### SVG / PDF export

```csharp
byte[] svg = fig.SaveToSvg();
byte[] pdf = fig.SaveToPdf();
byte[] raw = fig.SaveToBytes("pdf", dpi: 300);
```

### Writing to a stream

```csharp
// ASP.NET Core: render straight into the response, transparent, at an exact size.
app.MapGet("/chart.png", async (HttpContext http) =>
{
    using var fig = plt.Figure(widthInches: 6, heightInches: 4, dpi: 100);
    fig.Axes.Plot(x, y);
    fig.SupTitle("Requests per minute");
    http.Response.ContentType = "image/png";
    await fig.SaveToAsync(http.Response.Body, "png",
        new SaveOptions { Dpi = 100, Transparent = true, TightBoundingBox = false }); // 600 × 400
});
```

### 2-D heatmap

```csharp
double[,] matrix = new double[8, 8];
for (int r = 0; r < 8; r++)
    for (int c = 0; c < 8; c++)
        matrix[r, c] = Math.Sin(r * 0.5) * Math.Cos(c * 0.5);

using var fig = plt.Figure(widthInches: 6, heightInches: 5);
using var image = fig.Axes.Imshow(matrix, new HeatmapOptions
{
    ColorMap = "plasma",
    VMin = -1, VMax = 1,          // the same scale across several heatmaps
    Interpolation = "nearest",
    Origin = "lower",             // row 0 at the bottom
});
fig.Colorbar(image, label: "sin × cos");
fig.Axes.SetTitle("Heatmap");
byte[] png = fig.SaveToPng();
```

### Time series

```csharp
DateTime[] days = Enumerable.Range(0, 30).Select(i => new DateTime(2026, 1, 1).AddDays(i)).ToArray();
double[] orders = days.Select(d => (double)(d.Day % 7 + 3)).ToArray();

using var fig = plt.Figure();
fig.Axes.Plot(days, orders, label: "orders");
fig.Axes.SetXDateFormat("%b %d");
byte[] png = fig.SaveToPng();
```

### Subplots grid

```csharp
var (fig, axes) = plt.Subplots(rows: 2, cols: 2, widthInches: 12, heightInches: 8);

axes[0, 0].Plot(x, y1, color: "steelblue",  label: "Series A");
axes[0, 1].Scatter(x, y2, color: "tomato",   label: "Series B");
axes[1, 0].Bar(categories, values, color: "coral");
axes[1, 1].Hist(data, bins: 20, color: "slateblue");

fig.Tight();   // prevent label clipping
byte[] png = fig.SaveToPng(dpi: 150);

// Dispose axes before the figure
foreach (var ax in axes) ax.Dispose();
fig.Dispose();
```

### Twin axes (dual y-axis)

```csharp
using var fig = plt.Figure(widthInches: 10, heightInches: 5);
fig.Axes.Plot(x, temperature, color: "tomato", label: "Temp (°C)");
fig.Axes.SetYLabel("Temperature (°C)");

using var ax2 = fig.Axes.Twinx();
ax2.Plot(x, humidity, color: "steelblue", label: "Humidity (%)");
ax2.SetYLabel("Humidity (%)");

fig.Axes.SetTitle("Weather");
byte[] png = fig.SaveToPng();
```

### Log scale

```csharp
using var fig = plt.Figure();
fig.Axes.Plot(x, exponentialData, color: "darkorange");
fig.Axes.SetYScale("log");
fig.Axes.SetTitle("Exponential growth (log scale)");
byte[] png = fig.SaveToPng();
```

## Large series

The `double[]` overloads convert each value into a Python float in a list. For large series,
pass `ReadOnlyMemory<double>` instead: the memory is pinned and handed to Matplotlib as a
NumPy view, with no per-value conversion.

```csharp
double[] samples = LoadSamples();          // a million points
double[] times   = LoadTimes();
fig.Axes.Plot(times.AsMemory(), samples.AsMemory(), new LineOptions { LineWidth = 0.5 });
```

The memory stays pinned until the `Figure` is disposed, even if its `Axes` are disposed
first, so don't change it before then. A `double[,]` passed to `Imshow` is copied once into a
flat array and then handed over the same way.

## Python API coverage

~45 operations across `MatplotlibModule`, `Figure`, and `Axes`.

**Notable gaps:** zero-copy input (series are copied into Python lists), `pcolormesh`, 3-D plots (`Axes3D`), animation, contour plots, custom tick formatters, and interactive backends.

## Supported frameworks

`net10.0` · `net11.0`
