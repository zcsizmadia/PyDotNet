using System.ComponentModel;

namespace PyDotNet.Exports;

/// <summary>
/// How an exported member appears on its Python class. Used by generated code.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public enum PyExportedMemberKind
{
    /// <summary>An instance method; the delegate takes the instance first.</summary>
    Method,

    /// <summary>A static method.</summary>
    StaticMethod,

    /// <summary>A property; a getter taking the instance, and optionally a setter.</summary>
    Property,

    /// <summary>A class attribute holding a constant value.</summary>
    Constant,

    /// <summary><c>__str__</c>, from a <see cref="object.ToString"/> override.</summary>
    Str,
}
