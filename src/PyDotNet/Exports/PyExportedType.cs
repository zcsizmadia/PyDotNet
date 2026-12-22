using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// An exported class, as the source generator describes it. Used by generated code.
/// </summary>
/// <param name="type">The .NET type.</param>
/// <param name="name">The Python class name.</param>
/// <param name="doc">The docstring.</param>
/// <param name="constructor">
/// Creates an instance from the constructor's arguments, or <see langword="null"/> when
/// Python cannot construct one.
/// </param>
/// <param name="members">The projected members.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyExportedType(
    Type type,
    string name,
    string? doc,
    Delegate? constructor,
    IReadOnlyList<PyExportedMember> members)
{
    /// <summary>The .NET type.</summary>
    public Type Type { get; } = type ?? throw new ArgumentNullException(nameof(type));

    /// <summary>The Python class name.</summary>
    public string Name { get; } = string.IsNullOrEmpty(name) ? throw new ArgumentException("A name is required.", nameof(name)) : name;

    /// <summary>The docstring.</summary>
    public string? Doc { get; } = doc;

    /// <summary>Creates an instance, or <see langword="null"/> when Python cannot.</summary>
    public Delegate? Constructor { get; } = constructor;

    /// <summary>The projected members.</summary>
    public IReadOnlyList<PyExportedMember> Members { get; } = members ?? throw new ArgumentNullException(nameof(members));
}
