using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Torch.Tests.Infrastructure;
using TUnit.Core.Exceptions;

namespace PyDotNet.Torch.Tests;

/// <summary>
/// <see cref="PyTorchTensor.FromArray{T}"/> when it cannot hand the data to torch. These
/// need Python but not torch: they hide torch from <c>import</c> for their duration, so
/// they run, and catch regressions, with torch installed too.
/// </summary>
/// <remarks>
/// Before #194 the failure paths released the DLPack capsule, whose destructor frees the
/// pin and the native block, and then freed both a second time.
/// </remarks>
[NotInParallel]
public sealed class FromArrayFailureTests
{
    private static readonly int[] Shape = [3];

    private const string HideTorch = """
        import sys
        _pdn_saved_torch = sys.modules.get('torch', '_pdn_absent')
        sys.modules['torch'] = None
        """;

    private const string RestoreTorch = """
        import sys
        if _pdn_saved_torch == '_pdn_absent':
            sys.modules.pop('torch', None)
        else:
            sys.modules['torch'] = _pdn_saved_torch
        del _pdn_saved_torch
        """;

    private static PyInterpreter? _interp;

    [Before(Class)]
    public static Task SetUpClassAsync()
    {
        if (!PythonEnvironment.IsAvailable || PyRuntime.State != PyRuntimeState.Running)
        {
            throw new SkipTestException("Python is not available.");
        }

        _interp = PyRuntime.CreateInterpreter();
        return Task.CompletedTask;
    }

    [After(Class)]
    public static void TearDownClass()
    {
        _interp?.Dispose();
        _interp = null;
    }

    [Test]
    public async Task WithoutTorch_Throws_AndCanBeRepeated()
    {
        var interp = _interp!;
        interp.Execute(HideTorch);
        try
        {
            // Each failed call used to double-free a GCHandle and a native block; a few
            // hundred of them, then a collection, reliably corrupted the process.
            for (var i = 0; i < 500; i++)
            {
                var data = new float[] { i, i + 1, i + 2 };
                await Assert.That(() => PyTorchTensor.FromArray(interp, data, Shape))
                    .Throws<PythonException>();
            }
        }
        finally
        {
            interp.Execute(RestoreTorch);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // The process survived the collection and the interpreter still works.
        using var two = interp.Evaluate("1 + 1");
        await Assert.That(two.As<int>()).IsEqualTo(2);
    }

    [Test]
    public async Task UnsupportedElementType_ThrowsBeforePinning()
    {
        var data = new decimal[] { 1m, 2m, 3m };
        await Assert.That(() => PyTorchTensor.FromArray(_interp!, data, Shape))
            .Throws<NotSupportedException>();
    }
}
