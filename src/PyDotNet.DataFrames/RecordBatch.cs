using System.Runtime.InteropServices;

using PyDotNet.DataFrames.Internal;
using PyDotNet.Native;

namespace PyDotNet.DataFrames;

/// <summary>
/// Represents one Arrow record batch returned from <see cref="ArrowBatchReader"/>.
/// Provides zero-copy access to fixed-width columns via <see cref="GetColumn{T}"/>.
/// </summary>
/// <remarks>
/// <para>
/// Spans returned by <see cref="GetColumn{T}"/> point directly into memory owned by the
/// Arrow producer (Python). They are valid only while this <see cref="RecordBatch"/> is
/// alive — reading them after <see cref="Dispose"/> is undefined behaviour.
/// </para>
/// <para>
/// <see cref="RecordBatch"/> objects are vended by <see cref="ArrowBatchReader.GetEnumerator"/>;
/// each one is disposed automatically when the <c>foreach</c> iteration advances to the
/// next batch or completes.
/// </para>
/// </remarks>
public sealed unsafe class RecordBatch : IDisposable
{
    private readonly GCHandle _arrayHandle;
    private readonly ColumnInfo[] _columns;
    private bool _disposed;

    internal RecordBatch(GCHandle arrayHandle, ColumnInfo[] columns)
    {
        _arrayHandle = arrayHandle;
        _columns = columns;
    }

    // ── Metadata ──────────────────────────────────────────────────────────

    /// <summary>Number of rows in this batch.</summary>
    public long RowCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var ptr = BatchPtr();
            return ptr->Length;
        }
    }

    /// <summary>Column descriptors in schema order.</summary>
    public IReadOnlyList<ColumnInfo> Schema => _columns;

    // ── Zero-copy column access ───────────────────────────────────────────

    /// <summary>
    /// Returns a zero-copy <see cref="ReadOnlySpan{T}"/> over the raw data buffer of a
    /// fixed-width column.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <typeparam name="T">
    /// Unmanaged element type. Must match the column's Arrow type exactly
    /// (e.g., <c>float</c> for <see cref="ColumnDType.Float32"/>). Temporal columns are
    /// read as their storage: <c>int</c> for date32 and time32, <c>long</c> for date64,
    /// time64, timestamp and duration; a float16 column as <see cref="Half"/>.
    /// </typeparam>
    /// <exception cref="ObjectDisposedException">Thrown when the batch has been disposed.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when <paramref name="name"/> is not a column.</exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <typeparamref name="T"/> doesn't match the column's type, when the column
    /// has no span form (booleans are bit-packed; strings, binary and nested types are
    /// variable-length), or when its data buffer is null.
    /// </exception>
    /// <remarks>
    /// <para>
    /// The returned span is only valid for the lifetime of this <see cref="RecordBatch"/>.
    /// Do not hold a reference to it after the enclosing <c>foreach</c> iteration ends.
    /// </para>
    /// <para>
    /// The span covers the values buffer only. Where a column has nulls, the slots for them
    /// hold unspecified values; the validity bitmap is not applied.
    /// </para>
    /// </remarks>
    public ReadOnlySpan<T> GetColumn<T>(string name)
        where T : unmanaged
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        var batchPtr = BatchPtr();
        var colIdx = FindColumnIndex(name);
        var info = _columns[colIdx];

        var expected = ArrowFormatHelper.SpanElementType(info);
        if (expected is null)
        {
            var hint = info.DType switch
            {
                ColumnDType.Bool => "a bit-packed boolean column, which has no span form",
                ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView
                    => "a string column; use GetStringColumn",
                _ => $"Arrow format '{info.Format}', which GetColumn<T> cannot read",
            };
            throw new InvalidOperationException($"Column '{name}' is {hint}.");
        }

        if (expected != typeof(T))
        {
            throw new InvalidOperationException(
                $"Column '{name}' holds {expected.Name} values; read it with GetColumn<{expected.Name}>, "
                + $"not GetColumn<{typeof(T).Name}>.");
        }

        var child = batchPtr->Children[colIdx];

        if (child->Buffers == null || child->Buffers[1] == null)
        {
            throw new InvalidOperationException(
                $"Column '{name}' has a null data buffer. " +
                "Only non-null fixed-width columns are supported by GetColumn<T>.");
        }

        var dataPtr = (T*)child->Buffers[1] + child->Offset;
        return new ReadOnlySpan<T>(dataPtr, (int)child->Length);
    }

    /// <summary>
    /// Copies string (UTF-8 variable-length) column data into a managed array.
    /// Requires the column to have type <see cref="ColumnDType.String"/>,
    /// <see cref="ColumnDType.LargeString"/> or <see cref="ColumnDType.StringView"/>.
    /// A null entry is returned as an empty string.
    /// </summary>
    /// <param name="name">Column name (case-sensitive).</param>
    /// <exception cref="InvalidOperationException">Thrown for non-string columns.</exception>
    public string[] GetStringColumn(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(name);

        var colIdx = FindColumnIndex(name);
        var info = _columns[colIdx];

        if (info.DType is not (ColumnDType.String or ColumnDType.LargeString or ColumnDType.StringView))
        {
            throw new InvalidOperationException(
                $"Column '{name}' has type {info.DType}; use GetColumn<T> for numeric types.");
        }

        var batchPtr = BatchPtr();
        var child = batchPtr->Children[colIdx];
        var rowCount = (int)child->Length;

        // String: Buffers[1] = int32 offsets, Buffers[2] = UTF-8 bytes. LargeString uses
        // int64 offsets. StringView: Buffers[1] = 16-byte views, Buffers[2..] = data.
        // Buffers[0] is the validity bitmap in all three, and may be null when nothing is.
        var result = new string[rowCount];
        var validity = (byte*)child->Buffers[0];

        if (info.DType is ColumnDType.StringView)
        {
            var views = (byte*)child->Buffers[1] + (child->Offset * ViewSize);
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = string.Empty;
                    continue;
                }

                // A view is { int32 length; then either the bytes inline, when they fit in
                // 12, or a 4-byte prefix, int32 buffer index, int32 offset }.
                var view = views + (i * ViewSize);
                var len = *(int*)view;
                byte* bytes = len <= ViewInlineSize
                    ? view + 4
                    : (byte*)child->Buffers[2 + *(int*)(view + 8)] + *(int*)(view + 12);
                result[i] = System.Text.Encoding.UTF8.GetString(bytes, len);
            }
        }
        else if (info.DType is ColumnDType.LargeString)
        {
            var offsets = (long*)child->Buffers[1] + child->Offset;
            var data = (byte*)child->Buffers[2];
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = string.Empty;
                    continue;
                }

                var start = offsets[i];
                var len = (int)(offsets[i + 1] - start);
                result[i] = System.Text.Encoding.UTF8.GetString(data + start, len);
            }
        }
        else
        {
            var offsets = (int*)child->Buffers[1] + child->Offset;
            var data = (byte*)child->Buffers[2];
            for (int i = 0; i < rowCount; i++)
            {
                if (IsNull(validity, child->Offset + i))
                {
                    result[i] = string.Empty;
                    continue;
                }

                var start = offsets[i];
                var len = offsets[i + 1] - start;
                result[i] = System.Text.Encoding.UTF8.GetString(data + start, len);
            }
        }

        return result;
    }

    // ── Disposal ──────────────────────────────────────────────────────────

    /// <summary>
    /// Releases the Arrow batch, calling the producer's release callback and freeing
    /// all Python-owned column buffers.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        using var gil = new GilScope();
        var ptr = BatchPtr();
        if (ptr->Release != null)
        {
            ptr->Release(ptr);
            // ptr->Release is set to null by the producer's release callback.
        }

        _arrayHandle.Free();
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private const int ViewSize = 16;
    private const int ViewInlineSize = 12;

    private static bool IsNull(byte* validity, long index)
        => validity != null && (validity[index >> 3] & (1 << (int)(index & 7))) == 0;

    private ArrowArray* BatchPtr()
        => (ArrowArray*)_arrayHandle.AddrOfPinnedObject();

    private int FindColumnIndex(string name)
    {
        for (int i = 0; i < _columns.Length; i++)
        {
            if (string.Equals(_columns[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new KeyNotFoundException($"Column '{name}' not found in the schema.");
    }
}
