using PyDotNet.Runtime;

namespace PyDotNet.Torch;

/// <summary>
/// Queries and housekeeping for torch's devices: CUDA and Apple MPS availability, device
/// count, synchronisation and the CUDA memory cache.
/// </summary>
/// <remarks>
/// On a machine without CUDA the CUDA members report <see langword="false"/> or zero and the
/// housekeeping calls do nothing, so the same code runs on CPU-only machines.
/// </remarks>
public static class TorchDevice
{
    /// <summary>Whether a CUDA GPU can be used (<c>torch.cuda.is_available()</c>).</summary>
    public static bool IsCudaAvailable(PyInterpreter interpreter) => Cuda<bool>(interpreter, "is_available");

    /// <summary>The number of CUDA GPUs (<c>torch.cuda.device_count()</c>), zero without CUDA.</summary>
    public static int CudaDeviceCount(PyInterpreter interpreter) => Cuda<int>(interpreter, "device_count");

    /// <summary>Whether Apple's Metal (MPS) backend can be used (<c>torch.backends.mps.is_available()</c>).</summary>
    public static bool IsMpsAvailable(PyInterpreter interpreter)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        using var mps = interpreter.ImportModule("torch.backends.mps");
        using var result = mps.Call("is_available");
        return result.As<bool>();
    }

    /// <summary>
    /// The best available device name: <c>cuda</c>, then <c>mps</c>, then <c>cpu</c>; pass it to
    /// <see cref="TorchModel.To"/> or <see cref="PyTorchTensor.To"/>.
    /// </summary>
    public static string GetDefaultDevice(PyInterpreter interpreter)
        => IsCudaAvailable(interpreter) ? "cuda" : IsMpsAvailable(interpreter) ? "mps" : "cpu";

    /// <summary>
    /// Waits for all queued work on the CUDA device to finish (<c>torch.cuda.synchronize()</c>),
    /// for accurate timing. Does nothing without CUDA.
    /// </summary>
    public static void Synchronize(PyInterpreter interpreter)
    {
        if (IsCudaAvailable(interpreter))
        {
            Cuda<object?>(interpreter, "synchronize");
        }
    }

    /// <summary>
    /// Releases cached, unused GPU memory back to the driver (<c>torch.cuda.empty_cache()</c>).
    /// Memory still held by live tensors isn't freed: dispose them first. Does nothing without CUDA.
    /// </summary>
    public static void EmptyCache(PyInterpreter interpreter)
    {
        if (IsCudaAvailable(interpreter))
        {
            Cuda<object?>(interpreter, "empty_cache");
        }
    }

    /// <summary>Bytes held by live tensors on CUDA device <paramref name="device"/> (<c>torch.cuda.memory_allocated</c>); zero without CUDA.</summary>
    public static long CudaMemoryAllocated(PyInterpreter interpreter, int device = 0)
        => IsCudaAvailable(interpreter) ? Cuda<long>(interpreter, "memory_allocated", device) : 0;

    /// <summary>Bytes reserved by torch's caching allocator on CUDA device <paramref name="device"/> (<c>torch.cuda.memory_reserved</c>); zero without CUDA.</summary>
    public static long CudaMemoryReserved(PyInterpreter interpreter, int device = 0)
        => IsCudaAvailable(interpreter) ? Cuda<long>(interpreter, "memory_reserved", device) : 0;

    private static T Cuda<T>(PyInterpreter interpreter, string function, params object?[] args)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        using var cuda = interpreter.ImportModule("torch.cuda");
        using var fn = cuda.GetAttr(function);
        using var result = fn.Call(args);
        return typeof(T) == typeof(object) ? default! : result.As<T>();
    }
}
