using Microsoft.CodeAnalysis;

namespace PyDotNet.Generators;

/// <summary>
/// The errors the generator reports. Each names the member and says how to resolve it:
/// a construct the projection cannot express is never skipped silently.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "PyDotNet.Exports";

    internal const string Resolve = " Exclude it with [PyIgnore], or change it.";

    internal static readonly DiagnosticDescriptor UnsupportedType = new(
        "PYX001",
        "Type cannot be exported",
        "'{0}' cannot be exported to Python: {1}",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MultipleConstructors = new(
        "PYX002",
        "More than one public constructor",
        "'{0}' has more than one public constructor, and Python has no overloading. Mark all but one with [PyIgnore].",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor UnsupportedMember = new(
        "PYX003",
        "Member cannot be projected",
        "'{0}' cannot be projected to Python: {1}." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor UnsupportedParameterType = new(
        "PYX004",
        "Parameter type cannot cross to .NET",
        "Parameter '{1}' of '{0}' has type '{2}', which PyDotNet cannot convert from Python." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor UnsupportedReturnType = new(
        "PYX005",
        "Type cannot cross to Python",
        "'{0}' has type '{1}', which PyDotNet cannot convert to Python." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ByRefParameter = new(
        "PYX006",
        "By-reference parameter",
        "Parameter '{1}' of '{0}' is passed by reference, which has no Python equivalent." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor GenericMethod = new(
        "PYX007",
        "Generic method",
        "'{0}' is generic, and Python cannot name a type argument." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor NameCollision = new(
        "PYX008",
        "Python name collision",
        "'{0}' and '{1}' both project to the Python name '{2}'. Rename one with [PyName], or exclude it with [PyIgnore].",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidName = new(
        "PYX009",
        "Invalid Python name",
        "'{0}' is not a valid Python identifier",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor TooManyParameters = new(
        "PYX010",
        "Too many parameters",
        "'{0}' has more parameters than a delegate can carry (16, counting the instance)." + Resolve,
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    // A class exported with [assembly: PyExport(typeof(T))] is not the author's to change,
    // so what the projection cannot express is left out and reported as information. As a
    // warning it would fail every build that treats warnings as errors, over members the
    // author cannot fix; the stub records exactly what was exported.

    internal static readonly DiagnosticDescriptor MemberSkipped = new(
        "PYX011",
        "Member of an exported type left out",
        "'{0}' is not exported to Python: {1}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor OverloadChosen = new(
        "PYX012",
        "Overload chosen",
        "{0} is exported as '{1}', and its {2} other overload(s) are not, since Python has no overloading. Choose another with Ignore.",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ArrowWithoutPackage = new(
        "PYX013",
        "Arrow data without PyDotNet.Arrow",
        "{0} uses Apache.Arrow's {1}, which crosses to Python as an opaque handle. Reference the PyDotNet.Arrow package to exchange it as Arrow data, without copying.",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    // IncludeDerived and namespace patterns export classes the author did not name one by
    // one, so how many, and which were passed over, is information.

    internal static readonly DiagnosticDescriptor ClassesIncluded = new(
        "PYX014",
        "Classes exported by a pattern",
        "{0} exports {1} class(es): {2}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ClassSkipped = new(
        "PYX015",
        "Class left out of a pattern",
        "'{0}' is not exported by {1}: {2}",
        Category,
        DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor UnsupportedRecord = new(
        "PYR001",
        "Type cannot have a generated DataFrame materializer",
        "'{0}' cannot be marked [DataFrameRecord]: {1}. Remove the attribute to read it through reflection, or change it.",
        "PyDotNet.DataFrames",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
