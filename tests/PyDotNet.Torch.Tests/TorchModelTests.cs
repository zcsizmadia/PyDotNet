using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using PyDotNet.Types;

namespace PyDotNet.Torch.Tests;

/// <summary>Model loading and inference, scopes and device queries (#200).</summary>
[NotInParallel]
public sealed class TorchModelTests
{
    private static readonly float[] OneOne = [1f, 1f];
    private static readonly int[] Shape12 = [1, 2];
    private static readonly float[] Square = [1f, 2f, 3f, 4f];
    private static readonly int[] Shape22 = [2, 2];

    // y = x0 + 2*x1 + 0.5, behind a dropout that zeroes almost everything in training mode.
    private const string Models = """
        import torch

        class _PdnLinear(torch.nn.Module):
            def __init__(self):
                super().__init__()
                self.lin = torch.nn.Linear(2, 1)
                self.drop = torch.nn.Dropout(0.99)
            def forward(self, x):
                return self.drop(self.lin(x))

        def _pdn_trained():
            m = _PdnLinear()
            with torch.no_grad():
                m.lin.weight.copy_(torch.tensor([[1.0, 2.0]]))
                m.lin.bias.fill_(0.5)
            return m

        class _PdnPair(torch.nn.Module):
            def forward(self, x):
                return x * 2, x + 1

        class _PdnDict(torch.nn.Module):
            def forward(self, x):
                return {"double": x * 2, "total": x.sum()}
        """;

    private static PyInterpreter? _interp;
    private static string? _dir;

    [Before(Class)]
    public static async Task SetUpClassAsync()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();
        _interp = PyRuntime.CreateInterpreter();
        _interp.Execute(Models);
        _dir = Directory.CreateTempSubdirectory("pdn-torch-").FullName;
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

    private static PyTorchTensor Input() => PyTorchTensor.FromArray(_interp!, OneOne, Shape12);

    private static float Scalar(PyTorchTensor t)
    {
        using var flat = t.Contiguous();
        return flat.ToArray<float>()[0];
    }

    [Test]
    public async Task LoadExported_RunsTheProgram_InInferenceMode()
    {
        var path = PyPath("linear.pt2");
        _interp!.Execute($"_m = _pdn_trained().eval(); torch.export.save(torch.export.export(_m, (torch.ones(1, 2),)), '{path}'); del _m");

        using var model = TorchModel.LoadExported(_interp, path, device: "cpu");
        using var x = Input();
        using var y = model.Forward(x);

        await Assert.That(Scalar(y)).IsEqualTo(3.5f);
        await Assert.That(y.RequiresGrad).IsFalse();
    }

    [Test]
    public async Task FromPyObject_LoadStateDict_Eval_GivesTheTrainedOutput()
    {
        var path = PyPath("linear-state.pt");
        _interp!.Execute($"torch.save(_pdn_trained().state_dict(), '{path}')");
        using var fresh = _interp.Evaluate("_PdnLinear()");

        using var model = TorchModel.FromPyObject(fresh);
        model.LoadStateDict(path);
        model.Eval();
        using var x = Input();
        using var inference = model.Forward(x);

        model.UseInferenceMode = false;
        using var tracked = model.Forward(x);

        await Assert.That(Scalar(inference)).IsEqualTo(3.5f);
        await Assert.That(tracked.RequiresGrad).IsTrue();
    }

    [Test]
    public async Task ForwardMany_ForwardDict_AndForwardOnATuple()
    {
        using var pairObj = _interp!.Evaluate("_PdnPair()");
        using var dictObj = _interp.Evaluate("_PdnDict()");
        using var pair = TorchModel.FromPyObject(pairObj);
        using var dict = TorchModel.FromPyObject(dictObj);
        using var x = Input();

        var outputs = pair.ForwardMany(x);
        var named = dict.ForwardDict(x);
        try
        {
            await Assert.That(outputs.Count).IsEqualTo(2);
            await Assert.That(Scalar(outputs[0])).IsEqualTo(2f);
            await Assert.That(Scalar(outputs[1])).IsEqualTo(2f);
            await Assert.That(string.Join(",", named.Keys)).IsEqualTo("double,total");
            await Assert.That(named["total"].Item<float>()).IsEqualTo(2f);
            await Assert.That(() => pair.Forward(x)).Throws<InvalidOperationException>();
        }
        finally
        {
            foreach (var t in outputs)
            {
                t.Dispose();
            }

            foreach (var t in named.Values)
            {
                t.Dispose();
            }
        }
    }

    [Test]
    public async Task LoadTorchScript_WithoutTorchJit_ExplainsTheAlternative()
    {
        using var hasJitLoad = _interp!.Evaluate("hasattr(torch.jit, 'load')");
        if (hasJitLoad.As<bool>())
        {
            Skip.Test("This torch still has torch.jit.load.");
        }

        var ex = Assert.Throws<NotSupportedException>(() => TorchModel.LoadTorchScript(_interp, PyPath("missing.pt")));

        await Assert.That(ex!.Message).Contains("LoadExported");
    }

    [Test]
    public async Task NoGradAndInferenceMode_StopGradientTracking_UntilDisposed()
    {
        using var x = PyTorchTensor.FromArray(_interp!, OneOne, Shape12);
        x.RequiresGrad = true;

        bool noGrad, inference;
        using (TorchScope.NoGrad(_interp!))
        {
            using var y = x * 2.0;
            noGrad = y.RequiresGrad;
        }

        using (TorchScope.InferenceMode(_interp!))
        {
            using var y = x * 2.0;
            inference = y.RequiresGrad;
        }

        using var after = x * 2.0;

        await Assert.That(noGrad).IsFalse();
        await Assert.That(inference).IsFalse();
        await Assert.That(after.RequiresGrad).IsTrue();
    }

    [Test]
    public async Task Autocast_RunsMatmulInTheLowerPrecision()
    {
        using var a = PyTorchTensor.FromArray(_interp!, Square, Shape22);
        string inside;
        using (TorchScope.Autocast(_interp!, "cpu", TensorDataType.Float16))
        {
            using var product = a.MatMul(a);
            inside = product.DataType.ToString();
        }

        using var outside = a.MatMul(a);

        await Assert.That(inside).IsEqualTo(nameof(TensorDataType.Float16));
        await Assert.That(outside.DataType).IsEqualTo(TensorDataType.Float32);
    }

    [Test]
    public async Task Scope_DisposedOnAnotherThread_Throws()
    {
        var scope = TorchScope.NoGrad(_interp!);
        Exception? wrongThread = null;
        var other = new Thread(() =>
        {
            try { scope.Dispose(); }
            catch (Exception ex) { wrongThread = ex; }
        });
        other.Start();
        other.Join();
        scope.Dispose();
        using var enabled = _interp!.Evaluate("torch.is_grad_enabled()");

        await Assert.That(wrongThread).IsTypeOf<InvalidOperationException>();
        await Assert.That(enabled.As<bool>()).IsTrue();
    }

    [Test]
    public async Task TorchDevice_ReportsConsistentAvailability()
    {
        var cuda = TorchDevice.IsCudaAvailable(_interp!);
        var count = TorchDevice.CudaDeviceCount(_interp!);
        var device = TorchDevice.GetDefaultDevice(_interp!);
        TorchDevice.Synchronize(_interp!);
        TorchDevice.EmptyCache(_interp!);

        await Assert.That(count > 0).IsEqualTo(cuda);
        await Assert.That(device is "cuda" or "mps" or "cpu").IsTrue();
        await Assert.That(TorchDevice.CudaMemoryAllocated(_interp!)).IsGreaterThanOrEqualTo(0L);
        await Assert.That(TorchDevice.CudaMemoryReserved(_interp!)).IsGreaterThanOrEqualTo(0L);
    }
}
