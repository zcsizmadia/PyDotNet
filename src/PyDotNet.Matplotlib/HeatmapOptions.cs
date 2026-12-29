namespace PyDotNet.Matplotlib;

/// <summary>
/// Options for <see cref="Axes.Imshow(double[,], HeatmapOptions)"/>, passed to
/// <c>ax.imshow</c>.
/// </summary>
public sealed class HeatmapOptions
{
    /// <summary>The colour map (<c>cmap</c>), such as <c>viridis</c> or <c>coolwarm</c>. Defaults to <c>viridis</c>.</summary>
    public string ColorMap { get; init; } = "viridis";

    /// <summary>
    /// The aspect ratio (<c>aspect</c>): <c>auto</c> fills the axes, <c>equal</c> keeps cells
    /// square. Defaults to <c>auto</c>.
    /// </summary>
    public string Aspect { get; init; } = "auto";

    /// <summary>
    /// The value mapped to the bottom of the colour map (<c>vmin</c>). <see langword="null"/>
    /// uses the data's minimum. Set it with <see cref="VMax"/> to compare heatmaps on one scale.
    /// </summary>
    public double? VMin { get; init; }

    /// <summary>The value mapped to the top of the colour map (<c>vmax</c>). <see langword="null"/> uses the data's maximum.</summary>
    public double? VMax { get; init; }

    /// <summary>
    /// How cells are drawn when scaled (<c>interpolation</c>), such as <c>nearest</c> for
    /// sharp cells or <c>bilinear</c> for smooth. <see langword="null"/> uses Matplotlib's default.
    /// </summary>
    public string? Interpolation { get; init; }

    /// <summary>
    /// Where row 0 goes (<c>origin</c>): <c>upper</c>, the default, or <c>lower</c>, which puts
    /// it at the bottom as on a chart.
    /// </summary>
    public string? Origin { get; init; }
}
