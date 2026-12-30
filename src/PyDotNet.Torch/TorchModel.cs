using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Torch;

/// <summary>
/// A PyTorch model (<c>torch.nn.Module</c>) loaded for inference: run it with
/// <see cref="Forward"/>, <see cref="ForwardMany"/> or <see cref="ForwardDict"/>.
/// </summary>
/// <remarks>
/// <para>
/// Load one with <see cref="LoadExported"/> (a <c>torch.export</c> <c>.pt2</c> file, the format
/// PyTorch recommends for deployment), <see cref="LoadTorchScript"/> (torch versions that still
/// have <c>torch.jit.load</c>), or wrap a module built in Python with <see cref="FromPyObject"/>
/// and fill it with <see cref="LoadStateDict"/>.
/// </para>
/// <para>
/// By default each forward pass runs inside <c>torch.inference_mode()</c>, entered and exited
/// within the call, so no autograd graph is recorded. Tensors returned that way can't later be
/// used in autograd; set <see cref="UseInferenceMode"/> to <see langword="false"/> to keep them
/// usable.
/// </para>
/// <para>
/// Dispose the model and every tensor it returns: on a GPU their memory is released only when
/// the wrappers are disposed or collected.
/// </para>
/// </remarks>
public sealed class TorchModel : IDisposable
{
    private readonly PyObject _module;
    private bool _disposed;

    private TorchModel(PyObject module)
    {
        _module = module;
    }

    /// <summary>
    /// Whether forward passes run inside <c>torch.inference_mode()</c>. Defaults to
    /// <see langword="true"/>.
    /// </summary>
    public bool UseInferenceMode { get; set; } = true;

    /// <summary>
    /// Loads a <c>torch.export</c> program saved with <c>torch.export.save</c>
    /// (<c>torch.export.load(path).module()</c>). The program's train/eval behaviour was fixed
    /// when it was exported, so export it from a model in eval mode.
    /// </summary>
    /// <param name="interpreter">A live interpreter.</param>
    /// <param name="path">The <c>.pt2</c> file.</param>
    /// <param name="device">A device to move the model to, such as <c>cuda</c>, or <see langword="null"/> to leave it where it was saved.</param>
    public static TorchModel LoadExported(PyInterpreter interpreter, string path, string? device = null)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var export = interpreter.ImportModule("torch.export");
        using var program = export.Call("load", path);
        using var moduleFn = program.GetAttr("module");
        var model = new TorchModel(moduleFn.Call());
        if (device is not null)
        {
            model.To(device);
        }

        return model;
    }

    /// <summary>
    /// Loads a TorchScript model (<c>torch.jit.load(path, map_location=device)</c>) and puts it in
    /// eval mode.
    /// </summary>
    /// <param name="interpreter">A live interpreter.</param>
    /// <param name="path">The TorchScript file.</param>
    /// <param name="device">The device to load onto, or <see langword="null"/> for where it was saved.</param>
    /// <exception cref="NotSupportedException">
    /// The installed torch has no <c>torch.jit.load</c>; TorchScript was removed in later versions,
    /// so re-export the model with <c>torch.export</c> and use <see cref="LoadExported"/>.
    /// </exception>
    public static TorchModel LoadTorchScript(PyInterpreter interpreter, string path, string? device = null)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var torch = interpreter.ImportModule("torch");
        using var jit = torch.GetAttr("jit");
        if (!HasAttr(jit, "load"))
        {
            using var version = torch.GetAttr("__version__");
            throw new NotSupportedException(
                $"torch {version.As<string>()} has no torch.jit.load: TorchScript has been removed. "
                + "Export the model with torch.export.save and load it with TorchModel.LoadExported.");
        }

        var kwargs = new Dictionary<string, object?>();
        if (device is not null)
        {
            kwargs["map_location"] = device;
        }

        using var loadFn = jit.GetAttr("load");
        var model = new TorchModel(loadFn.Call([path], kwargs));
        model.Eval();
        return model;
    }

    /// <summary>
    /// Wraps a <c>torch.nn.Module</c> built in Python, taking a new reference; the caller still
    /// owns <paramref name="module"/>. Call <see cref="Eval"/> before inference if the module
    /// has dropout or batch-norm layers.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="module"/> isn't callable.</exception>
    public static TorchModel FromPyObject(PyObject module)
    {
        ArgumentNullException.ThrowIfNull(module);

        using var gil = new GilScope();
        if (NativeMethods.PyCallable_Check(module.Handle) == 0)
        {
            throw new ArgumentException("The object is not a callable torch module.", nameof(module));
        }

        NativeMethods.Py_IncRef(module.Handle);
        return new TorchModel(PyObject.FromNewReference(module.Handle));
    }

    /// <summary>
    /// Loads weights saved with <c>torch.save(model.state_dict(), path)</c> into this model
    /// (<c>load_state_dict(torch.load(path, weights_only=True, map_location="cpu"))</c>).
    /// <c>weights_only</c> refuses pickled code, so loading an untrusted file can't run it.
    /// </summary>
    /// <param name="path">The state-dict file.</param>
    /// <param name="strict">Whether every key must match the model's parameters exactly.</param>
    public void LoadStateDict(string path, bool strict = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var torch = ImportTorch();
        using var loadFn = torch.GetAttr("load");
        using var state = loadFn.Call([path], new Dictionary<string, object?> { ["weights_only"] = true, ["map_location"] = "cpu" });
        using var apply = _module.GetAttr("load_state_dict");
        using var _ = apply.Call([state], new Dictionary<string, object?> { ["strict"] = strict });
    }

    /// <summary>
    /// Loads weights from a <c>.safetensors</c> file into the module
    /// (<c>safetensors.torch.load_model</c>), which also restores weights that
    /// <c>save_model</c> stored once because they were tied. Needs the <c>safetensors</c>
    /// package. The format holds no code, so an untrusted file can't run anything.
    /// </summary>
    /// <param name="path">The <c>.safetensors</c> file.</param>
    /// <param name="strict">
    /// Whether every key must match the module's parameters exactly. When
    /// <see langword="false"/>, mismatched keys are ignored.
    /// </param>
    /// <exception cref="PyModuleNotFoundError">The <c>safetensors</c> package isn't installed.</exception>
    /// <exception cref="PythonException">
    /// <paramref name="strict"/> is <see langword="true"/> and keys are missing or unexpected,
    /// or a shape doesn't match.
    /// </exception>
    public void LoadSafetensors(string path, bool strict = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var gil = new GilScope();
        var handle = NativeMethods.PyImport_ImportModule("safetensors.torch");
        if (handle == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        using var module = PyObject.FromNewReference(handle);
        using var loadModel = module.GetAttr("load_model");
        using var _ = loadModel.Call([_module, path], new Dictionary<string, object?> { ["strict"] = strict });
    }

    /// <summary>Switches dropout and batch-norm layers to inference behaviour (<c>eval()</c>).</summary>
    /// <exception cref="PythonException">The module doesn't support it, as with a <c>torch.export</c> module.</exception>
    public TorchModel Eval()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _module.GetAttr("eval");
        using var _ = fn.Call();
        return this;
    }

    /// <summary>Moves the model's parameters and buffers to <paramref name="device"/>, such as <c>cuda</c> or <c>cpu</c> (<c>to(device)</c>).</summary>
    public TorchModel To(string device)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _module.GetAttr("to");
        using var _ = fn.Call(device);
        return this;
    }

    /// <summary>Runs the model on <paramref name="inputs"/> and returns its single tensor output.</summary>
    /// <exception cref="InvalidOperationException">The model returned something other than a tensor; use <see cref="ForwardMany"/>, <see cref="ForwardDict"/> or <see cref="Call"/>.</exception>
    public PyTorchTensor Forward(params PyTorchTensor[] inputs)
    {
        using var result = Invoke(inputs);
        return ToTensor(result, "The model");
    }

    /// <summary>Runs the model and returns the tensors of a tuple or list output, in order.</summary>
    public IReadOnlyList<PyTorchTensor> ForwardMany(params PyTorchTensor[] inputs)
    {
        using var result = Invoke(inputs);
        var tensors = new List<PyTorchTensor>();
        try
        {
            foreach (var item in result.EnumerateItems())
            {
                using (item)
                {
                    tensors.Add(ToTensor(item, "An item of the model's output"));
                }
            }
        }
        catch
        {
            tensors.ForEach(t => t.Dispose());
            throw;
        }

        return tensors;
    }

    /// <summary>Runs the model and returns the tensors of a dictionary output, by key.</summary>
    public IReadOnlyDictionary<string, PyTorchTensor> ForwardDict(params PyTorchTensor[] inputs)
    {
        using var result = Invoke(inputs);
        using var itemsFn = result.GetAttr("items");
        using var items = itemsFn.Call();
        var tensors = new Dictionary<string, PyTorchTensor>(StringComparer.Ordinal);
        try
        {
            foreach (var pair in items.EnumerateItems())
            {
                using (pair)
                {
                    using var key = pair[0];
                    using var value = pair[1];
                    tensors[key.As<string>()] = ToTensor(value, $"Output '{key.As<string>()}'");
                }
            }
        }
        catch
        {
            foreach (var tensor in tensors.Values)
            {
                tensor.Dispose();
            }

            throw;
        }

        return tensors;
    }

    /// <summary>
    /// Calls the model with arbitrary arguments and returns the raw result, which the caller
    /// disposes. Honours <see cref="UseInferenceMode"/>.
    /// </summary>
    public PyObject Call(params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return Invoke(args);
    }

    /// <summary>Returns the underlying <c>torch.nn.Module</c>. Do not dispose it.</summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _module;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _module.Dispose();
    }

    private PyObject Invoke(object?[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!UseInferenceMode)
        {
            return _module.Call(args);
        }

        // Entered and exited within this call, on this thread: torch's inference mode is
        // thread-local, so it must not outlive the call or cross an await.
        using var torch = ImportTorch();
        using var modeFn = torch.GetAttr("inference_mode");
        using var mode = modeFn.Call();
        using var _ = mode.EnterContext();
        try
        {
            return _module.Call(args);
        }
        finally
        {
            mode.ExitContext();
        }
    }

    private static PyTorchTensor ToTensor(PyObject value, string what)
    {
        if (!IsTensor(value))
        {
            using var type = value.GetAttr("__class__");
            using var name = type.GetAttr("__name__");
            var typeName = name.As<string>();
            throw new InvalidOperationException(
                $"{what} returned {typeName}, not a tensor. Use ForwardMany for a tuple or list, ForwardDict for a dict, or Call for anything else.");
        }

        return PyTorchTensor.From(value);
    }

    private static bool IsTensor(PyObject value)
    {
        using var torch = ImportTorch();
        using var isTensor = torch.GetAttr("is_tensor");
        using var result = isTensor.Call(value);
        return result.As<bool>();
    }

    private static bool HasAttr(PyObject obj, string name)
    {
        using var gil = new GilScope();
        return NativeMethods.PyObject_HasAttrString(obj.Handle, name) != 0;
    }

    internal static PyObject ImportTorch()
    {
        using var gil = new GilScope();
        var torch = NativeMethods.PyImport_ImportModule("torch");
        if (torch == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Could not import torch.");
        }

        return PyObject.FromNewReference(torch);
    }
}
