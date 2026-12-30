using PyDotNet.NumPy.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.NumPy.Tests;

/// <summary>Slice, Take, GetItem/SetItem and strided ToArray (#207).</summary>
public sealed class SlicingTests
{
    // [[0, 1, 2, 3], [4, 5, 6, 7], [8, 9, 10, 11]]
    private static readonly long[] Shape34 = [3, 4];
    private static readonly long[] Picks = [3, 0, 3, -1];

    [Before(Class)]
    public static async Task RequireNumpy() => await PythonEnvironment.SkipIfNumpyUnavailableAsync();

    private static NdArray Grid(NumpyModule np)
    {
        using var flat = np.Arange<double>(0, 12, 1);
        return flat.Reshape(Shape34);
    }

    private static string Values(NdArray a) => string.Join(",", a.ToArray<double>());

    [Test]
    public async Task Slice_CutsLeadingAxes_LikeNumpy()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);

        using var rows = grid.Slice(1..);                 // a[1:]
        using var block = grid.Slice(..2, 1..3);         // a[:2, 1:3]
        using var tail = grid.Slice(.., ^1..);           // a[:, -1:]
        using var empty = grid.Slice(1..1);              // a[1:1]

        await Assert.That(rows.Shape).IsEquivalentTo(new long[] { 2, 4 });
        await Assert.That(Values(rows)).IsEqualTo("4,5,6,7,8,9,10,11");
        await Assert.That(Values(block)).IsEqualTo("1,2,5,6");
        await Assert.That(block.IsContiguous).IsFalse();
        await Assert.That(Values(tail)).IsEqualTo("3,7,11");
        await Assert.That(empty.ElementCount).IsEqualTo(0L);
    }

    [Test]
    public async Task Slice_IsAView_SharingMemoryWithTheArray()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);
        using var block = grid.Slice(..2, 1..3);

        block.SetItem(100.0, 0, 0);

        await Assert.That(grid.GetItem<double>(0, 1)).IsEqualTo(100.0);
        await Assert.That(() => block.AsSpan<double>().Length).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Slice_OutsideTheAxis_Throws()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);

        await Assert.That(() => grid.Slice(2..5)).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => grid.Slice(.., .., ..)).Throws<ArgumentException>();
    }

    [Test]
    public async Task Take_PicksByIndex_FlatOrAlongAnAxis()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);

        using var flat = grid.Take(Picks);
        using var columns = grid.Take(Picks, axis: 1);

        await Assert.That(Values(flat)).IsEqualTo("3,0,3,11");
        await Assert.That(columns.Shape).IsEquivalentTo(new long[] { 3, 4 });
        await Assert.That(Values(columns)).IsEqualTo("3,0,3,3,7,4,7,7,11,8,11,11");
    }

    [Test]
    public async Task GetItem_SetItem_SingleElements()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);
        using var ints = grid.AsType(NumpyDType.Int64);

        ints.SetItem(42L, -1, -1);

        await Assert.That(grid.GetItem<double>(2, 1)).IsEqualTo(9.0);
        await Assert.That(ints.GetItem<long>(2, 3)).IsEqualTo(42L);
        await Assert.That(() => grid.GetItem<double>(1)).Throws<ArgumentException>();
    }

    [Test]
    public async Task ToArray_OnATransposedView_ReadsInLogicalOrder()
    {
        using var interp = PyRuntime.CreateInterpreter();
        using var np = NumpyModule.Import(interp);
        using var grid = Grid(np);
        using var transposed = grid.Transpose();

        await Assert.That(transposed.IsContiguous).IsFalse();
        await Assert.That(Values(transposed)).IsEqualTo("0,4,8,1,5,9,2,6,10,3,7,11");
    }
}
