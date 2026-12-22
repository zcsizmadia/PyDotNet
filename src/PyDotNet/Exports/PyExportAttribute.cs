namespace PyDotNet.Exports;

/// <summary>
/// Exports a class to Python. The PyDotNet source generator projects it, at build time,
/// as a Python class in the assembly's Python module.
/// </summary>
/// <remarks>
/// <para>
/// The class's public constructor, instance and static methods, instance properties and
/// fields, and constants are projected, with names converted to <c>snake_case</c>. A
/// <see cref="object.ToString"/> override becomes <c>__str__</c>, and equality follows
/// <see cref="object.Equals(object)"/> and <see cref="object.GetHashCode"/>.
/// </para>
/// <para>
/// A public member the projection cannot express is a build error rather than being left
/// out silently. Exclude it with <see cref="PyIgnoreAttribute"/>, or rename it with
/// <see cref="PyNameAttribute"/> when the problem is a name.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class PyExportAttribute : Attribute
{
}
