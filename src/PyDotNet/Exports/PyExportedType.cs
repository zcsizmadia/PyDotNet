using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// An exported class, as the source generator describes it. Used by generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyExportedType
{
    /// <summary>Describes an exported class that derives from no other exported class.</summary>
    /// <param name="type">The .NET type.</param>
    /// <param name="name">The Python class name.</param>
    /// <param name="doc">The docstring.</param>
    /// <param name="constructor">
    /// Creates an instance from the constructor's arguments, or <see langword="null"/> when
    /// Python cannot construct one.
    /// </param>
    /// <param name="members">The projected members.</param>
    public PyExportedType(
        Type type,
        string name,
        string? doc,
        Delegate? constructor,
        IReadOnlyList<PyExportedMember> members)
        : this(type, null, null, name, doc, constructor, members)
    {
    }

    /// <summary>Describes an exported class.</summary>
    /// <param name="type">The .NET type.</param>
    /// <param name="baseType">
    /// The nearest base class the same module exports, whose Python class this one derives
    /// from, or <see langword="null"/>.
    /// </param>
    /// <param name="interfaces">
    /// The exported interfaces the Python class also derives from, or <see langword="null"/>.
    /// </param>
    /// <param name="name">The Python class name.</param>
    /// <param name="doc">The docstring.</param>
    /// <param name="constructor">
    /// Creates an instance from the constructor's arguments, or <see langword="null"/> when
    /// Python cannot construct one.
    /// </param>
    /// <param name="members">The projected members.</param>
    public PyExportedType(
        Type type,
        Type? baseType,
        IReadOnlyList<Type>? interfaces,
        string name,
        string? doc,
        Delegate? constructor,
        IReadOnlyList<PyExportedMember> members)
    {
        Type = type ?? throw new ArgumentNullException(nameof(type));
        BaseType = baseType;
        Interfaces = interfaces ?? [];
        Name = string.IsNullOrEmpty(name) ? throw new ArgumentException("A name is required.", nameof(name)) : name;
        Doc = doc;
        Constructor = constructor;
        Members = members ?? throw new ArgumentNullException(nameof(members));
    }

    /// <summary>The .NET type.</summary>
    public Type Type { get; }

    /// <summary>The nearest exported base class, or <see langword="null"/>.</summary>
    public Type? BaseType { get; }

    /// <summary>The exported interfaces the Python class also derives from.</summary>
    public IReadOnlyList<Type> Interfaces { get; }

    /// <summary>The Python class name.</summary>
    public string Name { get; }

    /// <summary>The docstring.</summary>
    public string? Doc { get; }

    /// <summary>Creates an instance, or <see langword="null"/> when Python cannot.</summary>
    public Delegate? Constructor { get; }

    /// <summary>The projected members.</summary>
    public IReadOnlyList<PyExportedMember> Members { get; }
}
