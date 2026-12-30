using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;

namespace PyDotNet.Torch.Tests;

/// <summary>FromMemory over .NET memory and CopyTo into it (#201).</summary>
[NotInParallel]
public sealed class TorchMemoryTests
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

    [Test]
    public async Task FromMemory_SharesTheDotNetMemory_BothWays()
    {
        var buffer = new float[] { 0, 0, 1, 2, 3, 4, 5, 6, 0 };
        var window = buffer.AsMemory(2, 6);

        using var tensor = PyTorchTensor.FromMemory(_interp!, window, 2, 3);
        buffer[2] = 10f;                       // .NET write, seen by torch
        using var mulInPlace = tensor.GetAttr("mul_");
        using var mul = mulInPlace.Call(2.0);  // torch write, seen by .NET

        await Assert.That(tensor.Shape).IsEquivalentTo(new long[] { 2, 3 });
        await Assert.That(buffer).IsEquivalentTo(new float[] { 0, 0, 20, 4, 6, 8, 10, 12, 0 });
    }

    [Test]
    public async Task FromMemory_ZeroDimensional_AndHalf()
    {
        var one = new double[] { 4.5 };
        var halves = new Half[] { (Half)1.5f, (Half)(-2f) };

        using var scalar = PyTorchTensor.FromMemory<double>(_interp!, one);
        one[0] = 7.25;
        using var half = PyTorchTensor.FromMemory(_interp!, halves.AsMemory(), 2);

        await Assert.That(scalar.Rank).IsEqualTo(0);
        await Assert.That(scalar.Item<double>()).IsEqualTo(7.25);
        await Assert.That(half.DataType).IsEqualTo(PyDotNet.Types.TensorDataType.Float16);
        await Assert.That(half.ToArray<Half>()).IsEquivalentTo(halves);
    }

    [Test]
    public async Task FromMemory_RejectsAShapeThatDoesNotFit()
    {
        var data = new float[6];
        await Assert.That(() => PyTorchTensor.FromMemory(_interp!, data.AsMemory(), 4, 2))
            .Throws<ArgumentException>();
        await Assert.That(() => PyTorchTensor.FromMemory(_interp!, data.AsMemory(), -2, -3))
            .Throws<ArgumentOutOfRangeException>();
    }

    [Test]
    public async Task CopyTo_WritesRowMajor_EvenFromATransposedView()
    {
        var data = new float[] { 1, 2, 3, 4, 5, 6 };
        using var matrix = PyTorchTensor.FromArray(_interp!, data, [2, 3]);
        using var transposed = matrix.Transpose(0, 1);
        var destination = new float[8];

        transposed.CopyTo<float>(destination);

        await Assert.That(destination).IsEquivalentTo(new float[] { 1, 4, 2, 5, 3, 6, 0, 0 });
    }

    [Test]
    public async Task CopyTo_RejectsAShortDestination_AndAMismatchedElementType()
    {
        using var tensor = PyTorchTensor.FromArray(_interp!, new float[] { 1, 2, 3 }, [3]);

        await Assert.That(() => tensor.CopyTo<float>(new float[2]))
            .Throws<ArgumentException>();
        await Assert.That(() => tensor.CopyTo<double>(new double[3]))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task CopyTo_FromAGradTrackingTensor_Detaches()
    {
        using var tensor = PyTorchTensor.FromArray(_interp!, new float[] { 1, 2 }, [2]);
        using var requiresGrad = tensor.GetAttr("requires_grad_");
        using var tracked = requiresGrad.Call();
        using var doubled = tensor * 2.0;
        var destination = new float[2];

        doubled.CopyTo<float>(destination);

        await Assert.That(doubled.RequiresGrad).IsTrue();
        await Assert.That(destination).IsEquivalentTo(new float[] { 2, 4 });
    }
}
