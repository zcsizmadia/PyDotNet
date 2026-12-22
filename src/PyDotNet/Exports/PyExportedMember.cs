using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// One member of an exported class, as the source generator describes it. Used by
/// generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class PyExportedMember
{
    private PyExportedMember(
        PyExportedMemberKind kind, string name, Delegate? invoke, Delegate? setter, object? value, string? doc)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        Kind = kind;
        Name = name;
        Invoke = invoke;
        Setter = setter;
        Value = value;
        Doc = doc;
    }

    /// <summary>How the member appears on the Python class.</summary>
    public PyExportedMemberKind Kind { get; }

    /// <summary>The Python name.</summary>
    public string Name { get; }

    /// <summary>The method, or the property getter.</summary>
    public Delegate? Invoke { get; }

    /// <summary>The property setter, if the property is writable.</summary>
    public Delegate? Setter { get; }

    /// <summary>The value of a constant.</summary>
    public object? Value { get; }

    /// <summary>The docstring.</summary>
    public string? Doc { get; }

    /// <summary>An instance method. <paramref name="invoke"/> takes the instance first.</summary>
    public static PyExportedMember Method(string name, Delegate invoke, string? doc = null)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        return new(PyExportedMemberKind.Method, name, invoke, null, null, doc);
    }

    /// <summary>A static method.</summary>
    public static PyExportedMember StaticMethod(string name, Delegate invoke, string? doc = null)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        return new(PyExportedMemberKind.StaticMethod, name, invoke, null, null, doc);
    }

    /// <summary>
    /// A property. <paramref name="getter"/> takes the instance; <paramref name="setter"/>
    /// takes the instance and the value, and is <see langword="null"/> for a read-only one.
    /// </summary>
    public static PyExportedMember Property(string name, Delegate getter, Delegate? setter, string? doc = null)
    {
        ArgumentNullException.ThrowIfNull(getter);
        return new(PyExportedMemberKind.Property, name, getter, setter, null, doc);
    }

    /// <summary>A class attribute holding <paramref name="value"/>.</summary>
    public static PyExportedMember Constant(string name, object? value, string? doc = null) =>
        new(PyExportedMemberKind.Constant, name, null, null, value, doc);

    /// <summary><c>__str__</c>. <paramref name="invoke"/> takes the instance.</summary>
    public static PyExportedMember Str(Delegate invoke)
    {
        ArgumentNullException.ThrowIfNull(invoke);
        return new(PyExportedMemberKind.Str, "__str__", invoke, null, null, null);
    }
}
