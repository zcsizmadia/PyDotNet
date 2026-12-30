using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Torch;

/// <summary>
/// A torch mode active until disposed: <see cref="NoGrad"/>, <see cref="InferenceMode"/> or
/// <see cref="Autocast"/>, the <c>torch.no_grad()</c>, <c>torch.inference_mode()</c> and
/// <c>torch.autocast(...)</c> context managers.
/// </summary>
/// <remarks>
/// Torch keeps these modes per thread, so a scope affects only the thread that created it and
/// must be disposed on that thread. Don't <see langword="await"/> inside its
/// <see langword="using"/> block, since the continuation may resume on another thread;
/// disposing on a different thread throws <see cref="InvalidOperationException"/>.
/// <see cref="TorchModel"/> already runs each forward pass in inference mode on its own.
/// </remarks>
/// <example>
/// <code>
/// using (TorchScope.NoGrad(interp))
/// {
///     using var y = x * w;   // no autograd graph recorded
/// }
/// </code>
/// </example>
public sealed class TorchScope : IDisposable
{
    private readonly PyObject _context;
    private readonly int _threadId;
    private bool _disposed;

    private TorchScope(PyObject context)
    {
        _context = context;
        _threadId = Environment.CurrentManagedThreadId;
    }

    /// <summary>Disables gradient tracking until disposed (<c>torch.no_grad()</c>).</summary>
    public static TorchScope NoGrad(PyInterpreter interpreter) => Enter(interpreter, "no_grad", []);

    /// <summary>
    /// Enters inference mode until disposed (<c>torch.inference_mode()</c>): no gradient tracking
    /// and less bookkeeping than <see cref="NoGrad"/>. Tensors created in it can't be used in
    /// autograd later.
    /// </summary>
    public static TorchScope InferenceMode(PyInterpreter interpreter) => Enter(interpreter, "inference_mode", []);

    /// <summary>
    /// Runs eligible operations in lower precision until disposed
    /// (<c>torch.autocast(deviceType, dtype=dtype)</c>).
    /// </summary>
    /// <param name="interpreter">A live interpreter.</param>
    /// <param name="deviceType"><c>cuda</c>, <c>cpu</c> or <c>mps</c>.</param>
    /// <param name="dtype">
    /// The lower-precision type, such as <see cref="TensorDataType.Float16"/>; <see langword="null"/>
    /// for torch's default for the device (bfloat16 on CPU).
    /// </param>
    public static TorchScope Autocast(PyInterpreter interpreter, string deviceType, TensorDataType? dtype = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceType);
        if (dtype is not { } type)
        {
            return Enter(interpreter, "autocast", [deviceType]);
        }

        using var torchDtype = PyTorchTensor.TorchDType(type);
        return Enter(interpreter, "autocast", [deviceType], new Dictionary<string, object?> { ["dtype"] = torchDtype });
    }

    /// <summary>Leaves the mode, restoring the one before it.</summary>
    /// <exception cref="InvalidOperationException">Called on a thread other than the one that created the scope.</exception>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException(
                "A TorchScope must be disposed on the thread that created it: torch modes are per thread. "
                + "Don't await inside the scope's using block.");
        }

        _disposed = true;
        try
        {
            _context.ExitContext();
        }
        finally
        {
            _context.Dispose();
        }
    }

    private static TorchScope Enter(PyInterpreter interpreter, string factory, object?[] args, Dictionary<string, object?>? kwargs = null)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        using var torch = interpreter.ImportModule("torch");
        using var fn = torch.GetAttr(factory);
        using var context = kwargs is null ? fn.Call(args) : fn.Call(args, kwargs);
        using (context.EnterContext())
        {
        }

        // Entered: the scope takes its own reference, released when it exits.
        return new TorchScope(NewReference(context));
    }

    private static PyObject NewReference(PyObject obj)
    {
        using var gil = new GilScope();
        NativeMethods.Py_IncRef(obj.Handle);
        return PyObject.FromNewReference(obj.Handle);
    }
}
