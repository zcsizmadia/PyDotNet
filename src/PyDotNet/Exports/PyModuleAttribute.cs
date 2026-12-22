namespace PyDotNet.Exports;

/// <summary>
/// Names the Python module an assembly's exported classes are installed in. Without it,
/// the module is named after the assembly, lower-cased, with <c>.</c> and <c>-</c>
/// replaced by <c>_</c>.
/// </summary>
/// <param name="name">The module name. It must be a valid Python identifier.</param>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PyModuleAttribute(string name) : Attribute
{
    /// <summary>The module name.</summary>
    public string Name { get; } = name;
}
