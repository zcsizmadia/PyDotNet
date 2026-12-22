namespace PyDotNet.Exports;

/// <summary>
/// Sets the Python name of an exported class or member, in place of the one derived from
/// its .NET name.
/// </summary>
/// <param name="name">The Python name. It must be a valid Python identifier.</param>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Field,
    Inherited = false)]
public sealed class PyNameAttribute(string name) : Attribute
{
    /// <summary>The Python name.</summary>
    public string Name { get; } = name;
}
