using System.Runtime.InteropServices;
using System.Text;

using PyDotNet.Exceptions;
using PyDotNet.Runtime;
using PyDotNet.Types;

namespace PyDotNet.Embedding;

/// <summary>
/// The functions a Python process calls after loading the CLR. Python obtains each one
/// through hostfxr's <c>load_assembly_and_get_function_pointer</c> and calls it with
/// <c>ctypes</c>, which releases the GIL for the duration of the call.
/// </summary>
/// <remarks>
/// <para>
/// Every entry point is <see cref="UnmanagedCallersOnlyAttribute"/>, and a managed
/// exception unwinding into the caller's native frames is undefined behaviour. Each one
/// therefore catches everything and reports it as a status code, with the message written
/// into a caller-supplied UTF-8 buffer.
/// </para>
/// <para>
/// Status codes: <c>0</c> success; <c>-1</c> failure, message in the buffer; a value
/// below <c>-1</c> means the buffer was too small, and its negation is the size needed.
/// </para>
/// </remarks>
public static unsafe class EntryPoints
{
    private const int Failure = -1;

    /// <summary>
    /// Starts PyDotNet bound to the hosting interpreter. Idempotent.
    /// </summary>
    /// <param name="pythonHandle">
    /// The handle the host's Python symbols resolve through: <c>ctypes.pythonapi._handle</c>.
    /// </param>
    /// <param name="error">Receives a UTF-8 message on failure.</param>
    /// <param name="capacity">Size of <paramref name="error"/> in bytes.</param>
    [UnmanagedCallersOnly]
    public static int Attach(IntPtr pythonHandle, byte* error, int capacity)
    {
        try
        {
            PyRuntime.AttachToHost(pythonHandle);
            return 0;
        }
        catch (Exception ex)
        {
            return Report(ex, error, capacity);
        }
    }

    /// <summary>
    /// Releases every Python reference PyDotNet holds and stops it touching the interpreter
    /// again. Called from the host's <c>atexit</c>, before the interpreter is finalized.
    /// </summary>
    [UnmanagedCallersOnly]
    public static int Detach(byte* error, int capacity)
    {
        try
        {
            PyRuntime.DetachFromHost();
            return 0;
        }
        catch (Exception ex)
        {
            return Report(ex, error, capacity);
        }
    }

    /// <summary>
    /// Evaluates a Python expression through PyDotNet's own API, in the hosting
    /// interpreter, and writes <c>str()</c> of the result.
    /// </summary>
    /// <remarks>
    /// The Phase 1 demonstration: C# called from Python, using PyDotNet's bindings against
    /// the interpreter that called it.
    /// </remarks>
    /// <param name="expression">A NUL-terminated UTF-8 expression.</param>
    /// <param name="output">Receives the UTF-8 result on success, or a message on failure.</param>
    /// <param name="capacity">Size of <paramref name="output"/> in bytes.</param>
    /// <returns>The length written on success, or a status code below zero.</returns>
    [UnmanagedCallersOnly]
    public static int Evaluate(byte* expression, byte* output, int capacity)
    {
        try
        {
            var text = Marshal.PtrToStringUTF8((IntPtr)expression)
                ?? throw new ArgumentNullException(nameof(expression));

            using var interpreter = PyRuntime.CreateInterpreter();
            using var result = interpreter.Evaluate(text);

            return Write(result.ToString(), output, capacity);
        }
        catch (Exception ex)
        {
            return Report(ex, output, capacity);
        }
    }

    // Objects deliberately kept past the call, so that a test can exit the host while .NET
    // still holds Python references. See Retain.
    private static readonly List<PyObject> _retained = [];

    /// <summary>
    /// Evaluates <paramref name="expression"/> and keeps the result alive in .NET, and
    /// creates <paramref name="abandoned"/> more results that are dropped without being
    /// disposed, leaving them to the finalizer.
    /// </summary>
    /// <remarks>
    /// Exists for the exit-time tests: a host that exits while .NET holds Python
    /// references, both reachable and awaiting finalization, must neither crash nor hang.
    /// </remarks>
    [UnmanagedCallersOnly]
    public static int Retain(byte* expression, int abandoned, byte* error, int capacity)
    {
        try
        {
            var text = Marshal.PtrToStringUTF8((IntPtr)expression)
                ?? throw new ArgumentNullException(nameof(expression));

            using var interpreter = PyRuntime.CreateInterpreter();

            lock (_retained)
            {
                _retained.Add(interpreter.Evaluate(text));
            }

            for (var i = 0; i < abandoned; i++)
            {
                _ = interpreter.Evaluate(text);
            }

            return 0;
        }
        catch (Exception ex)
        {
            return Report(ex, error, capacity);
        }
    }

    private static int Report(Exception exception, byte* buffer, int capacity)
    {
        // An error that started in Python is named by its Python type, so the host sees
        // the ZeroDivisionError it raised rather than the .NET wrapper around it.
        var type = exception is PythonException pythonException
            ? pythonException.PythonExceptionType
            : exception.GetType().Name;

        var written = Write($"{type}: {exception.Message}", buffer, capacity);
        return written < 0 ? written : Failure;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as UTF-8 and returns its length, or the negated size
    /// needed when it does not fit. Never returns <c>-1</c>, which means failure.
    /// </summary>
    private static int Write(string text, byte* buffer, int capacity)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (buffer == null || bytes.Length > capacity)
        {
            return -Math.Max(bytes.Length, 2);
        }

        bytes.CopyTo(new Span<byte>(buffer, capacity));
        return bytes.Length;
    }
}
