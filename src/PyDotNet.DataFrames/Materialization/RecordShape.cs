using System.ComponentModel;

namespace PyDotNet.DataFrames.Materialization;

/// <summary>
/// The public constructors and settable properties of a type that
/// <see cref="DataFrame.ToRecords{T}"/> can fill. Generated code describes its type with
/// one; there is no need to build one by hand.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RecordShape
{
    /// <summary>Describes <paramref name="type"/>.</summary>
    /// <param name="type">The record type.</param>
    /// <param name="constructorCount">How many public constructors it has.</param>
    /// <param name="members">
    /// Each constructor's parameters, in order and tagged with the constructor's index, then
    /// each settable property, tagged with -1. A member's position here is its index in
    /// <see cref="RecordBatchView"/>'s methods.
    /// </param>
    public RecordShape(Type type, int constructorCount, IReadOnlyList<RecordMember> members)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(members);
        ArgumentOutOfRangeException.ThrowIfNegative(constructorCount);

        Type = type;
        ConstructorCount = constructorCount;
        Members = members;
    }

    /// <summary>The record type.</summary>
    public Type Type { get; }

    /// <summary>How many public constructors the type has.</summary>
    public int ConstructorCount { get; }

    /// <summary>The constructor parameters, then the settable properties.</summary>
    public IReadOnlyList<RecordMember> Members { get; }
}

/// <summary>A constructor parameter or a settable property of a <see cref="RecordShape"/>.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class RecordMember
{
    /// <summary>Describes a constructor parameter, or with a <paramref name="constructor"/> of -1, a property.</summary>
    /// <param name="name">The parameter or property name, which columns are matched against.</param>
    /// <param name="type">Its declared type.</param>
    /// <param name="constructor">The index of the constructor it belongs to, or -1 for a property.</param>
    public RecordMember(string name, Type type, int constructor)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentOutOfRangeException.ThrowIfLessThan(constructor, -1);

        Name = name;
        Type = type;
        Constructor = constructor;
    }

    /// <summary>The parameter or property name.</summary>
    public string Name { get; }

    /// <summary>The declared type.</summary>
    public Type Type { get; }

    /// <summary>The constructor this parameter belongs to, or -1 for a property.</summary>
    public int Constructor { get; }

    /// <summary>Whether this is a property rather than a constructor parameter.</summary>
    public bool IsProperty => Constructor < 0;
}
