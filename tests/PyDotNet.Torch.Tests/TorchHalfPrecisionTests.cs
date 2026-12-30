using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Torch.Tests;

/// <summary>Half and BFloat16 end to end, and element-size checks on reads (#201).</summary>
[NotInParallel]
public sealed class TorchHalfPrecisionTests
{
    private static readonly Half[] Halves = [(Half)1.5f, (Half)(-2f), (Half)0.25f];
    private static readonly int[] Shape3 = [3];
    private static readonly float[] Floats = [1f, 2.5f, -3f];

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
    public async Task Half_RoundTripsThroughFromArrayToArrayAndItem()
    {
        using var t = PyTorchTensor.FromArray(_interp!, Halves, Shape3);
        using var doubled = t * 2.0;
        using var sum = t.Sum();

        await Assert.That(t.DataType).IsEqualTo(TensorDataType.Float16);
        await Assert.That(t.ToArray<Half>()).IsEquivalentTo(Halves);
        await Assert.That(string.Join(",", doubled.ToArray<Half>())).IsEqualTo("3,-4,0.5");
        await Assert.That(sum.Item<Half>()).IsEqualTo((Half)(-0.25f));
    }

    [Test]
    public async Task BFloat16_IsRecognised_AndConvertsBack()
    {
        using var t = PyTorchTensor.FromArray(_interp!, Floats, Shape3);
        using var brain = t.ToDtype(TensorDataType.BFloat16);
        using var zeros = PyTorchTensor.Zeros(_interp!, Shape3, TensorDataType.BFloat16);
        using var back = brain.ToDtype(TensorDataType.Float32);

        await Assert.That(brain.DataType).IsEqualTo(TensorDataType.BFloat16);
        await Assert.That(zeros.DataType).IsEqualTo(TensorDataType.BFloat16);
        await Assert.That(back.ToArray<float>()).IsEquivalentTo(Floats);
    }

    [Test]
    public async Task ToArray_WithAWiderElementType_ThrowsInsteadOfReadingPastTheTensor()
    {
        using var t = PyTorchTensor.FromArray(_interp!, Floats, Shape3);

        var ex = Assert.Throws<InvalidOperationException>(() => t.ToArray<double>());

        await Assert.That(ex!.Message).Contains("32-bit");
    }
}
