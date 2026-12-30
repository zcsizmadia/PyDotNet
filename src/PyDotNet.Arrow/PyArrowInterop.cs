using System.ComponentModel;
using System.Runtime.InteropServices;

using Apache.Arrow;
using Apache.Arrow.C;
using Apache.Arrow.Ipc;

using PyDotNet.Exceptions;
using PyDotNet.Exports;
using PyDotNet.Native;
using PyDotNet.Types;

namespace PyDotNet.Arrow;

/// <summary>
/// Exchanges Apache.Arrow data with Python through the Arrow PyCapsule interface, without
/// copying. Used by code PyDotNet generates for exported methods whose parameters or
/// results are <see cref="RecordBatch"/> or <see cref="IArrowArrayStream"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Parameters</b> are lent for the call. The generated wrapper disposes what it
/// imported when the method returns, which hands the buffers back to Python. A method that
/// keeps data must copy it.
/// </para>
/// <para>
/// <b>Results</b> are handed over, as returning an <see cref="IDisposable"/> usually is:
/// the exported stream disposes the batch or stream once Python releases it. Apache.Arrow
/// reference-counts exported buffers, so Python's arrays stay valid after that.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static unsafe class PyArrowInterop
{
    // Capsule names the Arrow PyCapsule interface requires. CPython keeps the pointer.
    private static readonly byte[] _streamCapsuleName = "arrow_array_stream\0"u8.ToArray();
    private static readonly GCHandle _streamCapsuleNamePin = GCHandle.Alloc(_streamCapsuleName, GCHandleType.Pinned);

    /// <summary>
    /// Imports a Python object as one record batch: one with <c>__arrow_c_array__</c>, such
    /// as a <c>pyarrow.RecordBatch</c>, or one with <c>__arrow_c_stream__</c> that holds
    /// exactly one batch. The caller holds the GIL, and owns the result.
    /// </summary>
    /// <param name="value">The argument, as converted from Python.</param>
    /// <param name="argument">Names the argument in errors, such as <c>C.m() argument 'x'</c>.</param>
    /// <param name="allowNull">Whether <c>None</c> is accepted, as <see langword="null"/>.</param>
    /// <exception cref="InvalidCastException">
    /// The value is not Arrow data, or is a stream of more or fewer than one batch. Python
    /// sees a <c>TypeError</c>.
    /// </exception>
    public static PyArrowArgument<RecordBatch> ImportRecordBatch(PyObject? value, string argument, bool allowNull) =>
        Lend(ImportRecordBatchCore(value, argument, allowNull));

    internal static RecordBatch? ImportRecordBatchCore(PyObject? value, string argument, bool allowNull)
    {
        if (IsNone(value))
        {
            return allowNull ? null : throw Error(argument, "an Arrow record batch", "got None");
        }

        if (NativeMethods.PyObject_HasAttrString(value!.Handle, "__arrow_c_array__") != 0)
        {
            return ImportArray(value, argument);
        }

        if (NativeMethods.PyObject_HasAttrString(value.Handle, "__arrow_c_stream__") == 0)
        {
            throw Error(
                argument,
                "an Arrow record batch",
                $"got Python '{PyDotNet.Marshaling.TypeConverter.GetPythonTypeName(value.Handle)}', which has neither __arrow_c_array__ nor __arrow_c_stream__");
        }

        using var stream = ImportStreamCore(value, argument);
        var first = Next(stream);
        if (first is null)
        {
            throw Error(argument, "an Arrow record batch", "got a stream with no record batches");
        }

        try
        {
            using var second = Next(stream);
            if (second is not null)
            {
                throw Error(
                    argument,
                    "an Arrow record batch",
                    "got a stream of more than one; declare the parameter IArrowArrayStream to read them all");
            }
        }
        catch
        {
            first.Dispose();
            throw;
        }

        return first;
    }

    /// <summary>
    /// Imports a Python object with <c>__arrow_c_stream__</c> as a stream: a pyarrow
    /// <c>Table</c> or <c>RecordBatchReader</c>, a Polars or pandas <c>DataFrame</c>. The
    /// caller holds the GIL, and owns the result.
    /// </summary>
    /// <param name="value">The argument, as converted from Python.</param>
    /// <param name="argument">Names the argument in errors, such as <c>C.m() argument 'x'</c>.</param>
    /// <param name="allowNull">Whether <c>None</c> is accepted, as <see langword="null"/>.</param>
    /// <exception cref="InvalidCastException">The value is not an Arrow stream. Python sees a <c>TypeError</c>.</exception>
    public static PyArrowArgument<IArrowArrayStream> ImportStream(PyObject? value, string argument, bool allowNull)
    {
        if (IsNone(value))
        {
            return allowNull ? Lend<IArrowArrayStream>(null) : throw Error(argument, "an Arrow stream", "got None");
        }

        return Lend(ImportCheckedStream(value!, argument));
    }

    /// <summary>
    /// Imports <paramref name="value"/>'s <c>__arrow_c_stream__</c>. The caller holds the
    /// GIL, and owns the result.
    /// </summary>
    internal static IArrowArrayStream ImportCheckedStream(PyObject value, string argument)
    {
        if (NativeMethods.PyObject_HasAttrString(value.Handle, "__arrow_c_stream__") == 0)
        {
            throw Error(
                argument,
                "an Arrow stream",
                $"got Python '{PyDotNet.Marshaling.TypeConverter.GetPythonTypeName(value.Handle)}', which has no __arrow_c_stream__");
        }

        return ImportStreamCore(value, argument);
    }

    /// <summary>
    /// Exports <paramref name="stream"/> as a <c>pydotnet.ArrowStream</c>, which owns it from
    /// here. Returns a new reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr ExportOwned(IArrowArrayStream stream) => ToPython(stream);

    /// <summary>
    /// Exports <paramref name="batch"/> as a <c>pydotnet.ArrowStream</c> of one batch, which
    /// owns it from here. Returns a new reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr ExportOwned(RecordBatch batch) => ToPython(new SingleBatchStream(batch));

    /// <summary>
    /// Hands <paramref name="batch"/> to Python as a <c>pydotnet.ArrowStream</c> of one
    /// batch, or <c>None</c>. The stream owns the batch from here.
    /// </summary>
    public static PyDeferredResult? Export(RecordBatch? batch)
    {
        if (batch is null)
        {
            return null;
        }

        HandOver(batch);
        return Export(new SingleBatchStream(batch));
    }

    /// <summary>
    /// Hands <paramref name="stream"/> to Python as a <c>pydotnet.ArrowStream</c>, or
    /// <c>None</c>. The exported stream owns it from here.
    /// </summary>
    public static PyDeferredResult? Export(IArrowArrayStream? stream)
    {
        if (stream is null)
        {
            return null;
        }

        HandOver(stream);
        return new PyDeferredResult(() => ToPython(stream));
    }

    /// <summary>A task's batch, handed to Python as <see cref="Export(RecordBatch?)"/> does.</summary>
    public static async Task<PyDeferredResult?> ExportAsync(Task<RecordBatch> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Export(await task.ConfigureAwait(false));
    }

    /// <summary>A task's batch, handed to Python as <see cref="Export(RecordBatch?)"/> does.</summary>
    public static async Task<PyDeferredResult?> ExportAsync(ValueTask<RecordBatch> task) =>
        Export(await task.ConfigureAwait(false));

    /// <summary>A task's stream, handed to Python as <see cref="Export(IArrowArrayStream?)"/> does.</summary>
    public static async Task<PyDeferredResult?> ExportAsync(Task<IArrowArrayStream> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Export(await task.ConfigureAwait(false));
    }

    /// <summary>A task's stream, handed to Python as <see cref="Export(IArrowArrayStream?)"/> does.</summary>
    public static async Task<PyDeferredResult?> ExportAsync(ValueTask<IArrowArrayStream> task) =>
        Export(await task.ConfigureAwait(false));

    private static bool IsNone(PyObject? value) => value is null || value.IsNone;

    /// <summary>The arguments lent to the call running on this thread.</summary>
    [ThreadStatic]
    private static List<ILent>? _lent;

    private static PyArrowArgument<T> Lend<T>(T? value)
        where T : class, IDisposable
    {
        var argument = new PyArrowArgument<T>(value);
        if (value is not null)
        {
            (_lent ??= []).Add(argument);
        }

        return argument;
    }

    internal static void Return(ILent argument) => _lent?.Remove(argument);

    /// <summary>
    /// Passes ownership of <paramref name="value"/> to its export, if it is an argument of
    /// the current call: a method that returns what it was given.
    /// </summary>
    private static void HandOver(object value)
    {
        if (_lent is null)
        {
            return;
        }

        foreach (var argument in _lent.Where(a => ReferenceEquals(a.Value, value)))
        {
            argument.HandOver();
        }
    }

    /// <summary>An argument lent to a call.</summary>
    internal interface ILent
    {
        object? Value { get; }

        void HandOver();
    }

    private static RecordBatch? Next(IArrowArrayStream stream) =>

        // An imported stream reads synchronously: the C callbacks do the work.
        stream.ReadNextRecordBatchAsync().AsTask().GetAwaiter().GetResult();

    private static RecordBatch ImportArray(PyObject value, string argument)
    {
        var pair = Call(value, "__arrow_c_array__", argument);
        try
        {
            var schemaCapsule = NativeMethods.PyTuple_GetItem(pair, 0); // borrowed
            var arrayCapsule = NativeMethods.PyTuple_GetItem(pair, 1); // borrowed
            if (schemaCapsule == IntPtr.Zero || arrayCapsule == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                throw Error(argument, "an Arrow record batch", "__arrow_c_array__ did not return a (schema, array) pair");
            }

            var schema = CArrowSchemaImporter.ImportSchema((CArrowSchema*)Pointer(schemaCapsule, "arrow_schema", argument));
            return CArrowArrayImporter.ImportRecordBatch((CArrowArray*)Pointer(arrayCapsule, "arrow_array", argument), schema);
        }
        finally
        {
            NativeMethods.Py_DecRef(pair);
        }
    }

    private static IArrowArrayStream ImportStreamCore(PyObject value, string argument)
    {
        var capsule = Call(value, "__arrow_c_stream__", argument);
        try
        {
            // Moves the stream out of the capsule: its destructor then finds it released.
            return CArrowArrayStreamImporter.ImportArrayStream(
                (CArrowArrayStream*)Pointer(capsule, "arrow_array_stream", argument));
        }
        finally
        {
            NativeMethods.Py_DecRef(capsule);
        }
    }

    /// <summary>Calls <paramref name="method"/> on <paramref name="value"/>. Returns a new reference.</summary>
    private static IntPtr Call(PyObject value, string method, string argument)
    {
        var bound = NativeMethods.PyObject_GetAttrString(value.Handle, method);
        if (bound == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
        }

        try
        {
            var result = NativeMethods.PyObject_CallObject(bound, IntPtr.Zero);
            if (result == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
                throw new PyInteropException($"{argument}: {method}() returned NULL without an exception.");
            }

            return result;
        }
        finally
        {
            NativeMethods.Py_DecRef(bound);
        }
    }

    private static IntPtr Pointer(IntPtr capsule, string name, string argument)
    {
        var pointer = NativeMethods.PyCapsule_GetPointer(capsule, name);
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            throw Error(argument, "Arrow data", $"got a capsule that is not an '{name}'");
        }

        return pointer;
    }

    /// <summary>Exports <paramref name="stream"/> as a <c>pydotnet.ArrowStream</c>. The caller holds the GIL.</summary>
    private static IntPtr ToPython(IArrowArrayStream stream)
    {
        var exported = CArrowArrayStream.Create();
        try
        {
            CArrowArrayStreamExporter.ExportArrayStream(stream, exported);
        }
        catch
        {
            CArrowArrayStream.Free(exported);
            stream.Dispose();
            throw;
        }

        // From here the C stream owns the .NET one: releasing it disposes the stream.
        var capsule = NativeMethods.PyCapsule_NewRaw(
            (IntPtr)exported,
            _streamCapsuleNamePin.AddrOfPinnedObject(),
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&StreamCapsuleDestructor);

        if (capsule == IntPtr.Zero)
        {
            CArrowArrayStream.Free(exported);
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("PyCapsule_New returned null while exporting an Arrow stream.");
        }

        return PyExportRuntime.ToArrowStream(capsule);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void StreamCapsuleDestructor(IntPtr capsule)
    {
        var pointer = NativeMethods.PyCapsule_GetPointerRaw(capsule, _streamCapsuleNamePin.AddrOfPinnedObject());
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return;
        }

        // Releases the stream if no consumer took it over, then frees the struct.
        CArrowArrayStream.Free((CArrowArrayStream*)pointer);
    }

    private static InvalidCastException Error(string argument, string expected, string problem) =>
        new($"{argument}: expected {expected}, {problem}.");

    /// <summary>A stream of one batch, which it owns.</summary>
    private sealed class SingleBatchStream : IArrowArrayStream
    {
        private readonly RecordBatch _batch;
        private bool _read;

        internal SingleBatchStream(RecordBatch batch) => _batch = batch;

        public Schema Schema => _batch.Schema;

        public ValueTask<RecordBatch> ReadNextRecordBatchAsync(CancellationToken cancellationToken = default)
        {
            // Exported, the batch's buffers are reference-counted, so the stream can still
            // dispose it at the end; until then it stays the stream's.
            var next = _read ? null : _batch;
            _read = true;
            return new ValueTask<RecordBatch>(next!);
        }

        public void Dispose() => _batch.Dispose();
    }
}
