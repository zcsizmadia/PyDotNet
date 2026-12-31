using Apache.Arrow;
using Apache.Arrow.Ipc;

using PyDotNet.Native;
using PyDotNet.Types;

namespace PyDotNet.Arrow;

/// <summary>
/// Moves Apache.Arrow data between .NET code that embeds Python and Python objects such as
/// pyarrow tables, Polars and pandas frames, without copying. It speaks the Arrow PyCapsule
/// interface, so it works with any Python library that does.
/// </summary>
/// <remarks>
/// <para>
/// <b>Python to .NET:</b> <see cref="ImportStream"/> and <see cref="ImportRecordBatch"/>
/// read anything with <c>__arrow_c_stream__</c>: a <c>pyarrow.Table</c> or
/// <c>RecordBatchReader</c>, or a Polars or pandas <c>DataFrame</c>. A PyDotNet.DataFrames
/// frame hands over its Python object through <c>DataFrame.AsPyObject()</c>. The result
/// views Python's buffers and keeps them alive until it is disposed.
/// </para>
/// <para>
/// <b>.NET to Python:</b> <see cref="Export(IArrowArrayStream)"/> and
/// <see cref="Export(RecordBatch)"/> wrap the data as a <c>pydotnet.ArrowStream</c>, which
/// any Arrow consumer reads: <c>pyarrow.table(s)</c>, <c>polars.DataFrame(s)</c>, or
/// PyDotNet.DataFrames' <c>PolarsModule.FromArrow</c>. It can be read once.
/// </para>
/// <code>
/// var table = df.AsPyObject();   // a Polars frame; borrowed from df, so not disposed here
/// using IArrowArrayStream stream = PyArrowBridge.ImportStream(table);
/// while (await stream.ReadNextRecordBatchAsync() is { } batch)
/// {
///     using (batch) { /* Apache.Arrow's full type system: nulls, dates, nesting */ }
/// }
///
/// using var back = PyArrowBridge.Export(myRecordBatch);   // Python owns myRecordBatch now
/// using var frame = polars.FromArrow(back);
/// </code>
/// </remarks>
public static class PyArrowBridge
{
    /// <summary>
    /// Reads <paramref name="value"/>'s Arrow stream (<c>__arrow_c_stream__</c>) as an
    /// <see cref="IArrowArrayStream"/>, without copying. The caller owns the result.
    /// </summary>
    /// <param name="value">A Python object with <c>__arrow_c_stream__</c>.</param>
    /// <exception cref="ArgumentException">The object has no <c>__arrow_c_stream__</c>.</exception>
    public static IArrowArrayStream ImportStream(PyObject value)
    {
        ArgumentNullException.ThrowIfNull(value);

        using var gil = new GilScope();
        try
        {
            return PyArrowInterop.ImportCheckedStream(value, nameof(value));
        }
        catch (InvalidCastException ex)
        {
            throw new ArgumentException(ex.Message, nameof(value), ex);
        }
    }

    /// <summary>
    /// Reads <paramref name="value"/> as one <see cref="RecordBatch"/>, without copying: an
    /// object with <c>__arrow_c_array__</c>, such as a <c>pyarrow.RecordBatch</c>, or one
    /// whose <c>__arrow_c_stream__</c> holds exactly one batch. The caller owns the result.
    /// </summary>
    /// <param name="value">A Python object with <c>__arrow_c_array__</c> or <c>__arrow_c_stream__</c>.</param>
    /// <exception cref="ArgumentException">
    /// The object is not Arrow data, or is a stream of more or fewer than one batch.
    /// </exception>
    public static RecordBatch ImportRecordBatch(PyObject value)
    {
        ArgumentNullException.ThrowIfNull(value);

        using var gil = new GilScope();
        try
        {
            return PyArrowInterop.ImportRecordBatchCore(value, nameof(value), allowNull: false)!;
        }
        catch (InvalidCastException ex)
        {
            throw new ArgumentException(ex.Message, nameof(value), ex);
        }
    }

    /// <summary>
    /// Wraps <paramref name="stream"/> as a <c>pydotnet.ArrowStream</c> for a Python Arrow
    /// consumer, without copying. The Python object owns the stream from here and disposes
    /// it once it has been read, or is itself released.
    /// </summary>
    /// <param name="stream">The stream to hand over.</param>
    /// <returns>A Python object with <c>__arrow_c_stream__</c>, readable once.</returns>
    public static PyObject Export(IArrowArrayStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var gil = new GilScope();
        return PyObject.FromNewReference(PyArrowInterop.ExportOwned(stream));
    }

    /// <summary>
    /// Wraps <paramref name="batch"/> as a <c>pydotnet.ArrowStream</c> of one batch for a
    /// Python Arrow consumer, without copying. The Python object owns the batch from here.
    /// </summary>
    /// <param name="batch">The batch to hand over.</param>
    /// <returns>A Python object with <c>__arrow_c_stream__</c>, readable once.</returns>
    public static PyObject Export(RecordBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        using var gil = new GilScope();
        return PyObject.FromNewReference(PyArrowInterop.ExportOwned(batch));
    }
}
