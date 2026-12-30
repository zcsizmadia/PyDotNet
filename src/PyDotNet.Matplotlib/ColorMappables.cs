using PyDotNet.Types;

namespace PyDotNet.Matplotlib;

/// <summary>
/// Something drawn with a colour map, which <see cref="Figure.Colorbar(IColorMappable, string?)"/>
/// can add a colour scale for: an <see cref="AxesImage"/>, a <see cref="QuadMesh"/> or a
/// <see cref="ContourSet"/>.
/// </summary>
public interface IColorMappable
{
    /// <summary>The underlying Matplotlib object. Do not dispose it.</summary>
    PyObject AsPyObject();
}

/// <summary>
/// A pseudocolour grid drawn by <see cref="Axes.Pcolormesh(double[,], string, double?, double?)"/>:
/// a <c>matplotlib.collections.QuadMesh</c>. Disposing it releases this handle only.
/// </summary>
public sealed class QuadMesh : IColorMappable, IDisposable
{
    private readonly PyObject _mesh;
    private bool _disposed;

    internal QuadMesh(PyObject mesh)
    {
        _mesh = mesh;
    }

    /// <inheritdoc/>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _mesh;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _mesh.Dispose();
    }
}

/// <summary>
/// Contour lines or filled contours drawn by <see cref="Axes.Contour(double[,], ContourOptions?)"/>:
/// a <c>matplotlib.contour.QuadContourSet</c>. Disposing it releases this handle only.
/// </summary>
public sealed class ContourSet : IColorMappable, IDisposable
{
    private readonly PyObject _contours;
    private bool _disposed;

    internal ContourSet(PyObject contours)
    {
        _contours = contours;
    }

    /// <summary>The contour levels Matplotlib chose or was given, in ascending order.</summary>
    public double[] Levels
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var levels = _contours.GetAttr("levels");
            using var tolist = levels.GetAttr("tolist");
            using var list = tolist.Call();
            var values = new double[list.Length];
            for (var i = 0; i < values.Length; i++)
            {
                using var item = list[i];
                values[i] = item.As<double>();
            }

            return values;
        }
    }

    /// <summary>Writes each line's level on it (<c>clabel</c>); for line contours, not filled ones.</summary>
    /// <param name="fontSize">Label size in points, or <see langword="null"/> for Matplotlib's default.</param>
    /// <param name="format">A format string such as <c>%.1f</c>, or <see langword="null"/> for the default.</param>
    public void Label(double? fontSize = null, string? format = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?>();
        if (fontSize is { } size) { kwargs["fontsize"] = size; }
        if (format is not null) { kwargs["fmt"] = format; }
        using var clabel = _contours.GetAttr("clabel");
        using var _ = clabel.Call([], kwargs);
    }

    /// <inheritdoc/>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _contours;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _contours.Dispose();
    }
}

/// <summary>Options for <see cref="Axes.Contour(double[,], ContourOptions?)"/>.</summary>
public sealed class ContourOptions
{
    /// <summary>
    /// How many levels Matplotlib picks (<c>levels=n</c>); ignored when <see cref="LevelValues"/>
    /// is set. Defaults to Matplotlib's choice.
    /// </summary>
    public int? Levels { get; init; }

    /// <summary>Exact levels, in ascending order (<c>levels=[...]</c>).</summary>
    public double[]? LevelValues { get; init; }

    /// <summary>Fill the bands between levels (<c>contourf</c>) instead of drawing lines (<c>contour</c>).</summary>
    public bool Filled { get; init; }

    /// <summary>Colour map name (<c>cmap</c>); ignored when <see cref="Color"/> is set.</summary>
    public string? ColorMap { get; init; }

    /// <summary>One colour for every line or band (<c>colors</c>), such as <c>black</c> for plain contour lines.</summary>
    public string? Color { get; init; }

    internal Dictionary<string, object?> ToKwargs()
    {
        var kwargs = new Dictionary<string, object?>();
        if (LevelValues is not null) { kwargs["levels"] = LevelValues; }
        else if (Levels is { } n) { kwargs["levels"] = n; }

        if (Color is not null) { kwargs["colors"] = Color; }
        else if (ColorMap is not null) { kwargs["cmap"] = ColorMap; }

        return kwargs;
    }
}
