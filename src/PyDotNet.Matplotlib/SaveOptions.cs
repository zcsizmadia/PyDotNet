namespace PyDotNet.Matplotlib;

/// <summary>
/// Options for <see cref="Figure.SaveToBytes(string, SaveOptions)"/> and
/// <see cref="Figure.SaveTo(System.IO.Stream, string, SaveOptions?)"/>, passed to
/// <c>fig.savefig</c>.
/// </summary>
public sealed class SaveOptions
{
    /// <summary>Dots per inch for raster formats (<c>dpi</c>). Defaults to 150.</summary>
    public int Dpi { get; init; } = 150;

    /// <summary>
    /// Whether the figure and axes backgrounds are transparent (<c>transparent</c>), for
    /// images placed over other content. Defaults to <see langword="false"/>.
    /// </summary>
    public bool Transparent { get; init; }

    /// <summary>
    /// The figure's background colour (<c>facecolor</c>), any Matplotlib colour string.
    /// <see langword="null"/> keeps the figure's own.
    /// </summary>
    public string? FaceColor { get; init; }

    /// <summary>
    /// Whether to trim the whitespace around the plot (<c>bbox_inches='tight'</c>).
    /// Defaults to <see langword="true"/>, matching the other save methods. Set it to
    /// <see langword="false"/> for an image of exactly width × height × dpi pixels.
    /// </summary>
    public bool TightBoundingBox { get; init; } = true;
}
