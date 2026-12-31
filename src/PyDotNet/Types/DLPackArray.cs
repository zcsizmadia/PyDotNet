using PyDotNet.Exports;

namespace PyDotNet.Types;

/// <summary>
/// .NET memory with a shape, returned from an exported method as a DLPack array: Python
/// receives a <c>pydotnet.DLPackArray</c>, which <c>numpy.from_dlpack</c>,
/// <c>torch.from_dlpack</c> or any other DLPack consumer reads without copying.
/// </summary>
/// <remarks>
/// <para>
/// The memory is pinned when the result crosses to Python, and stays pinned until the
/// consumer's array is freed, so the method may return memory it keeps using. The array can
/// be read once: the consumer takes it over.
/// </para>
/// <code>
/// [PyExport]
/// public sealed class Images
/// {
///     public DLPackArray Load(string path)
///     {
///         float[] pixels = Decode(path);                 // height * width * 3 values
///         return DLPackArray.Create&lt;float&gt;(pixels, Height, Width, 3);
///     }
/// }
/// </code>
/// <code>
/// image = numpy.from_dlpack(images.load("cat.png"))   # shape (h, w, 3), no copy
/// </code>
/// </remarks>
public sealed class DLPackArray
{
    private readonly Func<PyObject> _export;

    private DLPackArray(Func<PyObject> export, long[] shape, TensorDataType dataType)
    {
        _export = export;
        Shape = shape;
        DataType = dataType;
    }

    /// <summary>The array's shape.</summary>
    public IReadOnlyList<long> Shape { get; }

    /// <summary>The element type.</summary>
    public TensorDataType DataType { get; }

    /// <summary>Describes <paramref name="data"/> as an array of the given shape, in row-major order.</summary>
    /// <typeparam name="T">
    /// The element type: <see langword="byte"/>, <see langword="sbyte"/>, <see langword="short"/>,
    /// <see langword="ushort"/>, <see langword="int"/>, <see langword="uint"/>,
    /// <see langword="long"/>, <see langword="ulong"/>, <see cref="Half"/>, <see langword="float"/>
    /// or <see langword="double"/>.
    /// </typeparam>
    /// <param name="data">The elements. An array converts implicitly.</param>
    /// <param name="shape">The dimensions; their product must equal the length of <paramref name="data"/>.</param>
    /// <exception cref="ArgumentException">The shape is empty or doesn't match the length.</exception>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> has no DLPack type.</exception>
    public static DLPackArray Create<T>(Memory<T> data, params long[] shape)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(shape);
        if (shape.Length == 0)
        {
            throw new ArgumentException("The shape must have at least one dimension.", nameof(shape));
        }

        var total = 1L;
        foreach (var dimension in shape)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(dimension, nameof(shape));
            total *= dimension;
        }

        if (total != data.Length)
        {
            throw new ArgumentException(
                $"The shape's product ({total}) doesn't match the length of the data ({data.Length}).", nameof(shape));
        }

        var dims = (long[])shape.Clone();
        return new DLPackArray(() => DLPackTensor.Export(data, dims), dims, DataTypeOf<T>());
    }

    /// <summary>Makes the <c>pydotnet.DLPackArray</c>. Returns a new reference. The caller holds the GIL.</summary>
    internal IntPtr ToPython()
    {
        using var capsule = _export();
        Native.NativeMethods.Py_IncRef(capsule.Handle);
        return PyExportRuntime.ToDLPackArray(capsule.Handle, Shape);
    }

    private static TensorDataType DataTypeOf<T>()
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte)) { return TensorDataType.UInt8; }
        if (typeof(T) == typeof(sbyte)) { return TensorDataType.Int8; }
        if (typeof(T) == typeof(short)) { return TensorDataType.Int16; }
        if (typeof(T) == typeof(ushort)) { return TensorDataType.UInt16; }
        if (typeof(T) == typeof(int)) { return TensorDataType.Int32; }
        if (typeof(T) == typeof(uint)) { return TensorDataType.UInt32; }
        if (typeof(T) == typeof(long)) { return TensorDataType.Int64; }
        if (typeof(T) == typeof(ulong)) { return TensorDataType.UInt64; }
        if (typeof(T) == typeof(Half)) { return TensorDataType.Float16; }
        if (typeof(T) == typeof(float)) { return TensorDataType.Float32; }
        if (typeof(T) == typeof(double)) { return TensorDataType.Float64; }

        throw new NotSupportedException($"Type '{typeof(T).Name}' has no DLPack element type.");
    }
}
