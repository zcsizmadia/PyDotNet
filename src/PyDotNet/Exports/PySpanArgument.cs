using System.ComponentModel;

using PyDotNet.Exceptions;
using PyDotNet.Types;

namespace PyDotNet.Exports;

/// <summary>
/// A Python buffer lent to an exported method as a <see cref="Span{T}"/> or
/// <see cref="ReadOnlySpan{T}"/> parameter, without copying. Used by generated code: the
/// wrapper acquires it, passes the span, and disposes it when the method returns, which
/// is as long as a span parameter may be used.
/// </summary>
/// <typeparam name="T">The element type, a primitive number.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PySpanArgument<T> : IDisposable
    where T : unmanaged
{
    private readonly PyBuffer _buffer;

    internal PySpanArgument(PyBuffer buffer) => _buffer = buffer;

    /// <summary>The buffer's memory, writable.</summary>
    public Span<T> Span => _buffer.AsSpan<T>();

    /// <summary>The buffer's memory.</summary>
    public ReadOnlySpan<T> ReadOnlySpan => _buffer.AsReadOnlySpan<T>();

    /// <summary>Releases the buffer.</summary>
    public void Dispose() => _buffer.Dispose();
}

/// <summary>Acquires <see cref="PySpanArgument{T}"/>s for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PySpanArgument
{
    /// <summary>
    /// Acquires <paramref name="value"/>'s buffer and checks that a span of
    /// <typeparamref name="T"/> can be laid over it. The caller holds the GIL.
    /// </summary>
    /// <param name="value">The argument, as converted from Python.</param>
    /// <param name="writable">Whether the method writes to it: a <see cref="Span{T}"/> parameter.</param>
    /// <param name="argument">Names the argument in errors, such as <c>C.m() argument 'x'</c>.</param>
    /// <typeparam name="T">The element type, a primitive number.</typeparam>
    /// <exception cref="InvalidCastException">
    /// The value is not a contiguous buffer of <typeparamref name="T"/>, or is read-only
    /// where it must be written. Python sees a <c>TypeError</c>.
    /// </exception>
    public static PySpanArgument<T> Acquire<T>(PyObject? value, bool writable, string argument)
        where T : unmanaged
    {
        if (value is null || value.IsNone)
        {
            throw Error<T>(argument, "got None");
        }

        PyBuffer buffer;
        try
        {
            buffer = PyBuffer.Acquire(value, writable);
        }
        catch (PythonException) when (writable && SupportsReadOnlyBuffer(value))
        {
            throw Error<T>(argument, "the buffer is read-only, and this parameter writes to it");
        }
        catch (PythonException)
        {
            throw Error<T>(argument, $"got Python '{Marshaling.TypeConverter.GetPythonTypeName(value.Handle)}', which does not support the buffer protocol");
        }

        try
        {
            if (!buffer.IsContiguous)
            {
                throw Error<T>(argument, "the buffer is not contiguous; pass a contiguous copy");
            }

            var format = buffer.Format ?? "B";
            if (!Matches<T>(format, buffer.ItemSize))
            {
                throw Error<T>(argument, $"got elements of format '{format}' and size {buffer.ItemSize}");
            }

            return new PySpanArgument<T>(buffer);
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private static bool SupportsReadOnlyBuffer(PyObject value)
    {
        try
        {
            PyBuffer.Acquire(value, writable: false).Dispose();
            return true;
        }
        catch (PythonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a buffer's elements are <typeparamref name="T"/>: the same kind of number
    /// (signed, unsigned or floating) and the same size. Compared by size rather than by
    /// format letter, because <c>l</c> is 4 bytes on Windows and 8 on Linux.
    /// </summary>
    private static unsafe bool Matches<T>(string format, int itemSize)
        where T : unmanaged
    {
        // Native or little-endian only: '>' and '!' are big-endian.
        var letters = format.TrimStart('@', '=', '<');
        if (letters.Length != 1 || itemSize != sizeof(T))
        {
            return false;
        }

        return letters[0] switch
        {
            'b' or 'h' or 'i' or 'l' or 'q' or 'n' => Kind<T>() == NumberKind.Signed,
            'B' or 'H' or 'I' or 'L' or 'Q' or 'N' => Kind<T>() == NumberKind.Unsigned,
            'e' or 'f' or 'd' => Kind<T>() == NumberKind.Floating,
            _ => false,
        };
    }

    private static NumberKind Kind<T>() =>
        typeof(T) == typeof(sbyte) || typeof(T) == typeof(short) || typeof(T) == typeof(int) || typeof(T) == typeof(long)
            ? NumberKind.Signed
            : typeof(T) == typeof(byte) || typeof(T) == typeof(ushort) || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong)
                ? NumberKind.Unsigned
                : typeof(T) == typeof(float) || typeof(T) == typeof(double)
                    ? NumberKind.Floating
                    : NumberKind.Other;

    private static InvalidCastException Error<T>(string argument, string problem) =>
        new($"{argument}: expected a contiguous buffer of {typeof(T).Name} values, {problem}.");

    private enum NumberKind
    {
        Other,
        Signed,
        Unsigned,
        Floating,
    }
}
