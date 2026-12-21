using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace PyDotNet.Spikes.ReverseHosting;

/// <summary>
/// Entry points the spike's Python script calls through
/// <c>load_assembly_and_get_function_pointer</c>.
/// </summary>
/// <remarks>
/// An exception escaping an <see cref="UnmanagedCallersOnlyAttribute"/> method terminates
/// the process, so each one reports failure through its return value instead.
/// </remarks>
public static unsafe class Exports
{
    /// <summary>The trivial call: proves a C# function runs and returns a value.</summary>
    [UnmanagedCallersOnly]
    public static int Add(int a, int b) => a + b;

    /// <summary>
    /// Writes a UTF-8 description of the runtime into <paramref name="buffer"/> and returns
    /// its length, or the negated length needed if <paramref name="capacity"/> is too small.
    /// </summary>
    [UnmanagedCallersOnly]
    public static int Describe(byte* buffer, int capacity)
    {
        try
        {
            var text = $"{RuntimeInformation.FrameworkDescription} " +
                $"({RuntimeInformation.RuntimeIdentifier}, " +
                $"{(RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "AOT")})";
            var bytes = Encoding.UTF8.GetBytes(text);

            if (bytes.Length > capacity)
            {
                return -bytes.Length;
            }

            bytes.CopyTo(new Span<byte>(buffer, capacity));
            return bytes.Length;
        }
        catch
        {
            return int.MinValue;
        }
    }

    /// <summary>
    /// Calls <c>Py_IsInitialized</c> in the interpreter that is hosting this process,
    /// resolved through the library handle the host passes in. Returns its result, or
    /// <c>-1</c> if the symbol cannot be found.
    /// </summary>
    /// <remarks>
    /// This is the question that matters for PyDotNet's half of reverse hosting. Embedded,
    /// PyDotNet loads libpython by path. Hosted, the interpreter is already in the process,
    /// and loading libpython again by path would be wrong: on Linux the <c>python</c>
    /// executable is often linked statically, so a path-loaded libpython would be a second,
    /// uninitialized copy. Resolving through the host's own handle — <c>dlopen(NULL)</c>
    /// or <c>sys.dllhandle</c>, which is what <c>ctypes.pythonapi</c> wraps — reaches the
    /// interpreter that is actually running.
    /// </remarks>
    [UnmanagedCallersOnly]
    public static int HostIsInitialized(IntPtr pythonHandle)
    {
        try
        {
            if (!NativeLibrary.TryGetExport(pythonHandle, "Py_IsInitialized", out var export))
            {
                return -1;
            }

            return ((delegate* unmanaged<int>)export)();
        }
        catch
        {
            return -2;
        }
    }
}
