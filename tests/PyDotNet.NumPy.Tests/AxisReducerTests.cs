using PyDotNet.NumPy.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.NumPy.Tests;

/// <summary>Axis overloads of Min/Max/ArgMin/ArgMax/Cumsum/Cumprod and keepDims (#208).</summary>
public sealed class AxisReducerTests
{
    // [[3, 1, 2], [0, 5, 4]]
    private static readonly double[] Data = [3, 1, 2, 0, 5, 4];
    private static readonly long[] Shape23 = [2, 3];

    [Before(Class)]
    public static async Task RequireNumpy() => await PythonEnvironment.SkipIfNumpyUnavailableAsync();

    private static string Values(NdArray a) => string.Join(",", a.ToArray<double>());

    [Test]
    public async Task MinMax_AlongEachAxis()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>(Data, Shape23);

        using var colMin = a.MinAxis(0);
        using var rowMax = a.MaxAxis(1);
        using var lastMax = a.MaxAxis(-1);

        await Assert.That(Values(colMin)).IsEqualTo("0,1,2");
        await Assert.That(Values(rowMax)).IsEqualTo("3,5");
        await Assert.That(Values(lastMax)).IsEqualTo("3,5");
    }

    [Test]
    public async Task ArgMinArgMax_AlongAnAxis_AreInt64PositionsWithinTheAxis()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>(Data, Shape23);

        using var rowArgMax = a.ArgMaxAxis(1);
        using var colArgMin = a.ArgMinAxis(0);

        await Assert.That(rowArgMax.DType).IsEqualTo(NumpyDType.Int64);
        await Assert.That(string.Join(",", rowArgMax.ToArray<long>())).IsEqualTo("0,1");
        await Assert.That(string.Join(",", colArgMin.ToArray<long>())).IsEqualTo("1,0,0");
    }

    [Test]
    public async Task CumsumCumprod_AlongAnAxis_KeepTheShape()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>(Data, Shape23);

        using var rowSums = a.CumsumAxis(1);
        using var colProducts = a.CumprodAxis(0);

        await Assert.That(rowSums.Shape).IsEquivalentTo(new long[] { 2, 3 });
        await Assert.That(Values(rowSums)).IsEqualTo("3,4,6,0,5,9");
        await Assert.That(Values(colProducts)).IsEqualTo("3,1,2,0,5,8");
    }

    [Test]
    public async Task KeepDims_LeavesALengthOneAxis_ThatBroadcasts()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var a = np.FromSpan<double>(Data, Shape23);

        using var rowMeans = a.MeanAxis(1, keepDims: true);
        using var centred = a - rowMeans;
        using var dropped = a.SumAxis(1, keepDims: false);
        using var kept = a.MaxAxis(0, keepDims: true);

        await Assert.That(rowMeans.Shape).IsEquivalentTo(new long[] { 2, 1 });
        await Assert.That(Values(centred)).IsEqualTo("1,-1,0,-3,2,1");
        await Assert.That(dropped.Shape).IsEquivalentTo(new long[] { 2 });
        await Assert.That(kept.Shape).IsEquivalentTo(new long[] { 1, 3 });
    }
}
