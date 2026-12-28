using System.ComponentModel;

using PyDotNet.Types;

namespace PyDotNet.Exports;

/// <summary>
/// A .NET object crossing to Python as an opaque <c>pydotnet.Handle</c>: Python can hold it
/// and pass it back, but not look inside. Used by generated code for values whose type is
/// neither exported nor converted.
/// </summary>
/// <remarks>
/// Handles appear only where generated code asks for them. Conversion of an unknown type
/// elsewhere still fails, as it always has, rather than quietly producing a handle.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyHandle
{
    private PyHandle(object value) => Value = value;

    /// <summary>The wrapped object.</summary>
    public object Value { get; }

    /// <summary>
    /// Marks <paramref name="value"/> for conversion to a handle, or returns
    /// <see langword="null"/>, which converts to <c>None</c>.
    /// </summary>
    public static PyHandle? Wrap(object? value) => value is null ? null : new PyHandle(value);

    /// <summary>A task's result, marked for conversion to a handle.</summary>
    public static async Task<PyHandle?> WrapAsync<T>(Task<T> task)
    {
        ArgumentNullException.ThrowIfNull(task);
        return Wrap(await task.ConfigureAwait(false));
    }

    /// <summary>A task's result, marked for conversion to a handle.</summary>
    public static async Task<PyHandle?> WrapAsync<T>(ValueTask<T> task) =>
        Wrap(await task.ConfigureAwait(false));

    /// <summary>
    /// Recovers the object behind a handle passed from Python.
    /// </summary>
    /// <param name="value">The argument, as converted from Python.</param>
    /// <param name="argument">Names the argument in the error, such as <c>C.m() argument 'x'</c>.</param>
    /// <param name="allowNull">
    /// Whether <c>None</c> is accepted, as <see langword="null"/>: true for a nullable
    /// parameter, or one whose default is null.
    /// </param>
    /// <exception cref="InvalidCastException">
    /// <paramref name="value"/> is not a <typeparamref name="T"/>, which Python sees as a
    /// <c>TypeError</c>.
    /// </exception>
    public static T Unwrap<T>(object? value, string argument, bool allowNull)
    {
        if (value is T typed)
        {
            return typed;
        }

        // The argument arrives as an object parameter, and the converter hands an object
        // parameter Python's None wrapped rather than as null. Called with the GIL held.
        if (value is PyObject wrapped && Marshaling.TypeConverter.IsNone(wrapped.Handle))
        {
            wrapped.Dispose();
            value = null;
        }

        if (value is null && allowNull && default(T) is null)
        {
            return default!;
        }

        string got;
        if (value is PyObject python)
        {
            got = $"Python '{Marshaling.TypeConverter.GetPythonTypeName(python.Handle)}'";
            python.Dispose();
        }
        else
        {
            got = value is null ? "None" : $"a value of .NET type '{value.GetType().FullName}'";
        }

        throw new InvalidCastException($"{argument}: expected a handle to '{typeof(T).FullName}', got {got}.");
    }
}
