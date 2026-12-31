namespace PyDotNet.Exports;

/// <summary>
/// Exports a class, struct or interface to Python. The PyDotNet source generator projects it, at
/// build time, as a Python class in the assembly's Python module. An interface's methods
/// are called through the interface, so explicit implementations work. A struct crosses as
/// a copy, so it is read-only in Python.
/// </summary>
/// <remarks>
/// <para>
/// The class's public constructor, instance and static methods, instance properties and
/// fields, and constants are projected, with names converted to <c>snake_case</c>. A
/// <see cref="object.ToString"/> override becomes <c>__str__</c>, and equality follows
/// <see cref="object.Equals(object)"/> and <see cref="object.GetHashCode"/>.
/// </para>
/// <para>
/// The Python class derives from the nearest base class the same assembly exports, and
/// also gets the members of any bases in between that are not exported, when they are
/// declared in this assembly. An abstract class is exported without a constructor.
/// </para>
/// <para>
/// On a class you own, a public member the projection cannot express is a build error
/// rather than being left out silently. Exclude it with <see cref="PyIgnoreAttribute"/>,
/// or rename it with <see cref="PyNameAttribute"/> when the problem is a name.
/// </para>
/// <para>
/// A class you do not own, such as a BCL or third-party class, is exported from the
/// assembly instead: <c>[assembly: PyExport(typeof(StringBuilder))]</c>. Its members cannot
/// be changed or marked, so one the projection cannot express is left out and reported as
/// information, and of overloads sharing a name one is chosen. <see cref="Name"/> and
/// <see cref="Ignore"/> apply only to this form.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class PyExportAttribute : Attribute
{
    /// <summary>Exports the class the attribute is on.</summary>
    public PyExportAttribute()
    {
    }

    /// <summary>
    /// Exports <paramref name="type"/>, a class this assembly does not declare. Used on the
    /// assembly: <c>[assembly: PyExport(typeof(StringBuilder))]</c>. A generic class must be
    /// closed, such as <c>typeof(Queue&lt;string&gt;)</c>.
    /// </summary>
    /// <param name="type">The class to export.</param>
    public PyExportAttribute(Type type) => Type = type;

    /// <summary>
    /// Exports every public class and interface in a namespace, of this assembly and of
    /// referenced ones.
    /// Used on the assembly: <c>[assembly: PyExport("Contoso.Geometry.*")]</c>. Classes in
    /// nested namespaces are not included; name each namespace.
    /// </summary>
    /// <param name="namespacePattern">The namespace, followed by <c>.*</c>.</param>
    public PyExportAttribute(string namespacePattern) => Namespace = namespacePattern;

    /// <summary>The class exported from the assembly, or <see langword="null"/> on a class.</summary>
    public Type? Type { get; }

    /// <summary>
    /// The namespace pattern exported from the assembly, such as <c>Contoso.Geometry.*</c>,
    /// or <see langword="null"/>.
    /// </summary>
    public string? Namespace { get; }

    /// <summary>
    /// Also exports every class derived from this one, or, on an interface, every class and
    /// interface implementing it, in this assembly and in referenced assemblies, so a whole
    /// hierarchy is named by its root. Classes Python cannot reach,
    /// such as another assembly's internal classes, are left out and arrive as their
    /// nearest exported base.
    /// </summary>
    public bool IncludeDerived { get; set; }

    /// <summary>
    /// The Python class name. Defaults to the class's name, and for a closed generic to one
    /// built from its type arguments, such as <c>QueueOfString</c>.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Members to leave out, each a C# member name (<c>"Append"</c>, every overload) or a
    /// signature (<c>"Append(char)"</c>, one overload; <c>".ctor(int)"</c>, a constructor).
    /// </summary>
#pragma warning disable CA1819 // An attribute argument can only be an array.
    public string[]? Ignore { get; set; }
#pragma warning restore CA1819
}
