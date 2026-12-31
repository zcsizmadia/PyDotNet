using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using PyDotNet.Exceptions;
using PyDotNet.Marshaling;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Torch;

/// <summary>
/// Wraps a PyTorch <c>torch.Tensor</c> and exposes gradient tracking, device
/// movement, element-wise math operations, and zero-copy DLPack interop.
/// </summary>
/// <remarks>
/// <para>
/// <b>Python API coverage:</b> ~55 of the ~700 methods on <c>torch.Tensor</c> are wrapped.
/// The wrapped surface covers autograd (<c>requires_grad</c>, <c>grad</c>, <c>backward</c>, <c>detach</c>),
/// device movement (<c>to</c>, <c>cpu</c>, <c>cuda</c>),
/// arithmetic (<c>+</c>, <c>-</c>, <c>*</c>, <c>/</c>, <c>@</c>, unary <c>-</c>),
/// shape manipulation (<c>reshape</c>, <c>view</c>, <c>transpose</c>, <c>.T</c>, <c>squeeze</c>, <c>unsqueeze</c>,
/// <c>permute</c>, <c>flatten</c>, <c>clone</c>, <c>contiguous</c>),
/// reductions (<c>mean</c>, <c>sum</c>, <c>min</c>, <c>max</c>, <c>argmin</c>, <c>argmax</c>, <c>var</c>, <c>std</c>, <c>norm</c>),
/// element-wise math (<c>abs</c>, <c>exp</c>, <c>log</c>, <c>log2</c>, <c>log10</c>, <c>sqrt</c>, <c>pow</c>, <c>clamp</c>),
/// activations (<c>relu</c>, <c>sigmoid</c>, <c>tanh</c>, <c>softmax</c>),
/// data access (<c>item</c>, DLPack, buffer protocol),
/// and factory functions (<c>torch.zeros</c>, <c>torch.ones</c>, <c>torch.empty</c>, <c>torch.full</c>,
/// <c>torch.arange</c>, <c>torch.linspace</c>, <c>torch.cat</c>, <c>torch.stack</c>, <c>torch.from_dlpack</c>).
/// Notable gaps: index/slice access and all in-place (<c>_</c>-suffixed) variants.
/// </para>
/// </remarks>
public sealed class PyTorchTensor : PyTensor
{
    private PyTorchTensor(IntPtr handle, TensorDevice device, TensorDataType dataType, long[] shape)
        : base(handle, device, dataType, shape)
    {
    }

    // ── Gradient tracking ─────────────────────────────────────────────────

    /// <summary>
    /// Gets or sets whether this tensor should track gradient operations.
    /// Setting to <see langword="true"/> enables autograd on the tensor.
    /// </summary>
    public bool RequiresGrad
    {
        get
        {
            using var gil = new GilScope();
            var attr = NativeMethods.PyObject_GetAttrString(Handle, "requires_grad");
            if (attr == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return false;
            }

            try
            {
                return NativeMethods.PyObject_IsTrue(attr) == 1;
            }
            finally
            {
                NativeMethods.Py_DecRef(attr);
            }
        }

        set
        {
            using var gil = new GilScope();
            var pyBool = NativeMethods.PyBool_FromLong(value ? 1 : 0);
            var ret = NativeMethods.PyObject_SetAttrString(Handle, "requires_grad", pyBool);
            NativeMethods.Py_DecRef(pyBool);
            if (ret < 0)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when gradient data has been accumulated
    /// by a call to <see cref="Backward"/>.
    /// </summary>
    public bool HasGrad
    {
        get
        {
            using var gil = new GilScope();
            var attr = NativeMethods.PyObject_GetAttrString(Handle, "grad");
            if (attr == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return false;
            }

            try
            {
                return NativeMethods.PyObject_HasAttrString(attr, "shape") != 0;
            }
            finally
            {
                NativeMethods.Py_DecRef(attr);
            }
        }
    }

    /// <summary>
    /// Returns the accumulated gradient tensor, or <see langword="null"/> when
    /// no gradient has been computed yet.
    /// </summary>
    public PyTorchTensor? Grad
    {
        get
        {
            using var gil = new GilScope();
            var attr = NativeMethods.PyObject_GetAttrString(Handle, "grad");
            if (attr == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return null;
            }

            try
            {
                // A tensor without a grad has attr == None, which has no .shape
                if (NativeMethods.PyObject_HasAttrString(attr, "shape") == 0)
                {
                    return null;
                }

                var device = DetectDevice(attr);
                var dataType = DetectDataType(attr);
                var shape = DetectShape(attr);
                NativeMethods.Py_IncRef(attr);
                return new PyTorchTensor(attr, device, dataType, shape);
            }
            finally
            {
                NativeMethods.Py_DecRef(attr);
            }
        }
    }

    /// <summary>
    /// Runs back-propagation from this (scalar) tensor to compute gradients.
    /// </summary>
    public void Backward()
    {
        CallVoidMethod("backward");
    }

    /// <summary>
    /// Returns a new tensor detached from the autograd graph.
    /// Data is shared with the original; changes to one may affect the other.
    /// </summary>
    public PyTorchTensor Detach() => CallTensorMethod("detach");

    // ── Device movement ───────────────────────────────────────────────────

    /// <summary>
    /// Returns a copy of this tensor on the specified device (e.g. <c>"cpu"</c>,
    /// <c>"cuda"</c>, <c>"cuda:0"</c>).
    /// </summary>
    public PyTorchTensor To(string device)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        return CallTensorMethod("to", device);
    }

    /// <summary>Returns a copy of this tensor on the CPU.</summary>
    public PyTorchTensor Cpu() => CallTensorMethod("cpu");

    /// <summary>Returns a copy of this tensor on the specified CUDA device.</summary>
    public PyTorchTensor Cuda(int deviceIndex = 0) => CallTensorMethod("cuda", deviceIndex);

    // ── Operations ────────────────────────────────────────────────────────

    /// <summary>Element-wise addition.</summary>
    public PyTorchTensor Add(PyTorchTensor other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return BinaryOp(NativeMethods.PyNumber_Add, other);
    }

    /// <summary>Element-wise subtraction.</summary>
    public PyTorchTensor Subtract(PyTorchTensor other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return BinaryOp(NativeMethods.PyNumber_Subtract, other);
    }

    /// <summary>Element-wise multiplication.</summary>
    public PyTorchTensor Multiply(PyTorchTensor other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return BinaryOp(NativeMethods.PyNumber_Multiply, other);
    }

    /// <summary>Element-wise true division.</summary>
    public PyTorchTensor Divide(PyTorchTensor other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return BinaryOp(NativeMethods.PyNumber_TrueDivide, other);
    }

    /// <summary>Matrix multiplication (<c>@</c> operator).</summary>
    public PyTorchTensor MatMul(PyTorchTensor other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return BinaryOp(NativeMethods.PyNumber_MatrixMultiply, other);
    }

    /// <summary>Adds <paramref name="scalar"/> to every element.</summary>
    public PyTorchTensor Add(double scalar) => ScalarOp(NativeMethods.PyNumber_Add, scalar, scalarFirst: false);

    /// <summary>Subtracts <paramref name="scalar"/> from every element.</summary>
    public PyTorchTensor Subtract(double scalar) => ScalarOp(NativeMethods.PyNumber_Subtract, scalar, scalarFirst: false);

    /// <summary>Multiplies every element by <paramref name="scalar"/>.</summary>
    public PyTorchTensor Multiply(double scalar) => ScalarOp(NativeMethods.PyNumber_Multiply, scalar, scalarFirst: false);

    /// <summary>Divides every element by <paramref name="scalar"/>.</summary>
    public PyTorchTensor Divide(double scalar) => ScalarOp(NativeMethods.PyNumber_TrueDivide, scalar, scalarFirst: false);

    // ── Operators ─────────────────────────────────────────────────────────
    //
    // Each returns a new tensor the caller owns. Intermediate results in an expression such
    // as a * 2 + b are not disposed until finalization; dispose them yourself in hot loops.

    /// <summary>Element-wise addition (<c>a + b</c>).</summary>
    public static PyTorchTensor operator +(PyTorchTensor left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Add(right);
    }

    /// <summary>Adds a scalar to every element.</summary>
    public static PyTorchTensor operator +(PyTorchTensor left, double right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Add(right);
    }

    /// <summary>Adds a scalar to every element.</summary>
    public static PyTorchTensor operator +(double left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.ScalarOp(NativeMethods.PyNumber_Add, left, scalarFirst: true);
    }

    /// <summary>Element-wise subtraction (<c>a - b</c>).</summary>
    public static PyTorchTensor operator -(PyTorchTensor left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Subtract(right);
    }

    /// <summary>Subtracts a scalar from every element.</summary>
    public static PyTorchTensor operator -(PyTorchTensor left, double right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Subtract(right);
    }

    /// <summary>Subtracts every element from a scalar.</summary>
    public static PyTorchTensor operator -(double left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.ScalarOp(NativeMethods.PyNumber_Subtract, left, scalarFirst: true);
    }

    /// <summary>Element-wise multiplication (<c>a * b</c>).</summary>
    public static PyTorchTensor operator *(PyTorchTensor left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Multiply(right);
    }

    /// <summary>Multiplies every element by a scalar.</summary>
    public static PyTorchTensor operator *(PyTorchTensor left, double right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Multiply(right);
    }

    /// <summary>Multiplies every element by a scalar.</summary>
    public static PyTorchTensor operator *(double left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.ScalarOp(NativeMethods.PyNumber_Multiply, left, scalarFirst: true);
    }

    /// <summary>Element-wise true division (<c>a / b</c>).</summary>
    public static PyTorchTensor operator /(PyTorchTensor left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Divide(right);
    }

    /// <summary>Divides every element by a scalar.</summary>
    public static PyTorchTensor operator /(PyTorchTensor left, double right)
    {
        ArgumentNullException.ThrowIfNull(left);
        return left.Divide(right);
    }

    /// <summary>Divides a scalar by every element.</summary>
    public static PyTorchTensor operator /(double left, PyTorchTensor right)
    {
        ArgumentNullException.ThrowIfNull(right);
        return right.ScalarOp(NativeMethods.PyNumber_TrueDivide, left, scalarFirst: true);
    }

    /// <summary>Negates every element (<c>-a</c>).</summary>
    public static PyTorchTensor operator -(PyTorchTensor operand)
    {
        ArgumentNullException.ThrowIfNull(operand);
        return operand.Negate();
    }

    /// <summary>Negates all elements.</summary>
    public PyTorchTensor Negate()
    {
        using var gil = new GilScope();
        var result = NativeMethods.PyNumber_Negative(Handle);
        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return NewTensor(result);
    }

    /// <summary>Returns a tensor with the same data and the given shape.</summary>
    public PyTorchTensor Reshape(params int[] newShape)
    {
        ArgumentNullException.ThrowIfNull(newShape);
        return CallTensorMethod("reshape", newShape.Select(static s => (object?)s).ToArray());
    }

    /// <summary>
    /// Returns a tensor with the same data and the given shape.
    /// The tensor must be contiguous; prefer <see cref="Reshape"/> for general use.
    /// </summary>
    public PyTorchTensor View(params int[] newShape)
    {
        ArgumentNullException.ThrowIfNull(newShape);
        return CallTensorMethod("view", newShape.Select(static s => (object?)s).ToArray());
    }

    /// <summary>Swaps the two specified dimensions.</summary>
    public PyTorchTensor Transpose(int dim0, int dim1)
    {
        return CallTensorMethod("transpose", dim0, dim1);
    }

    /// <summary>
    /// The 2-D transpose of this tensor (equivalent to <c>.T</c> in Python).
    /// Only valid for rank-2 tensors.
    /// </summary>
    public PyTorchTensor Transposed
    {
        get
        {
            using var gil = new GilScope();
            var attr = NativeMethods.PyObject_GetAttrString(Handle, "T");
            if (attr == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            return NewTensor(attr);
        }
    }

    /// <summary>Removes all dimensions of size 1.</summary>
    public PyTorchTensor Squeeze() => CallTensorMethod("squeeze");

    /// <summary>Removes the specified dimension of size 1.</summary>
    public PyTorchTensor Squeeze(int dim) => CallTensorMethod("squeeze", dim);

    /// <summary>Inserts a new dimension of size 1 at the given position.</summary>
    public PyTorchTensor Unsqueeze(int dim) => CallTensorMethod("unsqueeze", dim);

    /// <summary>Returns the mean of all elements.</summary>
    public PyTorchTensor Mean() => CallTensorMethod("mean");

    /// <summary>Returns the mean along the given dimension.</summary>
    public PyTorchTensor Mean(int dim) => CallTensorMethod("mean", dim);

    /// <summary>Returns the sum of all elements.</summary>
    public PyTorchTensor Sum() => CallTensorMethod("sum");

    /// <summary>Returns the sum along the given dimension.</summary>
    public PyTorchTensor Sum(int dim) => CallTensorMethod("sum", dim);

    /// <summary>Absolute value element-wise.</summary>
    public PyTorchTensor Abs() => CallTensorMethod("abs");

    /// <summary>Exponential element-wise.</summary>
    public PyTorchTensor Exp() => CallTensorMethod("exp");

    /// <summary>Natural logarithm element-wise.</summary>
    public PyTorchTensor Log() => CallTensorMethod("log");

    /// <summary>Square root element-wise.</summary>
    public PyTorchTensor Sqrt() => CallTensorMethod("sqrt");

    /// <summary>ReLU activation (max(0, x)) element-wise.</summary>
    public PyTorchTensor Relu() => CallTensorMethod("relu");

    /// <summary>Sigmoid activation element-wise.</summary>
    public PyTorchTensor Sigmoid() => CallTensorMethod("sigmoid");

    /// <summary>Hyperbolic tangent element-wise.</summary>
    public PyTorchTensor Tanh() => CallTensorMethod("tanh");

    /// <summary>Softmax along the given dimension.</summary>
    public PyTorchTensor Softmax(int dim) => CallTensorMethod("softmax", dim);

    // ── Reductions (extended) ─────────────────────────────────────────────

    /// <summary>Returns the minimum value of all elements as a scalar tensor.</summary>
    public PyTorchTensor Min() => CallTensorMethod("min");

    /// <summary>
    /// Returns the minimum values along <paramref name="dim"/>, which is removed from the
    /// shape. Use <see cref="MinWithIndices"/> for where they are, too.
    /// </summary>
    public PyTorchTensor Min(int dim)
    {
        var (values, indices) = MinWithIndices(dim);
        indices.Dispose();
        return values;
    }

    /// <summary>
    /// Returns the minimum values along <paramref name="dim"/> and their indices
    /// (<c>torch.min(t, dim)</c>). The caller owns and disposes both.
    /// </summary>
    public (PyTorchTensor Values, PyTorchTensor Indices) MinWithIndices(int dim) => CallValuesIndicesMethod("min", dim);

    /// <summary>Returns the maximum value of all elements as a scalar tensor.</summary>
    public PyTorchTensor Max() => CallTensorMethod("max");

    /// <summary>
    /// Returns the maximum values along <paramref name="dim"/>, which is removed from the
    /// shape. Use <see cref="MaxWithIndices"/> for where they are, too.
    /// </summary>
    public PyTorchTensor Max(int dim)
    {
        var (values, indices) = MaxWithIndices(dim);
        indices.Dispose();
        return values;
    }

    /// <summary>
    /// Returns the maximum values along <paramref name="dim"/> and their indices
    /// (<c>torch.max(t, dim)</c>). The caller owns and disposes both.
    /// </summary>
    public (PyTorchTensor Values, PyTorchTensor Indices) MaxWithIndices(int dim) => CallValuesIndicesMethod("max", dim);

    /// <summary>
    /// Returns the indices of the minimum values along <paramref name="dim"/>, which is
    /// removed from the shape.
    /// </summary>
    public PyTorchTensor ArgMin(int dim) => CallTensorMethod("argmin", dim);

    /// <summary>
    /// Returns the indices of the maximum values along <paramref name="dim"/>, which is
    /// removed from the shape.
    /// </summary>
    public PyTorchTensor ArgMax(int dim) => CallTensorMethod("argmax", dim);

    /// <summary>Returns the variance of all elements.</summary>
    public PyTorchTensor Var() => CallTensorMethod("var");

    /// <summary>Returns the standard deviation of all elements.</summary>
    public PyTorchTensor Std() => CallTensorMethod("std");

    /// <summary>Returns the <paramref name="p"/>-norm of the flattened tensor (default L2).</summary>
    public PyTorchTensor Norm(float p = 2.0f) => CallTensorMethod("norm", p);

    // ── Shape manipulation (extended) ─────────────────────────────────────

    /// <summary>Returns a deep copy of this tensor with separate storage.</summary>
    public PyTorchTensor Clone() => CallTensorMethod("clone");

    /// <summary>
    /// Returns a contiguous tensor in memory with the same data.
    /// No-op when the tensor is already contiguous.
    /// </summary>
    public PyTorchTensor Contiguous() => CallTensorMethod("contiguous");

    /// <summary>
    /// Returns a view with the dimensions permuted in the specified order.
    /// </summary>
    /// <param name="dims">New ordering of dimensions, e.g. <c>0, 2, 1</c> for a 3-D tensor.</param>
    public PyTorchTensor Permute(params int[] dims)
    {
        ArgumentNullException.ThrowIfNull(dims);
        return CallTensorMethod("permute", dims.Select(static d => (object?)d).ToArray());
    }

    /// <summary>Flattens the tensor into a 1-D tensor.</summary>
    public PyTorchTensor Flatten() => CallTensorMethod("flatten");

    // ── Element-wise math (extended) ──────────────────────────────────────

    /// <summary>Clamps all elements into the range [<paramref name="min"/>, <paramref name="max"/>].</summary>
    public PyTorchTensor Clamp(double min, double max) => CallTensorMethod("clamp", min, max);

    /// <summary>Raises each element to <paramref name="exponent"/>.</summary>
    public PyTorchTensor Pow(double exponent) => CallTensorMethod("pow", exponent);

    /// <summary>Base-2 logarithm element-wise.</summary>
    public PyTorchTensor Log2() => CallTensorMethod("log2");

    /// <summary>Base-10 logarithm element-wise.</summary>
    public PyTorchTensor Log10() => CallTensorMethod("log10");

    // ── dtype conversion ──────────────────────────────────────────────────

    /// <summary>
    /// Converts to <paramref name="dtype"/> (<c>tensor.to(dtype)</c>). Returns a new tensor,
    /// or one sharing this tensor's memory when it already has that dtype.
    /// </summary>
    public PyTorchTensor ToDtype(TensorDataType dtype)
    {
        using var torchDtype = TorchDType(dtype);
        return CallTensorMethod("to", torchDtype);
    }

    /// <summary>
    /// Converts to <c>float16</c> (<c>tensor.half()</c>). For other types, use
    /// <see cref="ToDtype"/>.
    /// </summary>
    public PyTorchTensor Half() => CallTensorMethod("half");

    // ── Comparisons ───────────────────────────────────────────────────────
    //
    // Named methods rather than operators: C# == and != on a class mean reference equality.

    /// <summary>Element-wise <c>a &gt; value</c> (<c>tensor.gt</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor Greater(double value) => CallTensorMethod("gt", value);

    /// <summary>Element-wise <c>a &gt; other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor Greater(PyTorchTensor other) => CallTensorMethod("gt", NotNull(other));

    /// <summary>Element-wise <c>a &gt;= value</c> (<c>tensor.ge</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor GreaterOrEqual(double value) => CallTensorMethod("ge", value);

    /// <summary>Element-wise <c>a &gt;= other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor GreaterOrEqual(PyTorchTensor other) => CallTensorMethod("ge", NotNull(other));

    /// <summary>Element-wise <c>a &lt; value</c> (<c>tensor.lt</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor Less(double value) => CallTensorMethod("lt", value);

    /// <summary>Element-wise <c>a &lt; other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor Less(PyTorchTensor other) => CallTensorMethod("lt", NotNull(other));

    /// <summary>Element-wise <c>a &lt;= value</c> (<c>tensor.le</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor LessOrEqual(double value) => CallTensorMethod("le", value);

    /// <summary>Element-wise <c>a &lt;= other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor LessOrEqual(PyTorchTensor other) => CallTensorMethod("le", NotNull(other));

    /// <summary>Element-wise <c>a == value</c> (<c>tensor.eq</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor Equal(double value) => CallTensorMethod("eq", value);

    /// <summary>Element-wise <c>a == other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor Equal(PyTorchTensor other) => CallTensorMethod("eq", NotNull(other));

    /// <summary>Element-wise <c>a != value</c> (<c>tensor.ne</c>); a <c>bool</c> tensor.</summary>
    public PyTorchTensor NotEqual(double value) => CallTensorMethod("ne", value);

    /// <summary>Element-wise <c>a != other</c>; a <c>bool</c> tensor.</summary>
    public PyTorchTensor NotEqual(PyTorchTensor other) => CallTensorMethod("ne", NotNull(other));

    // ── Indexing ──────────────────────────────────────────────────────────

    /// <summary>
    /// The slice <c>[start, start + length)</c> along <paramref name="dim"/>
    /// (<c>tensor.narrow</c>). A view: it shares this tensor's memory.
    /// </summary>
    public PyTorchTensor Narrow(int dim, long start, long length) => CallTensorMethod("narrow", dim, start, length);

    /// <summary>
    /// A view cut by one <see cref="Range"/> per leading dimension, like <c>t[1:3, :, -2:]</c>
    /// in Python: <c>t[1..3, .., ^2..]</c>. Dimensions not given are kept whole.
    /// </summary>
    /// <remarks>
    /// The same as <see cref="Slice(Range[])"/>. Single-element indexing that drops a
    /// dimension, like <c>t[0]</c>, is <see cref="Select(int, long)"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">More ranges than the tensor has dimensions.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A range falls outside its dimension.</exception>
    // Item<T>() already takes the default indexer name, "Item".
    [IndexerName("Ranges")]
    public PyTorchTensor this[params Range[] ranges] => Slice(ranges);

    /// <summary>
    /// A view cut by one <see cref="Range"/> per leading dimension (<c>tensor.narrow</c> per
    /// dimension): <c>t.Slice(1..3, .., ^2..)</c> is Python's <c>t[1:3, :, -2:]</c>.
    /// Dimensions not given are kept whole.
    /// </summary>
    /// <remarks>
    /// The view shares memory with this tensor, so writes through either show in both. Ranges
    /// follow .NET rules: one outside its dimension throws instead of being clamped as Python
    /// slicing would.
    /// </remarks>
    /// <exception cref="ArgumentException">More ranges than the tensor has dimensions.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A range falls outside its dimension.</exception>
    public PyTorchTensor Slice(params Range[] ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        var shape = Shape;
        if (ranges.Length > shape.Count)
        {
            throw new ArgumentException(
                $"{ranges.Length} ranges given for a tensor with {shape.Count} dimensions.", nameof(ranges));
        }

        // Resolve every range first, so a bad one throws before any view is made.
        var cuts = new (int Start, int Length)[ranges.Length];
        for (var dim = 0; dim < ranges.Length; dim++)
        {
            var size = shape[dim];
            if (size > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(ranges), $"Dimension {dim} has {size} entries, more than a Range can index.");
            }

            cuts[dim] = ranges[dim].GetOffsetAndLength((int)size);
        }

        var view = CallTensorMethod("view_as", this);
        for (var dim = 0; dim < cuts.Length; dim++)
        {
            if (cuts[dim].Start == 0 && cuts[dim].Length == shape[dim])
            {
                continue;
            }

            using var previous = view;
            view = previous.Narrow(dim, cuts[dim].Start, cuts[dim].Length);
        }

        return view;
    }

    /// <summary>
    /// The entry at <paramref name="index"/> along <paramref name="dim"/>, with that
    /// dimension removed (<c>tensor.select</c>, <c>t[i]</c> for <c>dim</c> 0). A view.
    /// </summary>
    public PyTorchTensor Select(int dim, long index) => CallTensorMethod("select", dim, index);

    /// <summary>
    /// The entries at <paramref name="indices"/> (a 1-D integer tensor) along
    /// <paramref name="dim"/> (<c>tensor.index_select</c>). A copy.
    /// </summary>
    public PyTorchTensor IndexSelect(int dim, PyTorchTensor indices) => CallTensorMethod("index_select", dim, NotNull(indices));

    /// <summary>
    /// Gathers values along <paramref name="dim"/> at <paramref name="index"/>, an integer
    /// tensor of the same rank (<c>tensor.gather</c>).
    /// </summary>
    public PyTorchTensor Gather(int dim, PyTorchTensor index) => CallTensorMethod("gather", dim, NotNull(index));

    /// <summary>
    /// The elements where <paramref name="mask"/> is true, as a 1-D tensor
    /// (<c>tensor.masked_select</c>, <c>t[mask]</c>).
    /// </summary>
    public PyTorchTensor MaskedSelect(PyTorchTensor mask) => CallTensorMethod("masked_select", NotNull(mask));

    /// <summary>
    /// The <paramref name="k"/> largest (or smallest) values along <paramref name="dim"/>
    /// and their indices (<c>tensor.topk</c>), sorted. Dispose both.
    /// </summary>
    /// <param name="k">How many.</param>
    /// <param name="dim">The dimension; -1, the default, is the last.</param>
    /// <param name="largest"><see langword="false"/> for the smallest.</param>
    public (PyTorchTensor Values, PyTorchTensor Indices) TopK(int k, int dim = -1, bool largest = true)
        => CallValuesIndicesMethod("topk", k, dim, largest);

    /// <summary>
    /// Element-wise <paramref name="x"/> where <paramref name="condition"/> is true, else
    /// <paramref name="y"/> (<c>torch.where</c>).
    /// </summary>
    public static PyTorchTensor Where(PyTorchTensor condition, PyTorchTensor x, PyTorchTensor y)
    {
        ArgumentNullException.ThrowIfNull(x);
        return x.CallTensorMethod("where", NotNull(condition), NotNull(y));
    }

    private static PyTorchTensor NotNull(PyTorchTensor tensor, [CallerArgumentExpression(nameof(tensor))] string? name = null)
    {
        ArgumentNullException.ThrowIfNull(tensor, name);
        return tensor;
    }

    internal static PyObject TorchDType(TensorDataType dtype)
    {
        var name = TensorDataTypeToTorchString(dtype);
        using var gil = new GilScope();
        var torch = NativeMethods.PyImport_ImportModule("torch");
        if (torch == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var attr = NativeMethods.PyObject_GetAttrString(torch, name);
            if (attr == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            return PyObject.FromNewReference(attr);
        }
        finally
        {
            NativeMethods.Py_DecRef(torch);
        }
    }

    // ── Data access ───────────────────────────────────────────────────────

    /// <summary>
    /// Returns the scalar value of a 0-dimensional tensor.
    /// </summary>
    /// <typeparam name="T">The unmanaged scalar type to return.</typeparam>
    public T Item<T>()
        where T : unmanaged
    {
        using var gil = new GilScope();
        var method = NativeMethods.PyObject_GetAttrString(Handle, "item");
        if (method == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        var result = NativeMethods.PyObject_CallObject(method, IntPtr.Zero);
        NativeMethods.Py_DecRef(method);
        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            return TypeConverter.FromPython<T>(result);
        }
        finally
        {
            NativeMethods.Py_DecRef(result);
        }
    }

    /// <summary>
    /// Copies all tensor elements to a managed array, in row-major (C) order, as
    /// <see cref="CopyTo{T}(Span{T})"/> does: a grad-tracking tensor is detached, a GPU tensor
    /// copied to the CPU, and a strided view such as a slice or transpose made contiguous first.
    /// </summary>
    /// <typeparam name="T">The unmanaged element type.</typeparam>
    public T[] ToArray<T>()
        where T : unmanaged
    {
        var result = new T[ElementCount];
        CopyTo<T>(result);
        return result;
    }

    /// <summary>
    /// Returns a zero-copy DLPack view of this tensor's data. The tensor must not require
    /// grad; call <see cref="Detach"/> first if needed.
    /// </summary>
    /// <remarks>
    /// A GPU tensor exports too, describing device memory: span access on the result
    /// (<see cref="DLPackTensor.AsSpan{T}"/>) works only for a CPU tensor, so call
    /// <see cref="Cpu"/> first to read the values from .NET.
    /// </remarks>
    public DLPackTensor ToDLPack()
    {
        if (RequiresGrad)
        {
            throw new InvalidOperationException(
                "Cannot export a grad-tracking tensor to DLPack. Call Detach() first.");
        }

        return DLPackTensor.From(this);
    }

    // ── Buffer access ─────────────────────────────────────────────────────

    /// <summary>
    /// Acquires a zero-copy buffer view of the tensor data (CPU tensors only).
    /// </summary>
    /// <remarks>
    /// <c>torch.Tensor</c> does not implement the Python buffer protocol directly.
    /// This override converts to a NumPy array via <c>.detach().numpy()</c>
    /// (zero-copy for contiguous CPU tensors) and acquires the buffer from that.
    /// </remarks>
    public override PyBuffer AsTensorBuffer(bool writable = false)
    {
        if (Device != TensorDevice.Cpu)
        {
            throw new PyInteropException(
                $"Zero-copy buffer views are only supported for CPU tensors. "
                + $"This tensor is on device: {Device}.");
        }

        using var gil = new GilScope();

        // detach() is a no-op for tensors without a gradient but required when
        // requires_grad=true; calling it unconditionally keeps this branch simple.
        var detachAttr = NativeMethods.PyObject_GetAttrString(Handle, "detach");
        if (detachAttr == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr detachedHandle;
        try
        {
            detachedHandle = NativeMethods.PyObject_CallObject(detachAttr, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.Py_DecRef(detachAttr);
        }

        if (detachedHandle == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        // .numpy() returns an ndarray that shares storage with the tensor.
        var numpyAttr = NativeMethods.PyObject_GetAttrString(detachedHandle, "numpy");
        NativeMethods.Py_DecRef(detachedHandle);

        if (numpyAttr == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr numpyHandle;
        try
        {
            numpyHandle = NativeMethods.PyObject_CallObject(numpyAttr, IntPtr.Zero);
        }
        finally
        {
            NativeMethods.Py_DecRef(numpyAttr);
        }

        if (numpyHandle == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        // PyObject_GetBuffer (inside Acquire) adds its own reference to the ndarray;
        // disposing the wrapper after acquisition is therefore safe — the buffer
        // holds the only remaining Python reference to the numpy view.
        using var npObj = PyObject.FromNewReference(numpyHandle);
        return PyBuffer.Acquire(npObj, writable);
    }

    // ── Factory methods ───────────────────────────────────────────────────

    /// <summary>
    /// Wraps an existing Python <c>torch.Tensor</c> object, detecting its
    /// device, dtype, and shape automatically.
    /// </summary>
    public static PyTorchTensor From(PyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);

        using var gil = new GilScope();
        var device = DetectDevice(obj.Handle);
        var dataType = DetectDataType(obj.Handle);
        var shape = DetectShape(obj.Handle);
        NativeMethods.Py_IncRef(obj.Handle);
        return new PyTorchTensor(obj.Handle, device, dataType, shape);
    }

    /// <summary>
    /// Creates a tensor filled with zeros.
    /// </summary>
    public static PyTorchTensor Zeros(
        PyInterpreter interp,
        int[] shape,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        return TorchFactory(interp, "zeros", shape, dtype, requiresGrad);
    }

    /// <summary>
    /// Creates a tensor filled with ones.
    /// </summary>
    public static PyTorchTensor Ones(
        PyInterpreter interp,
        int[] shape,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        return TorchFactory(interp, "ones", shape, dtype, requiresGrad);
    }

    /// <summary>
    /// Creates an uninitialized tensor.
    /// </summary>
    public static PyTorchTensor Empty(
        PyInterpreter interp,
        int[] shape,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        return TorchFactory(interp, "empty", shape, dtype, requiresGrad);
    }

    /// <summary>Creates a tensor filled with zeros, directly on <paramref name="device"/>.</summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Zeros(
        PyInterpreter interp,
        int[] shape,
        string device,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        return TorchFactory(interp, "zeros", shape, dtype, requiresGrad, device);
    }

    /// <summary>Creates a tensor filled with ones, directly on <paramref name="device"/>.</summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Ones(
        PyInterpreter interp,
        int[] shape,
        string device,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        return TorchFactory(interp, "ones", shape, dtype, requiresGrad, device);
    }

    /// <summary>Creates an uninitialized tensor, directly on <paramref name="device"/>.</summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Empty(
        PyInterpreter interp,
        int[] shape,
        string device,
        TensorDataType dtype = TensorDataType.Float32,
        bool requiresGrad = false)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        return TorchFactory(interp, "empty", shape, dtype, requiresGrad, device);
    }

    /// <summary>
    /// Creates a 1-D tensor with evenly spaced values in the half-open interval
    /// [<paramref name="start"/>, <paramref name="end"/>).
    /// </summary>
    public static PyTorchTensor Arange(PyInterpreter interp, float start, float end, float step = 1.0f)
    {
        ArgumentNullException.ThrowIfNull(interp);
        using var torchMod = interp.ImportModule("torch");
        using var result = torchMod.Call("arange", start, end, step);
        return From(result);
    }

    /// <summary>
    /// Creates the 1-D <c>int64</c> tensor <c>[0, 1, …, end - 1]</c> (<c>torch.arange(end)</c>).
    /// </summary>
    public static PyTorchTensor Arange(PyInterpreter interp, long end)
    {
        ArgumentNullException.ThrowIfNull(interp);
        using var torchMod = interp.ImportModule("torch");
        using var result = torchMod.Call("arange", end);
        return From(result);
    }

    /// <summary>
    /// Creates a 1-D tensor of integers in [<paramref name="start"/>, <paramref name="end"/>)
    /// with the given <paramref name="dtype"/> (<c>torch.arange(start, end, step, dtype=...)</c>).
    /// </summary>
    /// <remarks>
    /// <paramref name="dtype"/> is required so that <c>Arange(interp, 0, 10)</c> keeps binding
    /// to the <see cref="float"/> overload and returning <c>float32</c>, as it always has.
    /// </remarks>
    public static PyTorchTensor Arange(PyInterpreter interp, long start, long end, long step, TensorDataType dtype)
    {
        ArgumentNullException.ThrowIfNull(interp);
        using var torchMod = interp.ImportModule("torch");
        using var dtypeObj = torchMod.GetAttr(TensorDataTypeToTorchString(dtype));
        var kwargs = new Dictionary<string, object?> { ["dtype"] = dtypeObj };
        using var result = torchMod.Call("arange", [start, end, step], kwargs);
        return From(result);
    }

    /// <summary>
    /// Creates a 1-D <c>float32</c> tensor with evenly spaced values in
    /// [<paramref name="start"/>, <paramref name="end"/>), directly on <paramref name="device"/>.
    /// </summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Arange(PyInterpreter interp, float start, float end, float step, string device)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        using var torchMod = interp.ImportModule("torch");
        using var result = torchMod.Call("arange", [start, end, step], new Dictionary<string, object?> { ["device"] = device });
        return From(result);
    }

    /// <summary>
    /// Creates a 1-D tensor of integers in [<paramref name="start"/>, <paramref name="end"/>)
    /// with the given <paramref name="dtype"/>, directly on <paramref name="device"/>.
    /// </summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Arange(PyInterpreter interp, long start, long end, long step, TensorDataType dtype, string device)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        using var torchMod = interp.ImportModule("torch");
        using var dtypeObj = torchMod.GetAttr(TensorDataTypeToTorchString(dtype));
        var kwargs = new Dictionary<string, object?> { ["dtype"] = dtypeObj, ["device"] = device };
        using var result = torchMod.Call("arange", [start, end, step], kwargs);
        return From(result);
    }

    /// <summary>
    /// Creates a 1-D tensor with <paramref name="steps"/> evenly spaced values between
    /// <paramref name="start"/> and <paramref name="end"/> (inclusive).
    /// </summary>
    public static PyTorchTensor Linspace(PyInterpreter interp, float start, float end, int steps)
    {
        ArgumentNullException.ThrowIfNull(interp);
        using var torchMod = interp.ImportModule("torch");
        using var result = torchMod.Call("linspace", start, end, steps);
        return From(result);
    }

    /// <summary>
    /// Creates a 1-D tensor with <paramref name="steps"/> evenly spaced values between
    /// <paramref name="start"/> and <paramref name="end"/> (inclusive), directly on
    /// <paramref name="device"/>.
    /// </summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Linspace(PyInterpreter interp, float start, float end, int steps, string device)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        using var torchMod = interp.ImportModule("torch");
        using var result = torchMod.Call("linspace", [start, end, steps], new Dictionary<string, object?> { ["device"] = device });
        return From(result);
    }

    /// <summary>
    /// Creates a tensor with the given <paramref name="shape"/> filled with <paramref name="fillValue"/>.
    /// </summary>
    public static PyTorchTensor Full(
        PyInterpreter interp,
        int[] shape,
        float fillValue,
        TensorDataType dtype = TensorDataType.Float32)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        using var torchMod = interp.ImportModule("torch");
        using var dtypeObj = torchMod.GetAttr(TensorDataTypeToTorchString(dtype));
        var kwargs = new Dictionary<string, object?> { ["dtype"] = dtypeObj };
        using var result = torchMod.Call("full", [shape, (double)fillValue], kwargs);
        return From(result);
    }

    /// <summary>
    /// Creates a tensor with the given <paramref name="shape"/> filled with
    /// <paramref name="fillValue"/>, directly on <paramref name="device"/>.
    /// </summary>
    /// <remarks>
    /// <c>device</c> is a torch device as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </remarks>
    public static PyTorchTensor Full(
        PyInterpreter interp,
        int[] shape,
        float fillValue,
        string device,
        TensorDataType dtype = TensorDataType.Float32)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        using var torchMod = interp.ImportModule("torch");
        using var dtypeObj = torchMod.GetAttr(TensorDataTypeToTorchString(dtype));
        var kwargs = new Dictionary<string, object?> { ["dtype"] = dtypeObj, ["device"] = device };
        using var result = torchMod.Call("full", [shape, (double)fillValue], kwargs);
        return From(result);
    }

    /// <summary>
    /// Concatenates <paramref name="tensors"/> along the given dimension.
    /// All tensors must have identical shapes except along <paramref name="dim"/>.
    /// </summary>
    public static PyTorchTensor Cat(PyInterpreter interp, PyTorchTensor[] tensors, int dim = 0)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(tensors);

        using var gil = new GilScope();
        var torchMod = NativeMethods.PyImport_ImportModule("torch");
        if (torchMod == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
        try
        {
            return TensorListOp(torchMod, "cat", tensors, dim);
        }
        finally
        {
            NativeMethods.Py_DecRef(torchMod);
        }
    }

    /// <summary>
    /// Stacks <paramref name="tensors"/> along a new dimension inserted at <paramref name="dim"/>.
    /// All tensors must have the same shape.
    /// </summary>
    public static PyTorchTensor Stack(PyInterpreter interp, PyTorchTensor[] tensors, int dim = 0)
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(tensors);

        using var gil = new GilScope();
        var torchMod = NativeMethods.PyImport_ImportModule("torch");
        if (torchMod == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
        try
        {
            return TensorListOp(torchMod, "stack", tensors, dim);
        }
        finally
        {
            NativeMethods.Py_DecRef(torchMod);
        }
    }

    /// <summary>
    /// Creates a tensor from a .NET array using the zero-copy DLPack protocol.
    /// The <paramref name="data"/> array is pinned for the lifetime of the
    /// returned tensor; do not dispose the tensor while the array is still
    /// needed with its original contents.
    /// </summary>
    /// <typeparam name="T">An unmanaged numeric element type.</typeparam>
    /// <param name="interp">The active Python interpreter.</param>
    /// <param name="data">The source data (must be contiguous, row-major).</param>
    /// <param name="shape">Tensor shape; product must equal <c>data.Length</c>.</param>
    public static PyTorchTensor FromArray<T>(
        PyInterpreter interp,
        T[] data,
        int[] shape)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(shape);

        return FromMemory(interp, data.AsMemory(), Array.ConvertAll(shape, d => (long)d));
    }

    /// <summary>
    /// Creates a tensor from a .NET array on <paramref name="device"/>. On <c>"cpu"</c> it is
    /// the zero-copy tensor <see cref="FromArray{T}(PyInterpreter, T[], int[])"/> returns; on
    /// any other device the data is copied there, and the array is free to reuse once this
    /// returns.
    /// </summary>
    /// <typeparam name="T">An unmanaged numeric element type.</typeparam>
    /// <param name="interp">The active Python interpreter.</param>
    /// <param name="data">The source data (must be contiguous, row-major).</param>
    /// <param name="shape">Tensor shape; product must equal <c>data.Length</c>.</param>
    /// <param name="device">
    /// The torch device to create it on, as torch spells it: <c>"cpu"</c>, <c>"cuda"</c>,
    /// <c>"cuda:1"</c>, <c>"mps"</c>. An unknown or unavailable device raises a Python error.
    /// </param>
    public static PyTorchTensor FromArray<T>(
        PyInterpreter interp,
        T[] data,
        int[] shape,
        string device)
        where T : unmanaged
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(device);
        var cpu = FromArray(interp, data, shape);
        if (string.Equals(device, "cpu", StringComparison.OrdinalIgnoreCase))
        {
            return cpu;
        }

        using (cpu)
        {
            return cpu.To(device);
        }
    }

    /// <summary>
    /// Creates a CPU tensor over <paramref name="data"/> without copying it, through DLPack
    /// (<c>torch.from_dlpack</c>). The tensor reads and writes the .NET memory directly.
    /// </summary>
    /// <remarks>
    /// The memory stays pinned until torch releases the last tensor or view over it, which can
    /// be after this tensor is disposed. Until then the memory must stay valid and must not be
    /// reused: in particular, a buffer from <see cref="System.Buffers.ArrayPool{T}"/> or a
    /// <see cref="System.Buffers.MemoryPool{T}"/> must not go back to its pool while a tensor
    /// aliases it. Call <c>Clone()</c> for a tensor with its own storage, or
    /// <see cref="To(string)"/> to move it to a GPU (which copies).
    /// </remarks>
    /// <typeparam name="T">An unmanaged numeric element type, including <see cref="System.Half"/>.</typeparam>
    /// <param name="interp">The active Python interpreter.</param>
    /// <param name="data">The elements, in row-major (C) order.</param>
    /// <param name="shape">The tensor shape; its product must equal <c>data.Length</c>. Empty for a 0-d tensor of one element.</param>
    public static PyTorchTensor FromMemory<T>(PyInterpreter interp, Memory<T> data, params long[] shape)
        where T : unmanaged
    {
        ArgumentNullException.ThrowIfNull(interp);
        ArgumentNullException.ThrowIfNull(shape);

        var expectedCount = 1L;
        foreach (var d in shape)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(d, nameof(shape));
            expectedCount *= d;
        }

        if (data.Length != expectedCount)
        {
            throw new ArgumentException(
                $"Data length {data.Length} does not match shape product {expectedCount}.",
                nameof(data));
        }

        using var gil = new GilScope();

        // DLPack export needs at least one dimension, so a 0-d tensor crosses as [1] and is
        // viewed back as () below, still over the same memory.
        using var capsule = DLPackTensor.Export(data, shape.Length == 0 ? [1L] : shape);
        using var torch = interp.ImportModule("torch");
        using var fromDlpack = torch.GetAttr("from_dlpack");
        using var result = fromDlpack.Call(capsule);
        var tensor = From(result);
        if (shape.Length > 0)
        {
            return tensor;
        }

        using (tensor)
        {
            return tensor.CallTensorMethod("reshape", Array.Empty<long>());
        }
    }

    /// <summary>
    /// Copies the elements into <paramref name="destination"/>, in row-major (C) order: a
    /// GPU tensor is copied to the CPU first, and a strided view is made contiguous first.
    /// </summary>
    /// <typeparam name="T">The element type, which must match the tensor's dtype in size, such as <see langword="float"/> for float32.</typeparam>
    /// <param name="destination">At least <see cref="PyTensor.ElementCount"/> elements long.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short.</exception>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> does not match the dtype's size.</exception>
    public void CopyTo<T>(Span<T> destination)
        where T : unmanaged
    {
        if (destination.Length < ElementCount)
        {
            throw new ArgumentException(
                $"The destination holds {destination.Length} elements; the tensor has {ElementCount}.",
                nameof(destination));
        }

        using var detached = CallTensorMethod("detach");
        using var cpu = detached.CallTensorMethod("cpu");
        using var contiguous = cpu.CallTensorMethod("contiguous");
        using var dlpack = DLPackTensor.From(contiguous);
        dlpack.AsSpan<T>().CopyTo(destination);
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    // Calls torch.cat or torch.stack with a Python list of tensors and a dim kwarg.
    // Caller must hold the GIL and own torchMod.
    private static PyTorchTensor TensorListOp(IntPtr torchMod, string funcName, PyTorchTensor[] tensors, int dim)
    {
        var func = NativeMethods.PyObject_GetAttrString(torchMod, funcName);
        if (func == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }

        try
        {
            // Every handle first: a disposed tensor throws here, before the list holds
            // references that nothing would release.
            var handles = Array.ConvertAll(tensors, tensor => tensor.Handle);
            var pyList = NativeMethods.PyList_New(handles.Length);
            if (pyList == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
            for (int i = 0; i < handles.Length; i++)
            {
                NativeMethods.Py_IncRef(handles[i]);
                _ = NativeMethods.PyList_SetItem(pyList, i, handles[i]); // steals ref
            }

            // args = (tensor_list,)
            var argTuple = NativeMethods.PyTuple_New(1);
            _ = NativeMethods.PyTuple_SetItem(argTuple, 0, pyList); // steals pyList

            // kwargs = {"dim": dim}
            var pyDim = NativeMethods.PyLong_FromLong(dim);
            var kw = NativeMethods.PyDict_New();
            _ = NativeMethods.PyDict_SetItemString(kw, "dim", pyDim);
            NativeMethods.Py_DecRef(pyDim);

            IntPtr result;
            try
            {
                result = NativeMethods.PyObject_Call(func, argTuple, kw);
            }
            finally
            {
                NativeMethods.Py_DecRef(argTuple);
                NativeMethods.Py_DecRef(kw);
            }

            if (result == IntPtr.Zero) { PythonException.ThrowIfPythonErrorOccurred(); }
            return NewTensor(result);
        }
        finally
        {
            NativeMethods.Py_DecRef(func);
        }
    }

    private PyTorchTensor BinaryOp(
        Func<IntPtr, IntPtr, IntPtr> op,
        PyTorchTensor other)
    {
        using var gil = new GilScope();
        var result = op(Handle, other.Handle);
        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return NewTensor(result);
    }

    // Tensor op scalar, or scalar op tensor when scalarFirst (for 2 - t, 2 / t).
    private PyTorchTensor ScalarOp(Func<IntPtr, IntPtr, IntPtr> op, double scalar, bool scalarFirst)
    {
        using var gil = new GilScope();
        var pyScalar = NativeMethods.PyFloat_FromDouble(scalar);
        if (pyScalar == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr result;
        try
        {
            result = scalarFirst ? op(pyScalar, Handle) : op(Handle, pyScalar);
        }
        finally
        {
            NativeMethods.Py_DecRef(pyScalar);
        }

        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return NewTensor(result);
    }

    // torch.max(dim) / torch.min(dim) return a (values, indices) named tuple.
    private (PyTorchTensor Values, PyTorchTensor Indices) CallValuesIndicesMethod(string method, params object?[] args)
    {
        using var gil = new GilScope();
        var m = NativeMethods.PyObject_GetAttrString(Handle, method);
        if (m == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr pair;
        try
        {
            var argTuple = TypeConverter.ToTuple(args);
            pair = NativeMethods.PyObject_CallObject(m, argTuple);
            NativeMethods.Py_DecRef(argTuple);
        }
        finally
        {
            NativeMethods.Py_DecRef(m);
        }

        if (pair == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var values = NativeMethods.PySequence_GetItem(pair, 0);
            if (values == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            var indices = NativeMethods.PySequence_GetItem(pair, 1);
            if (indices == IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(values);
                PythonException.ThrowIfPythonErrorOccurred();
            }

            var valuesTensor = NewTensor(values);
            return (valuesTensor, NewTensor(indices));
        }
        finally
        {
            NativeMethods.Py_DecRef(pair);
        }
    }

    private PyTorchTensor CallTensorMethod(string method, params object?[] args)
    {
        using var gil = new GilScope();
        var m = NativeMethods.PyObject_GetAttrString(Handle, method);
        if (m == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        IntPtr result;
        try
        {
            var argTuple = TypeConverter.ToTuple(args);
            result = NativeMethods.PyObject_CallObject(m, argTuple);
            NativeMethods.Py_DecRef(argTuple);
        }
        finally
        {
            NativeMethods.Py_DecRef(m);
        }

        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        return NewTensor(result);
    }

    private void CallVoidMethod(string method)
    {
        using var gil = new GilScope();
        var m = NativeMethods.PyObject_GetAttrString(Handle, method);
        if (m == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        var result = NativeMethods.PyObject_CallObject(m, IntPtr.Zero);
        NativeMethods.Py_DecRef(m);
        if (result == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        NativeMethods.Py_DecRef(result);
    }

    /// <summary>
    /// A second <see cref="PyTorchTensor"/> over the same Python tensor, holding its own
    /// reference: disposing either leaves the other usable.
    /// </summary>
    internal PyTorchTensor Share()
    {
        using var gil = new GilScope();
        var handle = Handle;
        NativeMethods.Py_IncRef(handle);
        return new PyTorchTensor(handle, Device, DataType, [.. Shape]);
    }

    private static PyTorchTensor NewTensor(IntPtr handle)
    {
        return new PyTorchTensor(handle, DetectDevice(handle), DetectDataType(handle), DetectShape(handle));
    }

    private static PyTorchTensor TorchFactory(
        PyInterpreter interp,
        string funcName,
        int[] shape,
        TensorDataType dtype,
        bool requiresGrad,
        string? device = null)
    {
        using var torchMod = interp.ImportModule("torch");
        using var dtypeObj = torchMod.GetAttr(TensorDataTypeToTorchString(dtype));
        var kwargs = new Dictionary<string, object?>
        {
            ["dtype"] = dtypeObj,
            ["requires_grad"] = requiresGrad,
        };
        if (device is not null)
        {
            kwargs["device"] = device;
        }

        using var result = torchMod.Call(funcName, [shape], kwargs);
        return From(result);
    }

    private static string TensorDataTypeToTorchString(TensorDataType dtype) =>
        dtype switch
        {
            TensorDataType.Float16 => "float16",
            TensorDataType.BFloat16 => "bfloat16",
            TensorDataType.Float32 => "float32",
            TensorDataType.Float64 => "float64",
            TensorDataType.Int8 => "int8",
            TensorDataType.Int16 => "int16",
            TensorDataType.Int32 => "int32",
            TensorDataType.Int64 => "int64",
            TensorDataType.UInt8 => "uint8",
            TensorDataType.UInt16 => "uint16",
            TensorDataType.UInt32 => "uint32",
            TensorDataType.UInt64 => "uint64",
            TensorDataType.Bool => "bool",
            TensorDataType.Complex64 => "complex64",
            TensorDataType.Complex128 => "complex128",
            _ => throw new NotSupportedException($"TensorDataType.{dtype} has no torch dtype equivalent."),
        };

}
