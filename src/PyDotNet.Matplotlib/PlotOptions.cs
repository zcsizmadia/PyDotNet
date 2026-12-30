namespace PyDotNet.Matplotlib;

/// <summary>Options for <see cref="Axes.Plot(double[], double[], LineOptions)"/>, passed to <c>ax.plot</c>.</summary>
public sealed class LineOptions
{
    /// <summary>Line colour (<c>color</c>), any Matplotlib colour string.</summary>
    public string? Color { get; init; }

    /// <summary>Legend label (<c>label</c>).</summary>
    public string? Label { get; init; }

    /// <summary>Line style (<c>linestyle</c>): <c>-</c>, <c>--</c>, <c>:</c>, <c>-.</c>, or <c>none</c> for markers only.</summary>
    public string? LineStyle { get; init; }

    /// <summary>Line width in points (<c>linewidth</c>).</summary>
    public double? LineWidth { get; init; }

    /// <summary>Marker at each point (<c>marker</c>), such as <c>o</c>, <c>s</c>, <c>^</c> or <c>x</c>.</summary>
    public string? Marker { get; init; }

    /// <summary>Marker size in points (<c>markersize</c>).</summary>
    public double? MarkerSize { get; init; }

    /// <summary>Opacity, 0 to 1 (<c>alpha</c>).</summary>
    public double? Alpha { get; init; }

    internal Dictionary<string, object?> ToKwargs()
    {
        var kwargs = new Dictionary<string, object?>();
        if (Color is not null) { kwargs["color"] = Color; }
        if (Label is not null) { kwargs["label"] = Label; }
        if (LineStyle is not null) { kwargs["linestyle"] = LineStyle; }
        if (LineWidth is { } width) { kwargs["linewidth"] = width; }
        if (Marker is not null) { kwargs["marker"] = Marker; }
        if (MarkerSize is { } size) { kwargs["markersize"] = size; }
        if (Alpha is { } alpha) { kwargs["alpha"] = alpha; }
        return kwargs;
    }
}

/// <summary>Options for <see cref="Axes.Bar(string[], double[], BarOptions)"/>, passed to <c>ax.bar</c>.</summary>
public sealed class BarOptions
{
    /// <summary>
    /// Where each bar starts (<c>bottom</c>). Pass the running total of the series below to
    /// stack bars.
    /// </summary>
    public double[]? Bottom { get; init; }

    /// <summary>Bar width, as a fraction of the category spacing (<c>width</c>). Matplotlib's default is 0.8.</summary>
    public double? Width { get; init; }

    /// <summary>Bar colour (<c>color</c>).</summary>
    public string? Color { get; init; }

    /// <summary>Legend label (<c>label</c>).</summary>
    public string? Label { get; init; }
}

/// <summary>Options for <see cref="Axes.ErrorBar(double[], double[], ErrorBarOptions)"/>, passed to <c>ax.errorbar</c>.</summary>
public sealed class ErrorBarOptions
{
    /// <summary>Symmetric vertical error for each point (<c>yerr</c>).</summary>
    public double[]? YErr { get; init; }

    /// <summary>Symmetric horizontal error for each point (<c>xerr</c>).</summary>
    public double[]? XErr { get; init; }

    /// <summary>Format string (<c>fmt</c>), such as <c>o</c> or <c>s-</c>. Defaults to <c>o</c>, markers without a line.</summary>
    public string Format { get; init; } = "o";

    /// <summary>Length of the error bar caps in points (<c>capsize</c>).</summary>
    public double? CapSize { get; init; }

    /// <summary>Colour (<c>color</c>).</summary>
    public string? Color { get; init; }

    /// <summary>Legend label (<c>label</c>).</summary>
    public string? Label { get; init; }
}
