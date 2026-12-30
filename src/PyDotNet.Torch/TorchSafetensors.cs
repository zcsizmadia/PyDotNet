using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Torch;

/// <summary>
/// Reads and writes named tensors in the <c>.safetensors</c> format, through the
/// <c>safetensors</c> package (<c>pip install safetensors</c>).
/// </summary>
/// <remarks>
/// A <c>.safetensors</c> file holds only tensors and a JSON header, never pickled code, so
/// loading an untrusted file can't run anything. To fill a model's weights, use
/// <see cref="TorchModel.LoadSafetensors"/>.
/// </remarks>
public static class TorchSafetensors
{
    /// <summary>
    /// Loads every tensor in the file, by name (<c>safetensors.torch.load_file</c>). Dispose
    /// each tensor.
    /// </summary>
    /// <param name="interpreter">A live interpreter.</param>
    /// <param name="path">The <c>.safetensors</c> file.</param>
    /// <param name="device">The device to load onto, such as <c>"cuda"</c>. Defaults to <c>"cpu"</c>.</param>
    /// <exception cref="PyModuleNotFoundError">The <c>safetensors</c> package isn't installed.</exception>
    public static IReadOnlyDictionary<string, PyTorchTensor> Load(PyInterpreter interpreter, string path, string device = "cpu")
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);

        using var module = interpreter.ImportModule("safetensors.torch");
        using var loadFile = module.GetAttr("load_file");
        using var loaded = loadFile.Call([path], new Dictionary<string, object?> { ["device"] = device });
        using var items = loaded.GetAttr("items");
        using var pairs = items.Call();

        var tensors = new Dictionary<string, PyTorchTensor>(StringComparer.Ordinal);
        try
        {
            foreach (var pair in pairs.EnumerateItems())
            {
                using (pair)
                {
                    using var key = pair[0];
                    using var value = pair[1];
                    tensors[key.As<string>()] = PyTorchTensor.From(value);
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
    /// Saves the tensors to a <c>.safetensors</c> file, by name
    /// (<c>safetensors.torch.save_file</c>).
    /// </summary>
    /// <param name="interpreter">A live interpreter.</param>
    /// <param name="path">The file to write.</param>
    /// <param name="tensors">The tensors, by name. Each must be contiguous, and no two may share memory.</param>
    /// <param name="metadata">Optional string metadata stored in the file's header.</param>
    /// <exception cref="PyModuleNotFoundError">The <c>safetensors</c> package isn't installed.</exception>
    public static void Save(
        PyInterpreter interpreter,
        string path,
        IReadOnlyDictionary<string, PyTorchTensor> tensors,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(tensors);

        using var module = interpreter.ImportModule("safetensors.torch");
        using var saveFile = module.GetAttr("save_file");
        using var dict = PyDict<string, PyObject>.Empty();
        foreach (var (name, tensor) in tensors)
        {
            dict.Set(name, tensor);
        }

        using var header = metadata is null ? null : PyDict<string, string>.From(metadata);
        using var _ = saveFile.Call([dict, path], new Dictionary<string, object?> { ["metadata"] = header });
    }
}
