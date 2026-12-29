using PyDotNet.Exceptions;

namespace PyDotNet.NumPy;

/// <summary>
/// A linear algebra operation failed: NumPy raised <c>numpy.linalg.LinAlgError</c>, for
/// example because a matrix is singular or a decomposition didn't converge.
/// </summary>
/// <remarks>
/// The original <see cref="PythonException"/>, with its traceback, is the
/// <see cref="Exception.InnerException"/>.
/// </remarks>
public sealed class NumpyLinAlgException : Exception
{
    /// <summary>Creates the exception.</summary>
    public NumpyLinAlgException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public NumpyLinAlgException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the Python exception that caused it.</summary>
    public NumpyLinAlgException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
