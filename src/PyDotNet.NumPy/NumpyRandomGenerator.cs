using PyDotNet.NumPy.Internal;
using PyDotNet.Types;

namespace PyDotNet.NumPy;

/// <summary>
/// A NumPy random generator (<c>numpy.random.Generator</c>), created by
/// <see cref="NumpyRandom.CreateGenerator"/>. Each generator has its own state, so seeded
/// results are reproducible however many other generators, threads or libraries draw at the
/// same time, which the legacy global <see cref="NumpyRandom"/> state can't promise.
/// </summary>
/// <remarks>
/// A generator is not safe to draw from on several threads at once; give each thread its
/// own, seeded differently.
/// </remarks>
public sealed class NumpyRandomGenerator : IDisposable
{
    private readonly PyObject _generator;
    private bool _disposed;

    internal NumpyRandomGenerator(PyObject generator)
    {
        _generator = generator;
    }

    /// <summary>Samples from a normal distribution (<c>Generator.normal</c>).</summary>
    public NdArray Normal(long[] shape, double loc = 0.0, double scale = 1.0)
        => Draw("normal", shape, new() { ["loc"] = loc, ["scale"] = scale });

    /// <summary>Samples from a uniform distribution over [<paramref name="low"/>, <paramref name="high"/>) (<c>Generator.uniform</c>).</summary>
    public NdArray Uniform(long[] shape, double low = 0.0, double high = 1.0)
        => Draw("uniform", shape, new() { ["low"] = low, ["high"] = high });

    /// <summary>Floats in [0, 1) (<c>Generator.random</c>).</summary>
    public NdArray Random(long[] shape) => Draw("random", shape, []);

    /// <summary>
    /// Random integers in [<paramref name="low"/>, <paramref name="high"/>), or
    /// [<paramref name="low"/>, <paramref name="high"/>] with <paramref name="endpoint"/>
    /// (<c>Generator.integers</c>).
    /// </summary>
    /// <param name="low">Lowest value.</param>
    /// <param name="high">One past the highest value, or the highest with <paramref name="endpoint"/>.</param>
    /// <param name="shape">Shape of the output array.</param>
    /// <param name="dtype">An integer dtype; defaults to <see cref="NumpyDType.Int64"/>.</param>
    /// <param name="endpoint">Whether <paramref name="high"/> is included.</param>
    public NdArray Integers(long low, long high, long[] shape, NumpyDType dtype = NumpyDType.Int64, bool endpoint = false)
        => Draw("integers", shape, new()
        {
            ["low"] = low,
            ["high"] = high,
            ["dtype"] = NumpyDTypeHelper.ToNumpyString(dtype),
            ["endpoint"] = endpoint,
        });

    /// <summary>
    /// Samples from [0, <paramref name="n"/>) (<c>Generator.choice</c>); without
    /// <paramref name="replace"/>, no value repeats.
    /// </summary>
    public NdArray Choice(long n, long[] shape, bool replace = true)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _generator.GetAttr("choice");
        return new NdArray(fn.Call([n], new Dictionary<string, object?> { ["size"] = shape, ["replace"] = replace }));
    }

    /// <summary>A shuffled copy of [0, <paramref name="n"/>) (<c>Generator.permutation</c>).</summary>
    public NdArray Permutation(long n)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _generator.GetAttr("permutation");
        return new NdArray(fn.Call(n));
    }

    /// <summary>
    /// Shuffles <paramref name="array"/> in place along its first axis (<c>Generator.shuffle</c>).
    /// The array must be writable; one from <c>FromMemory</c> shuffles the .NET buffer.
    /// </summary>
    public void Shuffle(NdArray array)
    {
        ArgumentNullException.ThrowIfNull(array);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _generator.GetAttr("shuffle");
        using var _ = fn.Call(array.PyObject);
    }

    /// <summary>Returns the underlying <c>numpy.random.Generator</c>. Do not dispose it.</summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _generator;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _generator.Dispose();
    }

    private NdArray Draw(string method, long[] shape, Dictionary<string, object?> kwargs)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ObjectDisposedException.ThrowIf(_disposed, this);
        kwargs["size"] = shape;
        using var fn = _generator.GetAttr(method);
        return new NdArray(fn.Call([], kwargs));
    }
}
