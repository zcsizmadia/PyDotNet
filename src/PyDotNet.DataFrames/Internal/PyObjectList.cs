using PyDotNet.Types;

namespace PyDotNet.DataFrames.Internal;

/// <summary>
/// A list of owned Python objects that disposes them all, so a batch of intermediate
/// expressions can be released with a <c>using</c> declaration.
/// </summary>
internal sealed class PyObjectList : List<PyObject>, IDisposable
{
    public PyObjectList(int capacity)
        : base(capacity)
    {
    }

    public void Dispose()
    {
        foreach (var item in this)
        {
            item.Dispose();
        }

        Clear();
    }
}
