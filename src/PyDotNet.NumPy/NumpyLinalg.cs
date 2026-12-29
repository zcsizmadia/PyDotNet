using PyDotNet.Exceptions;
using PyDotNet.Types;

namespace PyDotNet.NumPy;

/// <summary>
/// A subset of <c>numpy.linalg</c>, through <see cref="NumpyModule.Linalg"/>. A
/// <c>LinAlgError</c> (a singular matrix, a decomposition that doesn't converge) is thrown as
/// <see cref="NumpyLinAlgException"/>; every array returned is owned by the caller.
/// </summary>
public sealed class NumpyLinalg
{
    // Not owned: NumpyModule disposes it.
    private readonly PyObject _linalg;

    internal NumpyLinalg(PyObject linalg)
    {
        _linalg = linalg;
    }

    /// <summary>The inverse of a square matrix (<c>linalg.inv</c>).</summary>
    public NdArray Inv(NdArray a) => new(Call("inv", NotNull(a).PyObject));

    /// <summary>Solves <c>a @ x = b</c> for <c>x</c> (<c>linalg.solve</c>); <paramref name="a"/> must be square and non-singular.</summary>
    public NdArray Solve(NdArray a, NdArray b) => new(Call("solve", NotNull(a).PyObject, NotNull(b).PyObject));

    /// <summary>The determinant of a square matrix (<c>linalg.det</c>).</summary>
    public double Det(NdArray a)
    {
        using var result = Call("det", NotNull(a).PyObject);
        return result.As<double>();
    }

    /// <summary>
    /// The norm of <paramref name="a"/> (<c>linalg.norm</c>): the 2-norm of a vector, or the
    /// Frobenius norm of a matrix.
    /// </summary>
    public double Norm(NdArray a)
    {
        using var result = Call("norm", NotNull(a).PyObject);
        return result.As<double>();
    }

    /// <summary>
    /// The eigenvalues and right eigenvectors (columns) of a square matrix (<c>linalg.eig</c>).
    /// For a general matrix they can be complex, which <see cref="NdArray"/> doesn't read into
    /// .NET yet; for a symmetric matrix use <see cref="Eigh"/>, which is always real.
    /// </summary>
    public (NdArray Values, NdArray Vectors) Eig(NdArray a) => Pair(Call("eig", NotNull(a).PyObject));

    /// <summary>
    /// The eigenvalues, in ascending order, and eigenvectors (columns) of a symmetric or
    /// Hermitian matrix (<c>linalg.eigh</c>).
    /// </summary>
    public (NdArray Values, NdArray Vectors) Eigh(NdArray a) => Pair(Call("eigh", NotNull(a).PyObject));

    /// <summary>
    /// The reduced singular value decomposition <c>a = U @ diag(S) @ Vh</c>
    /// (<c>linalg.svd(a, full_matrices=False)</c>), with <c>S</c> in descending order.
    /// </summary>
    public (NdArray U, NdArray S, NdArray Vh) Svd(NdArray a)
    {
        using var result = CallKw("svd", [NotNull(a).PyObject], new() { ["full_matrices"] = false });
        return (Item(result, 0), Item(result, 1), Item(result, 2));
    }

    /// <summary>The reduced QR decomposition <c>a = Q @ R</c> (<c>linalg.qr</c>).</summary>
    public (NdArray Q, NdArray R) Qr(NdArray a) => Pair(Call("qr", NotNull(a).PyObject));

    /// <summary>
    /// The least-squares solution <c>x</c> minimising <c>‖a @ x - b‖</c>
    /// (<c>linalg.lstsq(a, b, rcond=None)</c>), and the rank of <paramref name="a"/>.
    /// </summary>
    public (NdArray Solution, long Rank) Lstsq(NdArray a, NdArray b)
    {
        using var result = CallKw("lstsq", [NotNull(a).PyObject, NotNull(b).PyObject], new() { ["rcond"] = null });
        using var rank = result[2];
        return (Item(result, 0), rank.As<long>());
    }

    private static NdArray NotNull(NdArray array, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(array))] string? name = null)
    {
        ArgumentNullException.ThrowIfNull(array, name);
        return array;
    }

    private PyObject Call(string name, params object?[] args) => CallKw(name, args, []);

    private PyObject CallKw(string name, object?[] args, Dictionary<string, object?> kwargs)
    {
        using var fn = _linalg.GetAttr(name);
        try
        {
            return kwargs.Count == 0 ? fn.Call(args) : fn.Call(args, kwargs);
        }
        catch (PythonException ex) when (ex.PythonExceptionType.EndsWith("LinAlgError", StringComparison.Ordinal))
        {
            throw new NumpyLinAlgException($"numpy.linalg.{name}: {ex.Message}", ex);
        }
    }

    private static (NdArray, NdArray) Pair(PyObject result)
    {
        using (result)
        {
            return (Item(result, 0), Item(result, 1));
        }
    }

    private static NdArray Item(PyObject sequence, long index) => new(sequence[index]);
}
