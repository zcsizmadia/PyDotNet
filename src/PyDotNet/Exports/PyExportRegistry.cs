using System.ComponentModel;
using System.Reflection;

namespace PyDotNet.Exports;

/// <summary>
/// Receives the classes an assembly exports. Called by the module initializer the source
/// generator emits; not for direct use.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PyExportRegistry
{
    /// <summary>
    /// Records the Python module <paramref name="assembly"/> exports. Nothing touches
    /// Python until the module is loaded.
    /// </summary>
    /// <param name="assembly">The exporting assembly.</param>
    /// <param name="module">The Python module name.</param>
    /// <param name="stub">The module's <c>.pyi</c> type stub.</param>
    /// <param name="types">The exported classes.</param>
    public static void Register(Assembly assembly, string module, string stub, IReadOnlyList<PyExportedType> types)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrEmpty(module);
        ArgumentNullException.ThrowIfNull(stub);
        ArgumentNullException.ThrowIfNull(types);

        PyExportRuntime.Register(assembly, module, stub, types);
    }
}
