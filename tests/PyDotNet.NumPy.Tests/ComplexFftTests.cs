using System.Numerics;
using PyDotNet.NumPy.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.NumPy.Tests;

/// <summary>Complex and Half arrays, numpy.fft, and exact Sum&lt;T&gt; (#208).</summary>
public sealed class ComplexFftTests
{
    private static readonly double[] Signal = [1, 2, 3, 4];

    [Before(Class)]
    public static async Task RequireNumpy() => await PythonEnvironment.SkipIfNumpyUnavailableAsync();

    private static string Show(IEnumerable<Complex> values)
        => string.Join(" ", values.Select(c => $"{Math.Round(c.Real, 9)}{(Math.Round(c.Imaginary, 9) < 0 ? "" : "+")}{Math.Round(c.Imaginary, 9)}i"));

    [Test]
    public async Task Complex_RoundTripsThroughFromSpanAndToArray()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        Complex[] values = [new(1, 2), new(3, -1)];

        using var a = np.FromSpan<Complex>(values);
        using var doubled = a * 2.0;

        await Assert.That(a.DType).IsEqualTo(NumpyDType.Complex128);
        await Assert.That(Show(doubled.ToArray<Complex>())).IsEqualTo("2+4i 6-2i");
    }

    [Test]
    public async Task Complex_FromMemory_SharesTheDotNetArray()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        Complex[] values = [new(1, 2), new(3, -1)];

        using var a = np.FromMemory<Complex>(values.AsMemory());
        values[1] = new Complex(-5, 7);
        using var sumFn = a.AsPyObject().GetAttr("sum");
        using var sum = sumFn.Call();
        using var imag = sum.GetAttr("imag");

        await Assert.That(imag.As<double>()).IsEqualTo(9d);
    }

    [Test]
    public async Task Half_RoundTripsThroughFromSpanAndToArray()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        Half[] values = [(Half)1.5f, (Half)(-0.25f)];

        using var a = np.FromSpan<Half>(values);

        await Assert.That(a.DType).IsEqualTo(NumpyDType.Float16);
        await Assert.That(a.ToArray<Half>()).IsEquivalentTo(values);
    }

    [Test]
    public async Task Fft_AndIfft_MatchNumpy_AndRoundTrip()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var x = np.FromSpan<double>(Signal);

        using var spectrum = np.Fft.Fft(x);
        using var back = np.Fft.Ifft(spectrum);
        using var padded = np.Fft.Fft(x, n: 8);

        await Assert.That(Show(spectrum.ToArray<Complex>())).IsEqualTo("10+0i -2+2i -2+0i -2-2i");
        await Assert.That(back.ToArray<Complex>().Select(c => Math.Round(c.Real, 9))).IsEquivalentTo(Signal);
        await Assert.That(padded.ElementCount).IsEqualTo(8L);
    }

    [Test]
    public async Task Rfft_Irfft_AndFrequencies()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var x = np.FromSpan<double>(Signal);

        using var half = np.Fft.Rfft(x);
        using var real = np.Fft.Irfft(half, n: 4);
        using var freqs = np.Fft.FftFreq(4, sampleSpacing: 0.5);
        using var rfreqs = np.Fft.RfftFreq(4);

        await Assert.That(Show(half.ToArray<Complex>())).IsEqualTo("10+0i -2+2i -2+0i");
        await Assert.That(real.ToArray<double>().Select(v => Math.Round(v, 9))).IsEquivalentTo(Signal);
        await Assert.That(string.Join(",", freqs.ToArray<double>())).IsEqualTo("0,0.5,-1,-0.5");
        await Assert.That(string.Join(",", rfreqs.ToArray<double>())).IsEqualTo("0,0.25,0.5");
    }

    [Test]
    public async Task SumOfT_IsExact_WhereTheDoubleSumRounds()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        long big = (1L << 53) + 1;
        using var a = np.FromSpan<long>([big, 2]);

        await Assert.That(a.Sum<long>()).IsEqualTo(big + 2);
        await Assert.That((long)a.Sum()).IsNotEqualTo(big + 2);
    }
}
