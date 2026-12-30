using PyDotNet.Types;

namespace PyDotNet.NumPy;

/// <summary>
/// A subset of <c>numpy.fft</c>, through <see cref="NumpyModule.Fft"/>. Transforms return
/// complex128 arrays, read in .NET as <see cref="System.Numerics.Complex"/>
/// (<c>ToArray&lt;Complex&gt;()</c>); every array returned is owned by the caller.
/// </summary>
public sealed class NumpyFft
{
    // Not owned: NumpyModule disposes it.
    private readonly PyObject _fft;

    internal NumpyFft(PyObject fft)
    {
        _fft = fft;
    }

    /// <summary>
    /// The discrete Fourier transform along the last axis (<c>fft.fft(a, n)</c>).
    /// </summary>
    /// <param name="a">The input, real or complex.</param>
    /// <param name="n">Length to transform: the input is cut or zero-padded to it; <see langword="null"/> for its own length.</param>
    public NdArray Fft(NdArray a, int? n = null) => Transform("fft", a, n);

    /// <summary>The inverse discrete Fourier transform along the last axis (<c>fft.ifft(a, n)</c>).</summary>
    public NdArray Ifft(NdArray a, int? n = null) => Transform("ifft", a, n);

    /// <summary>
    /// The transform of real input (<c>fft.rfft(a, n)</c>): only the non-negative frequencies,
    /// <c>n / 2 + 1</c> values, since the rest mirror them.
    /// </summary>
    public NdArray Rfft(NdArray a, int? n = null) => Transform("rfft", a, n);

    /// <summary>
    /// The inverse of <see cref="Rfft"/> (<c>fft.irfft(a, n)</c>), giving real output. Pass the
    /// original length as <paramref name="n"/>: without it an odd length comes back one short.
    /// </summary>
    public NdArray Irfft(NdArray a, int? n = null) => Transform("irfft", a, n);

    /// <summary>
    /// The frequency of each <see cref="Fft"/> output for <paramref name="n"/> samples spaced
    /// <paramref name="sampleSpacing"/> apart (<c>fft.fftfreq(n, d)</c>), in cycles per unit of
    /// the spacing: zero, the positive frequencies, then the negative ones.
    /// </summary>
    public NdArray FftFreq(int n, double sampleSpacing = 1.0) => Freq("fftfreq", n, sampleSpacing);

    /// <summary>The frequency of each <see cref="Rfft"/> output (<c>fft.rfftfreq(n, d)</c>).</summary>
    public NdArray RfftFreq(int n, double sampleSpacing = 1.0) => Freq("rfftfreq", n, sampleSpacing);

    private NdArray Transform(string name, NdArray a, int? n)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (n is { } length)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length, nameof(n));
        }

        using var fn = _fft.GetAttr(name);
        return new NdArray(fn.Call([a.PyObject], new Dictionary<string, object?> { ["n"] = n }));
    }

    private NdArray Freq(string name, int n, double sampleSpacing)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleSpacing);
        using var fn = _fft.GetAttr(name);
        return new NdArray(fn.Call(n, sampleSpacing));
    }
}
