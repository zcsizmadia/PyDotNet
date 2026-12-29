using PyDotNet.NumPy.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.NumPy.Tests;

/// <summary>Comparisons, boolean masks and mask indexing (#207).</summary>
public sealed class MaskTests
{
    [Before(Class)]
    public static async Task RequireNumpy() => await PythonEnvironment.SkipIfNumpyUnavailableAsync();

    private static string Bools(NdArray mask) => string.Join(",", mask.ToArray<bool>().Select(b => b ? "T" : "F"));

    private static string Values(NdArray array) => string.Join(",", array.ToArray<double>());

    [Test]
    public async Task Comparisons_WithAScalar_ReturnBoolMasks()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([1, 2, 3, 4]);

        using var gt = a.Greater(2);
        using var ge = a.GreaterOrEqual(2);
        using var lt = a.Less(2);
        using var le = a.LessOrEqual(2);
        using var eq = a.Equal(2);
        using var ne = a.NotEqual(2);

        await Assert.That(gt.DType).IsEqualTo(NumpyDType.Bool);
        await Assert.That(Bools(gt)).IsEqualTo("F,F,T,T");
        await Assert.That(Bools(ge)).IsEqualTo("F,T,T,T");
        await Assert.That(Bools(lt)).IsEqualTo("T,F,F,F");
        await Assert.That(Bools(le)).IsEqualTo("T,T,F,F");
        await Assert.That(Bools(eq)).IsEqualTo("F,T,F,F");
        await Assert.That(Bools(ne)).IsEqualTo("T,F,T,T");
    }

    [Test]
    public async Task Comparisons_WithAnArray_AreElementWise()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([1, 5, 3]);
        using var b = np.FromSpan<double>([2, 5, 1]);

        using var gt = a.Greater(b);
        using var eq = a.Equal(b);
        using var le = a.LessOrEqual(b);

        await Assert.That(Bools(gt)).IsEqualTo("F,F,T");
        await Assert.That(Bools(eq)).IsEqualTo("F,T,F");
        await Assert.That(Bools(le)).IsEqualTo("T,T,F");
    }

    [Test]
    public async Task LogicalOperators_CombineMasks()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([1, 2, 3, 4, 5]);

        using var low = a.Greater(1);
        using var high = a.Less(5);
        using var inside = low & high;
        using var outside = ~inside;
        using var either = a.Equal(1) | a.Equal(5);

        await Assert.That(Bools(inside)).IsEqualTo("F,T,T,T,F");
        await Assert.That(Bools(outside)).IsEqualTo("T,F,F,F,T");
        await Assert.That(Bools(either)).IsEqualTo("T,F,F,F,T");
    }

    [Test]
    public async Task AnyAllCountNonzero_SummariseAMask()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([0, 2, 0, 4]);

        using var positive = a.Greater(0);
        using var huge = a.Greater(100);

        await Assert.That(positive.Any()).IsTrue();
        await Assert.That(positive.All()).IsFalse();
        await Assert.That(huge.Any()).IsFalse();
        await Assert.That(positive.CountNonzero()).IsEqualTo(2L);
        await Assert.That(a.CountNonzero()).IsEqualTo(2L);
    }

    [Test]
    public async Task Select_ReturnsTheMaskedElements()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([1, 2, 3, 4, 5, 6], [2, 3]);
        using var even = a.Greater(2);

        using var picked = a.Select(even);

        await Assert.That(picked.Rank).IsEqualTo(1);
        await Assert.That(Values(picked)).IsEqualTo("3,4,5,6");
    }

    [Test]
    public async Task SetWhere_AssignsInPlace_ThroughToDotNetMemory()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        double[] data = [-1, 2, -3, 4];
        using var a = np.FromMemory<double>(data.AsMemory());
        using var negative = a.Less(0);

        a.SetWhere(negative, 0);

        await Assert.That(string.Join(",", data)).IsEqualTo("0,2,0,4");
    }

    [Test]
    public async Task Where_AcceptsAComparisonMask()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>([1, 5, 2, 8]);
        using var zeros = np.Zeros<double>(4);
        using var big = a.Greater(3);

        using var clipped = np.Where(big, a, zeros);

        await Assert.That(Values(clipped)).IsEqualTo("0,5,0,8");
    }
}
