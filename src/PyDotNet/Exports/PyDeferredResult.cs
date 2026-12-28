using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// A result whose Python object is made when it is converted, with the GIL held: after an
/// exported method returns, or after its task completes. Used by generated code, through
/// packages such as PyDotNet.Arrow, for values core PyDotNet does not convert itself.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyDeferredResult
{
    private readonly Func<IntPtr> _create;
    private int _used;

    /// <param name="create">Makes the Python object, returning a new reference. Called with the GIL held, at most once.</param>
    internal PyDeferredResult(Func<IntPtr> create) => _create = create;

    /// <summary>Makes the Python object. Returns a new reference. The caller holds the GIL.</summary>
    internal IntPtr Create()
    {
        if (Interlocked.Exchange(ref _used, 1) != 0)
        {
            throw new InvalidOperationException("This result has already been converted to Python.");
        }

        return _create();
    }
}
