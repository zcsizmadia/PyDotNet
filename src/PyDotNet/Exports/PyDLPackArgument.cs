using System.ComponentModel;

using PyDotNet.Exceptions;
using PyDotNet.Native;
using PyDotNet.Types;

namespace PyDotNet.Exports;

/// <summary>
/// Imports <see cref="DLPackTensor"/> parameters for generated code: the wrapper imports
/// the argument, passes the tensor, and disposes it when the method returns, which hands
/// the tensor back to the array it came from.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PyDLPackArgument
{
    /// <summary>
    /// Imports <paramref name="value"/> through its <c>__dlpack__</c> method, without copying.
    /// The caller holds the GIL, and owns the result.
    /// </summary>
    /// <param name="value">The argument, as converted from Python.</param>
    /// <param name="argument">Names the argument in errors, such as <c>C.m() argument 'x'</c>.</param>
    /// <param name="allowNull">Whether <c>None</c> is accepted, as <see langword="null"/>.</param>
    /// <exception cref="InvalidCastException">
    /// The value doesn't support the DLPack protocol. Python sees a <c>TypeError</c>.
    /// </exception>
    public static DLPackTensor? Import(PyObject? value, string argument, bool allowNull)
    {
        if (value is null || value.IsNone)
        {
            return allowNull ? null : throw Error(argument, "got None");
        }

        if (NativeMethods.PyObject_HasAttrString(value.Handle, "__dlpack__") == 0)
        {
            throw Error(argument, $"got Python '{Marshaling.TypeConverter.GetPythonTypeName(value.Handle)}', which does not support DLPack");
        }

        try
        {
            return DLPackTensor.From(value);
        }
        catch (Exception ex) when (ex is PythonException or PyInteropException)
        {
            throw Error(argument, ex.Message);
        }
    }

    private static InvalidCastException Error(string argument, string problem) =>
        new($"{argument}: expected an array with __dlpack__, such as a NumPy array or a PyTorch tensor; {problem}.");
}
