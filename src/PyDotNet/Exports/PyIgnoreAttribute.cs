namespace PyDotNet.Exports;

/// <summary>
/// Leaves a public member of an exported class out of its Python projection.
/// </summary>
[AttributeUsage(
    AttributeTargets.Constructor | AttributeTargets.Method | AttributeTargets.Property |
    AttributeTargets.Field | AttributeTargets.Event,
    Inherited = false)]
public sealed class PyIgnoreAttribute : Attribute
{
}
