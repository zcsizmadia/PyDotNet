using PyDotNet.Types;

namespace PyDotNet.DataFrames;

/// <summary>
/// Wraps a Python Series (Pandas <c>Series</c> or Polars <c>Series</c>) for typed access from .NET.
/// </summary>
/// <remarks>
/// Obtain instances via <see cref="DataFrame.this[string]"/>.
/// Dispose after use to release the Python object reference.
/// </remarks>
public sealed class Series : IDisposable
{
    private readonly PyObject _obj;
    private bool _disposed;

    internal Series(PyObject obj)
    {
        _obj = obj;
    }

    // ── Metadata ──────────────────────────────────────────────────────────

    /// <summary>Number of elements in the series.</summary>
    public long Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _obj.Length;
        }
    }

    // ── Data extraction ───────────────────────────────────────────────────

    /// <summary>
    /// Copies all values into a managed array.
    /// Calls <c>.to_numpy()</c> internally and reads via the Python buffer protocol.
    /// Supported for numeric column types (int8–int64, uint8–uint64, float16–float64), bool,
    /// and datetime64 / timedelta64 read as <c>long</c>.
    /// </summary>
    /// <typeparam name="T">Unmanaged element type matching the column's dtype.</typeparam>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T"/> doesn't match the dtype <c>to_numpy()</c> produced. An integer
    /// column with nulls converts to <c>float64</c>, with the nulls as NaN, so read it as
    /// <c>double</c>.
    /// </exception>
    public T[] ToArray<T>()
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var toNumpy = _obj.GetAttr("to_numpy");
        using var arr = toNumpy.Call();

        using (var dtype = arr.GetAttr("dtype"))
        {
            using var kindObj = dtype.GetAttr("kind");
            using var sizeObj = dtype.GetAttr("itemsize");
            var kind = kindObj.As<string>();
            var size = sizeObj.As<int>();
            if (!Matches<T>(kind, size))
            {
                var hint = kind == "f" && ExpectedKind<T>() is "i" or "u"
                    ? " An integer column with nulls converts to float64, with the nulls as NaN; read it as double."
                    : string.Empty;
                throw new InvalidOperationException(
                    $"The series converts to a NumPy {dtype} array, which can't be read as {typeof(T).Name}.{hint}");
            }
        }

        using var buf = arr.AsBuffer();
        return buf.AsSpan<T>().ToArray();
    }

    // NumPy dtype kind for T: i signed, u unsigned, f float, b bool.
    private static string? ExpectedKind<T>() => typeof(T) switch
    {
        var t when t == typeof(sbyte) || t == typeof(short) || t == typeof(int) || t == typeof(long) => "i",
        var t when t == typeof(byte) || t == typeof(ushort) || t == typeof(uint) || t == typeof(ulong) => "u",
        var t when t == typeof(Half) || t == typeof(float) || t == typeof(double) => "f",
        var t when t == typeof(bool) => "b",
        _ => null,
    };

    private static unsafe bool Matches<T>(string kind, int itemSize)
        where T : unmanaged
    {
        if (itemSize != sizeof(T))
        {
            return false;
        }

        // datetime64 and timedelta64 are int64 counts underneath.
        return kind == ExpectedKind<T>() || (kind is "M" or "m" && typeof(T) == typeof(long));
    }

    /// <summary>
    /// Copies all string values into a managed array.
    /// Works with Pandas and Polars object/string columns.
    /// </summary>
    public string[] ToStringArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var toList = _obj.GetAttr("to_list");
        using var pyList = toList.Call();

        var len = (int)pyList.Length;
        var result = new string[len];

        for (int i = 0; i < len; i++)
        {
            using var item = pyList[(long)i];
            result[i] = item.As<string>();
        }

        return result;
    }

    // ── Statistical aggregations ──────────────────────────────────────────

    /// <summary>Returns the mean value of all elements.</summary>
    public double Mean()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("mean");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the sum of all elements.</summary>
    public double Sum()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("sum");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the minimum value.</summary>
    public double Min()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("min");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the maximum value.</summary>
    public double Max()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("max");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>Returns the sample standard deviation (ddof=1).</summary>
    public double Std()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("std");
        using var result = fn.Call();
        return result.As<double>();
    }

    /// <summary>
    /// Returns a new <see cref="Series"/> containing only unique values.
    /// The caller must dispose the returned series.
    /// </summary>
    public Series Unique()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var fn = _obj.GetAttr("unique");
        var result = fn.Call(); // don't dispose — owned by returned Series
        return new Series(result);
    }

    // ── Comparisons ───────────────────────────────────────────────────────
    //
    // Each returns a boolean Series to pass to DataFrame.Filter. pandas and polars name
    // these identically, so there is no backend branch here — unlike almost everything on
    // DataFrame, and the reason a mask is the portable way to express a predicate.

    /// <summary>Elements equal to <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Eq(object value) => Compare("eq", value);

    /// <summary>Elements not equal to <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Ne(object value) => Compare("ne", value);

    /// <summary>Elements greater than <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Gt(object value) => Compare("gt", value);

    /// <summary>Elements greater than or equal to <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Ge(object value) => Compare("ge", value);

    /// <summary>Elements less than <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Lt(object value) => Compare("lt", value);

    /// <summary>Elements less than or equal to <paramref name="value"/>.</summary>
    /// <param name="value">The value to compare against.</param>
    /// <returns>A boolean Series. The caller must dispose it.</returns>
    public Series Le(object value) => Compare("le", value);

    private Series Compare(string method, object value)
    {
        ArgumentNullException.ThrowIfNull(value);
        ObjectDisposedException.ThrowIf(_disposed, this);

        using var fn = _obj.GetAttr(method);
        var result = fn.Call(value); // don't dispose — owned by returned Series
        return new Series(result);
    }

    // ── Internal access ───────────────────────────────────────────────────

    // Exposed for DataFrame.Filter to build equality mask via series.eq(value).
    internal PyObject PyObj => _obj;

    // ── Disposal ──────────────────────────────────────────────────────────

    /// <summary>Releases the Python object reference.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _obj.Dispose();
    }
}
