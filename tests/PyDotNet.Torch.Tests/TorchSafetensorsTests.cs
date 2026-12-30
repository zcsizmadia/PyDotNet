using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Torch.Tests;

/// <summary><see cref="TorchSafetensors"/> and <see cref="TorchModel.LoadSafetensors"/> (#200).</summary>
[NotInParallel]
public sealed class TorchSafetensorsTests
{
    private static readonly float[] OneOne = [1f, 1f];
    private static readonly int[] Shape12 = [1, 2];
    private static readonly float[] Weights = [1f, 2f, 3f, 4f, 5f, 6f];
    private static readonly int[] Shape23 = [2, 3];
    private static readonly long[] Steps = [7, 8, 9];
    private static readonly int[] Shape3 = [3];
    private static readonly long[] Dims23 = [2, 3];
    private static readonly string[] Names = ["steps", "weights"];

    // y = x0 + 2*x1 + 0.5, with lin2 tied to lin so save_model stores the weights once.
    private const string Models = """
        import torch, safetensors.torch

        class _PdnSafe(torch.nn.Module):
            def __init__(self):
                super().__init__()
                self.lin = torch.nn.Linear(2, 1)
                self.lin2 = self.lin
                self.drop = torch.nn.Dropout(0.99)
            def forward(self, x):
                return self.drop(self.lin(x))

        def _pdn_safe_trained():
            m = _PdnSafe()
            with torch.no_grad():
                m.lin.weight.copy_(torch.tensor([[1.0, 2.0]]))
                m.lin.bias.fill_(0.5)
            return m
        """;

    private static PyInterpreter? _interp;
    private static string? _dir;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
        using var found = _interp.Evaluate("__import__('importlib.util').util.find_spec('safetensors') is not None");
        if (!found.As<bool>())
        {
            _interp.Dispose();
            _interp = null;
            Skip.Test("safetensors is not installed.");
        }

        _interp.Execute(Models);
        _dir = Directory.CreateTempSubdirectory("pdn-safetensors-").FullName;
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _interp?.Dispose();
        _interp = null;
        if (_dir is not null)
        {
            Directory.Delete(_dir, recursive: true);
            _dir = null;
        }
    }

    private static string PyPath(string name) => Path.Combine(_dir!, name).Replace("\\", "/", StringComparison.Ordinal);

    [Test]
    public async Task Model_LoadSafetensors_RestoresTiedWeights()
    {
        var path = PyPath("model.safetensors");
        _interp!.Execute($"safetensors.torch.save_model(_pdn_safe_trained(), '{path}')");
        using var fresh = _interp.Evaluate("_PdnSafe()");

        using var model = TorchModel.FromPyObject(fresh);
        model.LoadSafetensors(path);
        model.Eval();
        using var x = PyTorchTensor.FromArray(_interp, OneOne, Shape12);
        using var y = model.Forward(x);

        await Assert.That(y.ToArray<float>()[0]).IsEqualTo(3.5f);
    }

    [Test]
    public async Task Model_LoadSafetensors_Strict_RejectsUnexpectedKeys()
    {
        var path = PyPath("extra.safetensors");
        _interp!.Execute(
            $"safetensors.torch.save_file({{**_pdn_safe_trained().lin.state_dict(prefix='lin.'), 'extra': torch.zeros(1)}}, '{path}')");
        using var strictObj = _interp.Evaluate("_PdnSafe()");
        using var looseObj = _interp.Evaluate("_PdnSafe()");
        using var strict = TorchModel.FromPyObject(strictObj);
        using var loose = TorchModel.FromPyObject(looseObj);

        await Assert.That(() => strict.LoadSafetensors(path)).Throws<PythonException>();

        loose.LoadSafetensors(path, strict: false);
        loose.Eval();
        using var x = PyTorchTensor.FromArray(_interp, OneOne, Shape12);
        using var y = loose.Forward(x);
        await Assert.That(y.ToArray<float>()[0]).IsEqualTo(3.5f);
    }

    [Test]
    public async Task SaveAndLoad_RoundTripTensors_AndMetadata()
    {
        var path = PyPath("tensors.safetensors");
        using (var weights = PyTorchTensor.FromArray(_interp!, Weights, Shape23))
        using (var steps = PyTorchTensor.FromArray(_interp!, Steps, Shape3))
        {
            TorchSafetensors.Save(
                _interp!,
                path,
                new Dictionary<string, PyTorchTensor> { ["weights"] = weights, ["steps"] = steps },
                new Dictionary<string, string> { ["format"] = "pt", ["origin"] = ".NET" });
        }

        var loaded = TorchSafetensors.Load(_interp!, path);
        try
        {
            await Assert.That(loaded.Keys.Order()).IsEquivalentTo(Names);
            await Assert.That(loaded["weights"].Shape).IsEquivalentTo(Dims23);
            await Assert.That(loaded["weights"].ToArray<float>()).IsEquivalentTo(Weights);
            await Assert.That(loaded["steps"].DataType).IsEqualTo(TensorDataType.Int64);
            await Assert.That(loaded["steps"].ToArray<long>()).IsEquivalentTo(Steps);
        }
        finally
        {
            foreach (var tensor in loaded.Values)
            {
                tensor.Dispose();
            }
        }

        using var origin = _interp!.Evaluate(
            $"safetensors.safe_open('{path}', framework='pt').metadata()['origin']");
        await Assert.That(origin.As<string>()).IsEqualTo(".NET");
    }

    [Test]
    public async Task Load_PassesTheDevice()
    {
        var path = PyPath("device.safetensors");
        _interp!.Execute($"safetensors.torch.save_file({{'w': torch.ones(4)}}, '{path}')");

        var loaded = TorchSafetensors.Load(_interp, path, "cpu");
        using (var w = loaded["w"])
        {
            await Assert.That(w.Device).IsEqualTo(TensorDevice.Cpu);
        }

        var ex = await Assert.That(() => TorchSafetensors.Load(_interp, path, "no-such-device")).Throws<PythonException>();
        await Assert.That(ex!.Message).Contains("no-such-device");
    }

    [Test]
    public async Task Load_MissingFile_Throws()
    {
        await Assert.That(() => TorchSafetensors.Load(_interp!, PyPath("missing.safetensors"))).Throws<PythonException>();
    }
}
