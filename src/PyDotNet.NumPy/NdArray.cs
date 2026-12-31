using System.Collections.Generic;

using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.NumPy.Internal;
using PyDotNet.Types;

namespace PyDotNet.NumPy;

/// <summary>
/// Wraps a NumPy <c>ndarray</c>, providing zero-copy span access via DLPack,
/// typed array operations, and async reducers that release the GIL during computation.
/// </summary>
/// <remarks>
/// <para>
/// Instances are created by <see cref="NumpyModule"/> factory methods or by arithmetic
/// operators and array methods that return new arrays. Each instance owns its Python
/// reference and must be disposed when no longer needed.
/// </para>
/// <para>
/// <see cref="AsSpan{T}"/> and <see cref="AsReadOnlySpan{T}"/> provide zero-copy access
/// to the underlying C-contiguous CPU memory via DLPack. Non-contiguous arrays (e.g. after
/// <see cref="Transpose"/>) will throw; call <see cref="Flatten"/> or <see cref="Copy"/>
/// first to obtain a contiguous copy.
/// </para>
/// <para>
/// This type is not thread-safe. Do not share a single <see cref="NdArray"/> across threads
/// without external synchronization.
/// </para>
/// <para>
/// <b>Python API coverage:</b> ~45 <c>ndarray</c> methods and ~40 top-level <c>numpy</c> functions
/// are wrapped across <see cref="NdArray"/> and <see cref="NumpyModule"/> (~85 wrappers total).
/// The wrapped surface covers shape metadata, zero-copy span/DLPack access, reshape/transpose/flatten/squeeze,
/// reductions (<c>sum</c>, <c>mean</c>, <c>std</c>, <c>var</c>, <c>min</c>, <c>max</c>) with axis and async overloads,
/// indexing helpers (<c>argmin</c>, <c>argmax</c>, <c>argsort</c>), sorting (<c>sort</c>/<c>sorted</c>),
/// cumulative ops (<c>cumsum</c>, <c>cumprod</c>), element-wise math (<c>abs</c>, <c>sqrt</c>, <c>square</c>,
/// <c>exp</c>, <c>log</c>, <c>log2</c>, <c>log10</c>, <c>power</c>), conditional selection (<c>where</c>),
/// rounding and filling, binary ops and C#-operator overloads, <c>dot</c>/<c>matmul</c>,
/// array building (<c>zeros</c>, <c>ones</c>, <c>arange</c>, <c>linspace</c>, <c>eye</c>, <c>full</c>),
/// zero-copy import from <c>Memory&lt;T&gt;</c>/<c>Span&lt;T&gt;</c>, structural ops
/// (<c>stack</c>/<c>concatenate</c>/<c>expand_dims</c>/<c>broadcast_to</c>/<c>tile</c>/<c>pad</c>),
/// and set-like ops (<c>unique</c>).
/// Indexing covers slicing by <see cref="Range"/>, <c>take</c>, boolean masks and single elements;
/// notable gaps include <c>fft.*</c>, stepped slices and integer-array (fancy) indexing on several axes.
/// </para>
/// </remarks>
public sealed class NdArray : IDisposable
{
    private readonly PyObject _obj;
    private DLPackTensor? _dlpack;
    private bool _disposed;

    /// <summary>Creates an <see cref="NdArray"/> that takes ownership of <paramref name="obj"/>.</summary>
    internal NdArray(PyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        _obj = obj;
    }

    /// <summary>Exposes the underlying Python object within the assembly (used by <see cref="NumpyModule"/>).</summary>
    internal PyObject PyObject => _obj;

    // ── DLPack lazy init ──────────────────────────────────────────────────

    private DLPackTensor EnsureDLPack()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _dlpack ??= DLPackTensor.From(_obj);
        return _dlpack;
    }

    // ── Metadata ──────────────────────────────────────────────────────────
    //
    // Read from the array's own attributes rather than through DLPack, which refuses
    // read-only arrays (every BroadcastTo result), datetime64, structured and object dtypes,
    // and non-native byte order. Those arrays have a shape and a dtype all the same.

    /// <summary>Shape of the array (number of elements per dimension).</summary>
    public IReadOnlyList<long> Shape => Meta().Shape;

    /// <summary>Number of dimensions (0 for scalar, 1 for 1-D, etc.).</summary>
    public int Rank => Meta().Shape.Length;

    /// <summary>Total number of elements across all dimensions.</summary>
    public long ElementCount
    {
        get
        {
            var count = 1L;
            foreach (var dim in Meta().Shape)
            {
                count *= dim;
            }

            return count;
        }
    }

    /// <summary>
    /// NumPy element data type, or <see cref="NumpyDType.Unknown"/> for the ones the enum
    /// doesn't name (datetime64, structured, object, strings).
    /// </summary>
    public NumpyDType DType => Meta().DType;

    /// <summary><see langword="true"/> when the array resides on a GPU (e.g. CuPy).</summary>
    public bool IsOnGpu => Meta().IsOnGpu;

    /// <summary><see langword="true"/> when the array has C-contiguous (row-major) layout.</summary>
    public bool IsContiguous => Meta().IsContiguous;

    private Metadata? _meta;

    private Metadata Meta()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _meta ??= Metadata.Read(_obj);
    }

    private sealed class Metadata
    {
        public required long[] Shape { get; init; }

        public required NumpyDType DType { get; init; }

        public required bool IsContiguous { get; init; }

        public required bool IsOnGpu { get; init; }

        public static Metadata Read(PyObject array)
        {
            using var shape = array.GetAttr("shape");
            var dims = new long[shape.Length];
            for (var i = 0; i < dims.Length; i++)
            {
                using var dim = shape[(long)i];
                dims[i] = dim.As<long>();
            }

            using var dtype = array.GetAttr("dtype");
            using var name = dtype.GetAttr("name");
            using var flags = array.GetAttr("flags");
            using var contiguous = flags.GetAttr("c_contiguous");

            return new Metadata
            {
                Shape = dims,
                DType = NumpyDTypeHelper.FromNumpyName(name.As<string>()),
                IsContiguous = contiguous.As<bool>(),
                IsOnGpu = HasCudaInterface(array),
            };
        }

        // CuPy and other GPU arrays expose __cuda_array_interface__; NumPy arrays don't.
        private static bool HasCudaInterface(PyObject array)
        {
            try
            {
                using var cuda = array.GetAttr("__cuda_array_interface__");
                return true;
            }
            catch (PythonException)
            {
                return false;
            }
        }
    }

    // ── Zero-copy span access ─────────────────────────────────────────────

    /// <summary>
    /// Returns a <see cref="Span{T}"/> directly into the array's CPU memory.
    /// </summary>
    /// <remarks>
    /// The span is only valid while this <see cref="NdArray"/> is alive and undisposed.
    /// The array must be C-contiguous and writeable; call <see cref="Flatten"/> or
    /// <see cref="Copy"/> first if <see cref="IsContiguous"/> is <see langword="false"/> or the
    /// array is read-only (NumPy won't export a read-only array over DLPack).
    /// </remarks>
    /// <typeparam name="T">Unmanaged element type matching the array's <see cref="DType"/>.</typeparam>
    /// <exception cref="InvalidOperationException">Array is on GPU or non-contiguous.</exception>
    public Span<T> AsSpan<T>()
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return EnsureDLPack().AsSpan<T>();
    }

    /// <summary>
    /// Returns a <see cref="ReadOnlySpan{T}"/> directly into the array's CPU memory.
    /// See <see cref="AsSpan{T}"/> for lifetime and contiguity requirements.
    /// </summary>
    /// <typeparam name="T">Unmanaged element type matching the array's <see cref="DType"/>.</typeparam>
    public ReadOnlySpan<T> AsReadOnlySpan<T>()
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return EnsureDLPack().AsSpan<T>();
    }

    /// <summary>Copies all elements into a new managed array.</summary>
    /// <typeparam name="T">Unmanaged element type matching the array's <see cref="DType"/>.</typeparam>
    public T[] ToArray<T>()
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsContiguous || !IsWriteable())
        {
            // A strided view (a slice, a transpose): copy it into C order first, since the
            // result is a copy anyway. AsSpan can't do this and refuses instead. A read-only
            // array (a broadcast, np.frombuffer, writeable=False) is copied too: NumPy won't
            // export one over DLPack.
            using var copyFn = _obj.GetAttr("copy");
            using var contiguous = new NdArray(copyFn.Call([], new Dictionary<string, object?> { ["order"] = "C" }));
            return contiguous.ToArray<T>();
        }

        return EnsureDLPack().ToArray<T>();
    }

    // Read each time, not cached with the metadata: setflags(write=...) can change it.
    private bool IsWriteable()
    {
        using var flags = _obj.GetAttr("flags");
        using var writeable = flags.GetAttr("writeable");
        return writeable.As<bool>();
    }

    // ── Indexing ──────────────────────────────────────────────────────────

    /// <summary>
    /// A view of the array cut by one <see cref="Range"/> per leading axis, like
    /// <c>a[1:3, :, -2:]</c>: <c>a.Slice(1..3, .., ^2..)</c>. Axes not given are kept whole.
    /// </summary>
    /// <remarks>
    /// The view shares memory with this array, so writes through either show in both; it is
    /// usually not contiguous, so <see cref="AsSpan{T}"/> refuses it, while
    /// <see cref="ToArray{T}"/> copies it. Ranges follow .NET rules: one outside an axis
    /// throws instead of being clamped as NumPy would.
    /// </remarks>
    /// <exception cref="ArgumentException">More ranges than the array has axes.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A range falls outside its axis.</exception>
    public NdArray Slice(params Range[] ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var shape = Shape;
        if (ranges.Length > shape.Count)
        {
            throw new ArgumentException($"{ranges.Length} ranges given for an array with {shape.Count} axes.", nameof(ranges));
        }

        using var key = SliceKey(ranges, shape);
        using var fn = _obj.GetAttr("__getitem__");
        return new NdArray(fn.Call(key));
    }

    /// <summary>
    /// The elements at <paramref name="indices"/> (<c>a.take(indices, axis=axis)</c>): along
    /// <paramref name="axis"/>, or from the flattened array when it is <see langword="null"/>.
    /// Indices may repeat and be negative; the result is a copy.
    /// </summary>
    public NdArray Take(long[] indices, int? axis = null)
    {
        ArgumentNullException.ThrowIfNull(indices);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("take");
        return new NdArray(fn.Call([indices], new Dictionary<string, object?> { ["axis"] = axis }));
    }

    /// <summary>
    /// The single element at <paramref name="index"/>, one position per axis
    /// (<c>a[i, j].item()</c>); negative positions count from the end.
    /// </summary>
    /// <exception cref="ArgumentException">The number of positions isn't the number of axes.</exception>
    public T GetItem<T>(params long[] index)
    {
        using var key = ElementKey(index);
        using var fn = _obj.GetAttr("__getitem__");
        using var scalar = fn.Call(key);
        using var itemFn = scalar.GetAttr("item");
        using var value = itemFn.Call();
        return value.As<T>();
    }

    /// <summary>
    /// Sets the single element at <paramref name="index"/> (<c>a[i, j] = value</c>), converted
    /// to the array's dtype.
    /// </summary>
    /// <exception cref="ArgumentException">The number of positions isn't the number of axes.</exception>
    public void SetItem<T>(T value, params long[] index)
    {
        using var key = ElementKey(index);
        using var fn = _obj.GetAttr("__setitem__");
        using var _ = fn.Call(key, value);
    }

    private PyObject ElementKey(long[] index)
    {
        ArgumentNullException.ThrowIfNull(index);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var axes = Shape.Count;
        if (index.Length != axes)
        {
            throw new ArgumentException($"{index.Length} positions given for an array with {axes} axes.", nameof(index));
        }

        using var gil = new GilScope();
        var tuple = NewTuple(index.Length);
        for (var i = 0; i < index.Length; i++)
        {
            SetTupleItem(tuple, i, NativeMethods.PyLong_FromLongLong(index[i]));
        }

        return PyObject.FromNewReference(tuple);
    }

    private static PyObject SliceKey(Range[] ranges, IReadOnlyList<long> shape)
    {
        using var gil = new GilScope();
        var tuple = NewTuple(ranges.Length);
        for (var i = 0; i < ranges.Length; i++)
        {
            if (shape[i] > int.MaxValue)
            {
                NativeMethods.Py_DecRef(tuple);
                throw new ArgumentOutOfRangeException(nameof(ranges), $"Axis {i} is too long to slice with a Range.");
            }

            (int offset, int length) bounds;
            try
            {
                bounds = ranges[i].GetOffsetAndLength((int)shape[i]);
            }
            catch (ArgumentOutOfRangeException)
            {
                NativeMethods.Py_DecRef(tuple);
                throw new ArgumentOutOfRangeException(nameof(ranges), ranges[i], $"Range {ranges[i]} is outside axis {i}, which has {shape[i]} elements.");
            }

            var start = NativeMethods.PyLong_FromLongLong(bounds.offset);
            var stop = NativeMethods.PyLong_FromLongLong(bounds.offset + bounds.length);
            var slice = NativeMethods.PySlice_New(start, stop, IntPtr.Zero);
            NativeMethods.Py_DecRef(start);
            NativeMethods.Py_DecRef(stop);
            SetTupleItem(tuple, i, slice);
        }

        return PyObject.FromNewReference(tuple);
    }

    private static IntPtr NewTuple(int length)
    {
        var tuple = NativeMethods.PyTuple_New(length);
        if (tuple == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return tuple;
    }

    // PyTuple_SetItem steals the item's reference, also when it fails.
    private static void SetTupleItem(IntPtr tuple, int position, IntPtr item)
    {
        if (item == IntPtr.Zero || NativeMethods.PyTuple_SetItem(tuple, position, item) != 0)
        {
            NativeMethods.Py_DecRef(tuple);
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Could not build an index tuple.");
        }
    }

    // ── Array methods ─────────────────────────────────────────────────────

    /// <summary>Returns a view of the array with the given shape.</summary>
    /// <param name="shape">New dimensions; product must equal <see cref="ElementCount"/>.</param>
    public NdArray Reshape(params long[] shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var args = new object?[] { shape };
        using var fn = _obj.GetAttr("reshape");
        return new NdArray(fn.Call(args));
    }

    /// <summary>
    /// Returns the array with axes transposed. The result is typically non-contiguous;
    /// call <see cref="Copy"/> or <see cref="Flatten"/> before using <see cref="AsSpan{T}"/>.
    /// </summary>
    public NdArray Transpose()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("transpose");
        return new NdArray(fn.Call());
    }

    /// <summary>Returns a C-contiguous 1-D copy of the array.</summary>
    public NdArray Flatten()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("flatten");
        return new NdArray(fn.Call());
    }

    /// <summary>Returns a view with all size-1 dimensions removed.</summary>
    public NdArray Squeeze()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("squeeze");
        return new NdArray(fn.Call());
    }

    /// <summary>Returns a C-contiguous copy of the array.</summary>
    public NdArray Copy()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("copy");
        return new NdArray(fn.Call());
    }

    /// <summary>Returns a copy of the array cast to <paramref name="dtype"/>.</summary>
    public NdArray AsType(NumpyDType dtype)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var dtypeStr = NumpyDTypeHelper.ToNumpyString(dtype);
        using var fn = _obj.GetAttr("astype");
        return new NdArray(fn.Call(dtypeStr));
    }

    /// <summary>Clamps all elements to the range [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public NdArray Clip(double min, double max)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("clip");
        return new NdArray(fn.Call(min, max));
    }

    /// <summary>Computes the dot product with <paramref name="other"/>.</summary>
    public NdArray Dot(NdArray other)
    {
        ArgumentNullException.ThrowIfNull(other);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("dot");
        return new NdArray(fn.Call(other._obj));
    }

    /// <summary>Matrix multiplication (<c>@</c> operator) with <paramref name="other"/>.</summary>
    public NdArray MatMul(NdArray other)
    {
        ArgumentNullException.ThrowIfNull(other);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("__matmul__");
        return new NdArray(fn.Call(other._obj));
    }

    // ── Scalar reducers ───────────────────────────────────────────────────

    /// <summary>Returns the sum of all elements as <see cref="double"/>.</summary>
    public double Sum()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("sum");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>
    /// The sum of all elements as <typeparamref name="T"/>, such as <see langword="long"/> for an
    /// int64 array (<c>a.sum().item()</c>), exact where <see cref="Sum()"/> rounds through
    /// <see langword="double"/>: integer sums above 2^53 lose precision there.
    /// </summary>
    /// <typeparam name="T">A numeric type that holds the sum, such as <see langword="long"/>, <see langword="ulong"/> or <see langword="double"/>.</typeparam>
    public T Sum<T>()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("sum");
        using var scalar = fn.Call();
        using var item = scalar.GetAttr("item");
        using var value = item.Call();
        return value.As<T>();
    }

    /// <summary>Returns the arithmetic mean of all elements.</summary>
    public double Mean()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("mean");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the standard deviation of all elements.</summary>
    public double Std()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("std");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the minimum value across all elements.</summary>
    public double Min()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("min");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the maximum value across all elements.</summary>
    public double Max()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("max");
        using var result = fn.Call();
        return result.As<double>();
    }

    // ── Axis reducers (return NdArray) ────────────────────────────────────

    /// <summary>Returns the sum along the given <paramref name="axis"/>.</summary>
    public NdArray SumAxis(int axis)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?> { ["axis"] = (long)axis };
        using var fn = _obj.GetAttr("sum");
        return new NdArray(fn.Call(Array.Empty<object?>(), kwargs));
    }

    /// <summary>Returns the mean along the given <paramref name="axis"/>.</summary>
    public NdArray MeanAxis(int axis)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?> { ["axis"] = (long)axis };
        using var fn = _obj.GetAttr("mean");
        return new NdArray(fn.Call(Array.Empty<object?>(), kwargs));
    }

    /// <summary>Returns the variance of all elements.</summary>
    public double Var()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("var");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the variance along the given <paramref name="axis"/>.</summary>
    public NdArray VarAxis(int axis)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?> { ["axis"] = (long)axis };
        using var fn = _obj.GetAttr("var");
        return new NdArray(fn.Call(Array.Empty<object?>(), kwargs));
    }

    /// <summary>Returns the standard deviation along the given <paramref name="axis"/>.</summary>
    public NdArray StdAxis(int axis)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?> { ["axis"] = (long)axis };
        using var fn = _obj.GetAttr("std");
        return new NdArray(fn.Call(Array.Empty<object?>(), kwargs));
    }

    /// <summary>
    /// The sum along <paramref name="axis"/> (<c>sum(axis, keepdims)</c>); with
    /// <paramref name="keepDims"/> the reduced axis stays as length 1, so the result broadcasts
    /// against this array.
    /// </summary>
    public NdArray SumAxis(int axis, bool keepDims) => Reduce("sum", axis, keepDims);

    /// <summary>The mean along <paramref name="axis"/>, optionally keeping it as length 1 (<c>mean(axis, keepdims)</c>).</summary>
    public NdArray MeanAxis(int axis, bool keepDims) => Reduce("mean", axis, keepDims);

    /// <summary>The variance along <paramref name="axis"/>, optionally keeping it as length 1 (<c>var(axis, keepdims)</c>).</summary>
    public NdArray VarAxis(int axis, bool keepDims) => Reduce("var", axis, keepDims);

    /// <summary>The standard deviation along <paramref name="axis"/>, optionally keeping it as length 1 (<c>std(axis, keepdims)</c>).</summary>
    public NdArray StdAxis(int axis, bool keepDims) => Reduce("std", axis, keepDims);

    /// <summary>The minimum along <paramref name="axis"/>, optionally keeping it as length 1 (<c>min(axis, keepdims)</c>).</summary>
    public NdArray MinAxis(int axis, bool keepDims = false) => Reduce("min", axis, keepDims);

    /// <summary>The maximum along <paramref name="axis"/>, optionally keeping it as length 1 (<c>max(axis, keepdims)</c>).</summary>
    public NdArray MaxAxis(int axis, bool keepDims = false) => Reduce("max", axis, keepDims);

    /// <summary>
    /// The index of the minimum along <paramref name="axis"/> (<c>argmin(axis, keepdims)</c>), as
    /// int64; the positions are within that axis, not flat.
    /// </summary>
    public NdArray ArgMinAxis(int axis, bool keepDims = false) => Reduce("argmin", axis, keepDims);

    /// <summary>
    /// The index of the maximum along <paramref name="axis"/> (<c>argmax(axis, keepdims)</c>), as
    /// int64; the positions are within that axis, not flat.
    /// </summary>
    public NdArray ArgMaxAxis(int axis, bool keepDims = false) => Reduce("argmax", axis, keepDims);

    /// <summary>The running sum along <paramref name="axis"/> (<c>cumsum(axis)</c>), the same shape as this array.</summary>
    public NdArray CumsumAxis(int axis) => Reduce("cumsum", axis, keepDims: null);

    /// <summary>The running product along <paramref name="axis"/> (<c>cumprod(axis)</c>), the same shape as this array.</summary>
    public NdArray CumprodAxis(int axis) => Reduce("cumprod", axis, keepDims: null);

    private NdArray Reduce(string method, int axis, bool? keepDims)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var kwargs = new Dictionary<string, object?> { ["axis"] = (long)axis };
        if (keepDims is { } keep)
        {
            kwargs["keepdims"] = keep;
        }

        using var fn = _obj.GetAttr(method);
        if (method is not ("argmin" or "argmax"))
        {
            return new NdArray(fn.Call([], kwargs));
        }

        // argmin/argmax return intp, which is int32 on some platforms; callers read int64.
        using var indices = fn.Call([], kwargs);
        using var astype = indices.GetAttr("astype");
        return new NdArray(astype.Call("int64"));
    }

    /// <summary>Returns the flat index of the minimum element.</summary>
    public long ArgMin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("argmin");
        using var result = fn.Call();
        return result.As<long>();
    }

    /// <summary>Returns the flat index of the maximum element.</summary>
    public long ArgMax()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("argmax");
        using var result = fn.Call();
        return result.As<long>();
    }

    /// <summary>Returns the indices that would sort the array along the last axis.</summary>
    public NdArray ArgSort()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("argsort");
        return new NdArray(fn.Call());
    }

    /// <summary>Returns a sorted copy of the array (ascending, last axis).</summary>
    public NdArray Sorted()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var copy = Copy(); // copy owns reference; no 'using' — we'll return it
        using var fn = copy._obj.GetAttr("sort");
        using var _ = fn.Call(); // in-place sort on the copy; returns None
        return copy;
    }

    /// <summary>
    /// Returns the cumulative sum of the elements along the flattened array.
    /// Equivalent to <c>ndarray.cumsum()</c>.
    /// </summary>
    public NdArray Cumsum()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("cumsum");
        return new NdArray(fn.Call());
    }

    /// <summary>
    /// Returns the cumulative product of the elements along the flattened array.
    /// Equivalent to <c>ndarray.cumprod()</c>.
    /// </summary>
    public NdArray Cumprod()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("cumprod");
        return new NdArray(fn.Call());
    }

    /// <summary>
    /// Returns an array with each element rounded to <paramref name="decimals"/> decimal places.
    /// Equivalent to <c>ndarray.round(decimals)</c>.
    /// </summary>
    public NdArray Round(int decimals = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("round");
        return new NdArray(fn.Call((long)decimals));
    }

    /// <summary>
    /// Fills the array in-place with <paramref name="value"/>.
    /// Equivalent to <c>ndarray.fill(value)</c>.
    /// </summary>
    public void Fill(double value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("fill");
        using var _ = fn.Call(value);
    }

    // ── Async reducers ────────────────────────────────────────────────────

    /// <summary>
    /// Asynchronously computes the sum of all elements on the thread pool.
    /// NumPy releases the GIL inside its reduction loops, so reductions over several arrays
    /// can overlap. <paramref name="ct"/> only cancels a reduction that hasn't started.
    /// </summary>
    public Task<double> SumAsync(CancellationToken ct = default) => Task.Run(Sum, ct);

    /// <summary>Asynchronously computes the arithmetic mean of all elements.</summary>
    public Task<double> MeanAsync(CancellationToken ct = default) => Task.Run(Mean, ct);

    /// <summary>Asynchronously computes the standard deviation of all elements.</summary>
    public Task<double> StdAsync(CancellationToken ct = default) => Task.Run(Std, ct);

    /// <summary>Asynchronously returns the minimum value across all elements.</summary>
    public Task<double> MinAsync(CancellationToken ct = default) => Task.Run(Min, ct);

    /// <summary>Asynchronously returns the maximum value across all elements.</summary>
    public Task<double> MaxAsync(CancellationToken ct = default) => Task.Run(Max, ct);

    // ── Arithmetic operators (NdArray × NdArray) ──────────────────────────

    /// <summary>Element-wise addition.</summary>
    public static NdArray operator +(NdArray a, NdArray b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using var fn = a._obj.GetAttr("__add__");
        return new NdArray(fn.Call(b._obj));
    }

    /// <summary>Element-wise subtraction.</summary>
    public static NdArray operator -(NdArray a, NdArray b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using var fn = a._obj.GetAttr("__sub__");
        return new NdArray(fn.Call(b._obj));
    }

    /// <summary>Element-wise multiplication.</summary>
    public static NdArray operator *(NdArray a, NdArray b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using var fn = a._obj.GetAttr("__mul__");
        return new NdArray(fn.Call(b._obj));
    }

    /// <summary>Element-wise division.</summary>
    public static NdArray operator /(NdArray a, NdArray b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        using var fn = a._obj.GetAttr("__truediv__");
        return new NdArray(fn.Call(b._obj));
    }

    /// <summary>Element-wise negation.</summary>
    public static NdArray operator -(NdArray a)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var fn = a._obj.GetAttr("__neg__");
        return new NdArray(fn.Call());
    }

    // ── Arithmetic operators (NdArray × scalar) ───────────────────────────

    /// <summary>Adds scalar <paramref name="s"/> to every element.</summary>
    public static NdArray operator +(NdArray a, double s)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var fn = a._obj.GetAttr("__add__");
        return new NdArray(fn.Call(s));
    }

    /// <summary>Adds scalar <paramref name="s"/> to every element (commutative).</summary>
    public static NdArray operator +(double s, NdArray a) => a + s;

    /// <summary>Subtracts scalar <paramref name="s"/> from every element.</summary>
    public static NdArray operator -(NdArray a, double s)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var fn = a._obj.GetAttr("__sub__");
        return new NdArray(fn.Call(s));
    }

    /// <summary>Multiplies every element by scalar <paramref name="s"/>.</summary>
    public static NdArray operator *(NdArray a, double s)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var fn = a._obj.GetAttr("__mul__");
        return new NdArray(fn.Call(s));
    }

    /// <summary>Multiplies every element by scalar <paramref name="s"/> (commutative).</summary>
    public static NdArray operator *(double s, NdArray a) => a * s;

    /// <summary>Divides every element by scalar <paramref name="s"/>.</summary>
    public static NdArray operator /(NdArray a, double s)
    {
        ArgumentNullException.ThrowIfNull(a);
        using var fn = a._obj.GetAttr("__truediv__");
        return new NdArray(fn.Call(s));
    }

    // ── Comparisons and boolean masks ─────────────────────────────────────
    //
    // Comparisons are named methods rather than operators: C# == and != on a reference type
    // mean reference equality, and overloading them to return an array would break that.

    /// <summary>Element-wise <c>a &gt; other</c>; a <c>bool</c> array.</summary>
    public NdArray Greater(NdArray other) => Binary("__gt__", other);

    /// <summary>Element-wise <c>a &gt; value</c>; a <c>bool</c> array.</summary>
    public NdArray Greater(double value) => Binary("__gt__", value);

    /// <summary>Element-wise <c>a &gt;= other</c>; a <c>bool</c> array.</summary>
    public NdArray GreaterOrEqual(NdArray other) => Binary("__ge__", other);

    /// <summary>Element-wise <c>a &gt;= value</c>; a <c>bool</c> array.</summary>
    public NdArray GreaterOrEqual(double value) => Binary("__ge__", value);

    /// <summary>Element-wise <c>a &lt; other</c>; a <c>bool</c> array.</summary>
    public NdArray Less(NdArray other) => Binary("__lt__", other);

    /// <summary>Element-wise <c>a &lt; value</c>; a <c>bool</c> array.</summary>
    public NdArray Less(double value) => Binary("__lt__", value);

    /// <summary>Element-wise <c>a &lt;= other</c>; a <c>bool</c> array.</summary>
    public NdArray LessOrEqual(NdArray other) => Binary("__le__", other);

    /// <summary>Element-wise <c>a &lt;= value</c>; a <c>bool</c> array.</summary>
    public NdArray LessOrEqual(double value) => Binary("__le__", value);

    /// <summary>Element-wise <c>a == other</c> (<c>numpy.equal</c>); a <c>bool</c> array.</summary>
    public NdArray Equal(NdArray other) => Binary("__eq__", other);

    /// <summary>Element-wise <c>a == value</c>; a <c>bool</c> array.</summary>
    public NdArray Equal(double value) => Binary("__eq__", value);

    /// <summary>Element-wise <c>a != other</c> (<c>numpy.not_equal</c>); a <c>bool</c> array.</summary>
    public NdArray NotEqual(NdArray other) => Binary("__ne__", other);

    /// <summary>Element-wise <c>a != value</c>; a <c>bool</c> array.</summary>
    public NdArray NotEqual(double value) => Binary("__ne__", value);

    /// <summary>
    /// Element-wise AND (<c>a &amp; b</c>): logical AND for <c>bool</c> masks, bitwise for
    /// integers.
    /// </summary>
    public NdArray BitwiseAnd(NdArray other) => Binary("__and__", other);

    /// <summary>
    /// Element-wise OR (<c>a | b</c>): logical OR for <c>bool</c> masks, bitwise for integers.
    /// </summary>
    public NdArray BitwiseOr(NdArray other) => Binary("__or__", other);

    /// <summary>
    /// Element-wise NOT (<c>~a</c>): logical NOT for a <c>bool</c> mask, bitwise complement
    /// for integers.
    /// </summary>
    public NdArray OnesComplement()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("__invert__");
        return new NdArray(fn.Call());
    }

    /// <summary>Element-wise AND of two masks; see <see cref="BitwiseAnd"/>.</summary>
    public static NdArray operator &(NdArray left, NdArray right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.BitwiseAnd(right);
    }

    /// <summary>Element-wise OR of two masks; see <see cref="BitwiseOr"/>.</summary>
    public static NdArray operator |(NdArray left, NdArray right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.BitwiseOr(right);
    }

    /// <summary>Element-wise NOT of a mask; see <see cref="OnesComplement"/>.</summary>
    public static NdArray operator ~(NdArray operand)
    {
        ArgumentNullException.ThrowIfNull(operand);
        return operand.OnesComplement();
    }

    /// <summary>Whether any element is true (non-zero) (<c>a.any()</c>).</summary>
    public bool Any()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("any");
        using var result = fn.Call();
        return result.As<bool>();
    }

    /// <summary>Whether every element is true (non-zero) (<c>a.all()</c>).</summary>
    public bool All()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("all");
        using var result = fn.Call();
        return result.As<bool>();
    }

    /// <summary>The number of true (non-zero) elements (<c>numpy.count_nonzero</c>).</summary>
    public long CountNonzero()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var asType = _obj.GetAttr("astype");
        using var asBool = asType.Call("bool");
        using var sum = asBool.GetAttr("sum");
        using var result = sum.Call();
        return result.As<long>();
    }

    /// <summary>
    /// The elements where <paramref name="mask"/> is true (<c>a[mask]</c>), as a new 1-D
    /// array in row-major order.
    /// </summary>
    /// <param name="mask">A <c>bool</c> array of the same shape, e.g. from <see cref="Greater(double)"/>.</param>
    public NdArray Select(NdArray mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("__getitem__");
        return new NdArray(fn.Call(mask._obj));
    }

    /// <summary>
    /// Sets the elements where <paramref name="mask"/> is true to <paramref name="value"/>
    /// (<c>a[mask] = value</c>), in place. The array must be writable.
    /// </summary>
    /// <param name="mask">A <c>bool</c> array of the same shape.</param>
    /// <param name="value">The value to assign.</param>
    public void SetWhere(NdArray mask, double value)
    {
        ArgumentNullException.ThrowIfNull(mask);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("__setitem__");
        using var _ = fn.Call(mask._obj, value);
    }

    private NdArray Binary(string dunder, NdArray other)
    {
        ArgumentNullException.ThrowIfNull(other);
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr(dunder);
        return new NdArray(fn.Call(other._obj));
    }

    private NdArray Binary(string dunder, double value)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr(dunder);
        return new NdArray(fn.Call(value));
    }

    // ── Interop ───────────────────────────────────────────────────────────

    /// <summary>
    /// Wraps a <c>numpy.ndarray</c> returned by raw Python calls, taking a new reference; the
    /// caller still owns <paramref name="obj"/> and disposes it as before.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="obj"/> is not a <c>numpy.ndarray</c>.</exception>
    public static NdArray FromPyObject(PyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);

        using var gil = new GilScope();
        if (NativeMethods.PyObject_HasAttrString(obj.Handle, "__array_interface__") == 0
            || NativeMethods.PyObject_HasAttrString(obj.Handle, "dtype") == 0
            || NativeMethods.PyObject_HasAttrString(obj.Handle, "ndim") == 0)
        {
            throw new ArgumentException("The object is not a numpy.ndarray.", nameof(obj));
        }

        NativeMethods.Py_IncRef(obj.Handle);
        return new NdArray(PyObject.FromNewReference(obj.Handle));
    }

    /// <summary>NumPy's representation of the array (<c>repr(a)</c>), such as <c>array([1., 2.])</c>.</summary>
    public override string ToString()
    {
        if (_disposed)
        {
            return "NdArray (disposed)";
        }

        using var gil = new GilScope();
        var repr = NativeMethods.PyObject_Repr(_obj.Handle);
        if (repr == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return nameof(NdArray);
        }

        using var text = PyObject.FromNewReference(repr);
        return text.As<string>();
    }

    /// <summary>
    /// Returns the underlying Python ndarray object for use in raw PyDotNet API calls.
    /// The returned object shares the lifetime of this <see cref="NdArray"/>; do not dispose it.
    /// </summary>
    public PyObject AsPyObject()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _obj;
    }

    // ── IDisposable ───────────────────────────────────────────────────────

    /// <summary>
    /// Releases the DLPack tensor (if acquired) and the Python ndarray reference.
    /// Safe to call multiple times.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Dispose DLPack first: it notifies NumPy we are done before we release the array ref.
        _dlpack?.Dispose();
        _obj.Dispose();
    }
}
