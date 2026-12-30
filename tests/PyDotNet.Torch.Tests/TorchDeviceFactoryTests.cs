using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Torch.Tests;

/// <summary>
/// The <c>device</c> overloads of the factories and <c>FromArray</c> (#200). CI has no GPU, so
/// they're checked on <c>"cpu"</c> and on torch's <c>"meta"</c> device, which holds shapes and
/// dtypes but no data, and so proves the device reached torch.
/// </summary>
[NotInParallel]
public sealed class TorchDeviceFactoryTests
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

    private static readonly float[] Fill = [2.5f, 2.5f, 2.5f];

    private static string DeviceType(PyTorchTensor tensor)
    {
        using var device = tensor.GetAttr("device");
        using var type = device.GetAttr("type");
        return type.As<string>();
    }

    [Test]
    public async Task Factories_CreateOnTheGivenDevice()
    {
        var interp = _interp!;
        using var zeros = PyTorchTensor.Zeros(interp, [2, 3], "meta");
        using var ones = PyTorchTensor.Ones(interp, [4], "meta", TensorDataType.Float64);
        using var empty = PyTorchTensor.Empty(interp, [1, 1], "meta", requiresGrad: true);
        using var full = PyTorchTensor.Full(interp, [2], 7f, "meta", TensorDataType.Int32);
        using var floats = PyTorchTensor.Arange(interp, 0f, 1f, 0.25f, "meta");
        using var longs = PyTorchTensor.Arange(interp, 0, 10, 2, TensorDataType.Int64, "meta");
        using var line = PyTorchTensor.Linspace(interp, 0f, 1f, 5, "meta");

        foreach (var tensor in new[] { zeros, ones, empty, full, floats, longs, line })
        {
            await Assert.That(DeviceType(tensor)).IsEqualTo("meta");
        }

        await Assert.That(zeros.Shape).IsEquivalentTo(new long[] { 2, 3 });
        await Assert.That(ones.DataType).IsEqualTo(TensorDataType.Float64);
        await Assert.That(full.DataType).IsEqualTo(TensorDataType.Int32);
        await Assert.That(floats.Shape).IsEquivalentTo(new long[] { 4 });
        await Assert.That(longs.Shape).IsEquivalentTo(new long[] { 5 });
        await Assert.That(line.Shape).IsEquivalentTo(new long[] { 5 });
    }

    [Test]
    public async Task Factories_OnCpu_HoldTheValues()
    {
        var interp = _interp!;
        using var full = PyTorchTensor.Full(interp, [3], 2.5f, "cpu");
        using var range = PyTorchTensor.Arange(interp, 0, 4, 1, TensorDataType.Int64, "cpu");

        await Assert.That(full.Device).IsEqualTo(TensorDevice.Cpu);
        await Assert.That(full.ToArray<float>()).IsEquivalentTo(Fill);
        await Assert.That(range.ToArray<long>()).IsEquivalentTo(new long[] { 0, 1, 2, 3 });
    }

    [Test]
    public async Task FromArray_OnCpu_SharesTheArray()
    {
        var data = new float[] { 1, 2, 3, 4 };
        using var tensor = PyTorchTensor.FromArray(_interp!, data, [2, 2], "CPU");

        data[0] = 42;

        await Assert.That(tensor.ToArray<float>()[0]).IsEqualTo(42f);
    }

    [Test]
    public async Task FromArray_OnAnotherDevice_Copies()
    {
        var data = new double[] { 1, 2, 3, 4, 5, 6 };
        using var tensor = PyTorchTensor.FromArray(_interp!, data, [2, 3], "meta");

        await Assert.That(DeviceType(tensor)).IsEqualTo("meta");
        await Assert.That(tensor.Shape).IsEquivalentTo(new long[] { 2, 3 });
        await Assert.That(tensor.DataType).IsEqualTo(TensorDataType.Float64);
    }

    [Test]
    public async Task UnknownDevice_RaisesThePythonError()
    {
        await Assert.That(() => PyTorchTensor.Zeros(_interp!, [1], "no-such-device")).Throws<PythonException>();
    }

    [Test]
    public async Task BlankDevice_IsRejected()
    {
        await Assert.That(() => PyTorchTensor.Zeros(_interp!, [1], " ")).Throws<ArgumentException>();
    }
}
