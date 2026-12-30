using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;

namespace PyDotNet.Torch.Tests;

/// <summary>Range indexing: t[1..3, .., ^2..] (#201).</summary>
[NotInParallel]
public sealed class TorchSliceTests
{
    private static PyInterpreter? _interp;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _interp?.Dispose();
        _interp = null;
    }

    // 3 x 4 x 5, values 0..59 in row-major order.
    private static PyTorchTensor Cube(out float[] data)
    {
        data = Enumerable.Range(0, 60).Select(i => (float)i).ToArray();
        return PyTorchTensor.FromArray(_interp!, data, [3, 4, 5]);
    }

    [Test]
    public async Task Indexer_CutsEachLeadingDimension_LikePythonSlicing()
    {
        using var cube = Cube(out _);
        using var cut = cube[1..3, .., ^2..];

        // Python: t[1:3, :, -2:] -> shape (2, 4, 2); first row is [23, 24].
        await Assert.That(cut.Shape).IsEquivalentTo(new long[] { 2, 4, 2 });
        await Assert.That(cut.ToArray<float>().Take(4)).IsEquivalentTo(new float[] { 23, 24, 28, 29 });
    }

    [Test]
    public async Task Slice_IsAViewOverTheSameMemory()
    {
        using var cube = Cube(out var data);
        using var row = cube.Slice(2..3, 1..2);
        using var fillInPlace = row.GetAttr("fill_");
        using var fill = fillInPlace.Call(-1.0);

        await Assert.That(row.Shape).IsEquivalentTo(new long[] { 1, 1, 5 });
        await Assert.That(data[45..50]).IsEquivalentTo(new float[] { -1, -1, -1, -1, -1 });
        await Assert.That(data[44]).IsEqualTo(44f);
    }

    [Test]
    public async Task NoRanges_OrFullRanges_KeepTheShape()
    {
        using var cube = Cube(out _);
        using var all = cube.Slice();
        using var full = cube[.., .., ..];

        await Assert.That(all.Shape).IsEquivalentTo(new long[] { 3, 4, 5 });
        await Assert.That(full.ToArray<float>()[59]).IsEqualTo(59f);
    }

    [Test]
    public async Task ToArray_OfATransposedView_CopiesInRowMajorOrder()
    {
        // Used to throw: ToArray read the DLPack span, which refuses a strided view.
        using var matrix = PyTorchTensor.FromArray(_interp!, new float[] { 1, 2, 3, 4, 5, 6 }, [2, 3]);
        using var transposed = matrix.Transpose(0, 1);

        await Assert.That(transposed.ToArray<float>()).IsEquivalentTo(new float[] { 1, 4, 2, 5, 3, 6 });
    }

    [Test]
    public async Task BadRanges_Throw_BeforeMakingAView()
    {
        using var cube = Cube(out _);

        await Assert.That(() => cube[0..1, 0..1, 0..1, 0..1]).Throws<ArgumentException>();
        await Assert.That(() => cube[0..4]).Throws<ArgumentOutOfRangeException>();
        await Assert.That(() => cube[.., ^5..]).Throws<ArgumentOutOfRangeException>();
    }
}
