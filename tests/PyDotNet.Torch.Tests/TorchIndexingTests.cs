using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Torch.Tests;

/// <summary>dtype conversion, comparisons, indexing and integer <c>Arange</c> (#201).</summary>
[NotInParallel]
public sealed class TorchIndexingTests
{
    // [[1, 5, 3], [4, 2, 6]]
    private static readonly float[] Grid23 = [1f, 5f, 3f, 4f, 2f, 6f];
    private static readonly int[] Shape23 = [2, 3];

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

    private static PyTorchTensor Grid() => PyTorchTensor.FromArray(_interp!, Grid23, Shape23);

    private static string Values(PyTorchTensor t)
    {
        using var asFloat = t.ToDtype(TensorDataType.Float32);
        using var contiguous = asFloat.Contiguous();
        return string.Join(",", contiguous.ToArray<float>());
    }

    [Test]
    public async Task ToDtype_AndHalf_Convert()
    {
        using var t = Grid();
        using var asLong = t.ToDtype(TensorDataType.Int64);
        using var asHalf = t.Half();
        using var asDouble = t.ToDtype(TensorDataType.Float64);

        await Assert.That(asLong.DataType).IsEqualTo(TensorDataType.Int64);
        await Assert.That(string.Join(",", asLong.ToArray<long>())).IsEqualTo("1,5,3,4,2,6");
        await Assert.That(asHalf.DataType).IsEqualTo(TensorDataType.Float16);
        await Assert.That(asDouble.DataType).IsEqualTo(TensorDataType.Float64);
    }

    [Test]
    public async Task Comparisons_ReturnBoolTensors()
    {
        using var t = Grid();
        using var threshold = PyTorchTensor.Full(_interp!, Shape23, 3f);

        using var gt = t.Greater(3);
        using var ge = t.GreaterOrEqual(threshold);
        using var lt = t.Less(3);
        using var le = t.LessOrEqual(3);
        using var eq = t.Equal(threshold);
        using var ne = t.NotEqual(3);

        await Assert.That(gt.DataType).IsEqualTo(TensorDataType.Bool);
        await Assert.That(Values(gt)).IsEqualTo("0,1,0,1,0,1");
        await Assert.That(Values(ge)).IsEqualTo("0,1,1,1,0,1");
        await Assert.That(Values(lt)).IsEqualTo("1,0,0,0,1,0");
        await Assert.That(Values(le)).IsEqualTo("1,0,1,0,1,0");
        await Assert.That(Values(eq)).IsEqualTo("0,0,1,0,0,0");
        await Assert.That(Values(ne)).IsEqualTo("1,1,0,1,1,1");
    }

    [Test]
    public async Task Narrow_AndSelect_AreViews()
    {
        using var t = Grid();
        using var columns = t.Narrow(1, 1, 2);
        using var row = t.Select(0, 1);

        await Assert.That(columns.Shape).IsEquivalentTo(new long[] { 2, 2 });
        await Assert.That(Values(columns)).IsEqualTo("5,3,2,6");
        await Assert.That(row.Shape).IsEquivalentTo(new long[] { 3 });
        await Assert.That(Values(row)).IsEqualTo("4,2,6");
    }

    [Test]
    public async Task IndexSelect_Gather_AndMaskedSelect()
    {
        using var t = Grid();
        using var order = PyTorchTensor.FromArray(_interp!, new long[] { 2, 0 }, [2]);
        using var picked = t.IndexSelect(1, order);

        // For each row, the column to take: row 0 → col 1 (5), row 1 → col 2 (6).
        using var index = PyTorchTensor.FromArray(_interp!, new long[] { 1, 2 }, [2, 1]);
        using var gathered = t.Gather(1, index);

        using var mask = t.Greater(3);
        using var selected = t.MaskedSelect(mask);

        await Assert.That(Values(picked)).IsEqualTo("3,1,6,4");
        await Assert.That(Values(gathered)).IsEqualTo("5,6");
        await Assert.That(Values(selected)).IsEqualTo("5,4,6");
    }

    [Test]
    public async Task TopK_ReturnsSortedValuesAndIndices()
    {
        using var t = Grid();
        var (largest, largestAt) = t.TopK(2);
        var (smallest, smallestAt) = t.TopK(1, dim: 0, largest: false);
        using (largest)
        using (largestAt)
        using (smallest)
        using (smallestAt)
        {
            await Assert.That(Values(largest)).IsEqualTo("5,3,6,4");
            await Assert.That(Values(largestAt)).IsEqualTo("1,2,2,0");
            await Assert.That(Values(smallest)).IsEqualTo("1,2,3");
            await Assert.That(Values(smallestAt)).IsEqualTo("0,1,0");
        }
    }

    [Test]
    public async Task Where_PicksElementWise()
    {
        using var t = Grid();
        using var zeros = PyTorchTensor.Zeros(_interp!, Shape23);
        using var big = t.Greater(3);

        using var result = PyTorchTensor.Where(big, t, zeros);

        await Assert.That(Values(result)).IsEqualTo("0,5,0,4,0,6");
    }

    [Test]
    public async Task Arange_IntegerOverloads()
    {
        using var upTo = PyTorchTensor.Arange(_interp!, 4);
        using var stepped = PyTorchTensor.Arange(_interp!, 2, 11, 3, TensorDataType.Int32);
        using var floats = PyTorchTensor.Arange(_interp!, 0, 3);

        await Assert.That(upTo.DataType).IsEqualTo(TensorDataType.Int64);
        await Assert.That(string.Join(",", upTo.ToArray<long>())).IsEqualTo("0,1,2,3");
        await Assert.That(stepped.DataType).IsEqualTo(TensorDataType.Int32);
        await Assert.That(string.Join(",", stepped.ToArray<int>())).IsEqualTo("2,5,8");

        // Integer literals with start and end still bind to the float overload.
        await Assert.That(floats.DataType).IsEqualTo(TensorDataType.Float32);
    }
}
