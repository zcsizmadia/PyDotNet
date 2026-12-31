using System.Collections.Immutable;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PyDotNet.Generators;

/// <summary>
/// Projects classes marked <c>[PyExport]</c>, and those named by
/// <c>[assembly: PyExport(typeof(T))]</c>, to Python. Emits, per assembly, a module
/// initializer that registers each class with PyDotNet, the static methods Python calls
/// through, and the module's <c>.pyi</c> stub.
/// </summary>
/// <remarks>
/// Everything is decided at build time: which members exist, their Python names, their
/// signatures and their types. A member the projection cannot express is an error naming
/// it, never a silent omission.
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class PyExportGenerator : IIncrementalGenerator
{
    internal const string ExportAttribute = "PyDotNet.Exports.PyExportAttribute";
    internal const string IgnoreAttribute = "PyDotNet.Exports.PyIgnoreAttribute";

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var types = context.SyntaxProvider.ForAttributeWithMetadataName(
            ExportAttribute,
            static (node, _) => node is TypeDeclarationSyntax,
            static (attributed, _) => (INamedTypeSymbol)attributed.TargetSymbol);

        context.RegisterSourceOutput(
            context.CompilationProvider.Combine(types.Collect()),
            static (output, input) => Execute(output, input.Left, input.Right));
    }

    private static void Execute(
        SourceProductionContext output, Compilation compilation, ImmutableArray<INamedTypeSymbol> symbols)
    {
        // Read here rather than through ForAttributeWithMetadataName, whose support for
        // assembly-level attributes varies across the Roslyn versions this must load in.
        var assemblyExports = compilation.Assembly.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == ExportAttribute)
            .ToList();

        if (symbols.IsDefaultOrEmpty && assemblyExports.Count == 0)
        {
            return;
        }

        var diagnostics = new List<Diagnostic>();

        var module = Naming.ModuleName(compilation.Assembly);
        if (!Naming.IsValidIdentifier(module))
        {
            diagnostics.Add(Diagnostic.Create(Diagnostics.InvalidName, Location.None, module));
        }

        var mapping = new TypeMapping(module)
        {
            ArrowAvailable = compilation.GetTypeByMetadataName("PyDotNet.Arrow.PyArrowInterop") is not null,
        };
        var emitters = new List<TypeEmitter>();

        var owned = symbols.IsDefault ? [] : symbols
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .OrderBy(s => s.ToDisplayString(), StringComparer.Ordinal)
            .ToList();

        foreach (var symbol in owned)
        {
            CheckClassAttribute(symbol, diagnostics);
        }

        var foreign = ForeignExports(assemblyExports, module, diagnostics);
        foreach (var (type, export) in foreign)
        {
            mapping.ForeignExports[type] = export.Name ?? Naming.ForeignName(type);
        }

        var candidates = new List<(INamedTypeSymbol Type, ForeignExport? Export)>();
        foreach (var symbol in owned)
        {
            candidates.Add((symbol, null));
        }

        foreach (var (type, export) in foreign)
        {
            candidates.Add((type, export));
        }

        // Bases first, so each Python class is built after the class it derives from, and
        // the stub defines a base before using it. OrderBy is stable, so classes at the same
        // depth keep their order.
        candidates = candidates.OrderBy(c => Depth(c.Type)).ToList();
        var exportedTypes = new HashSet<INamedTypeSymbol>(candidates.Select(c => c.Type), SymbolEqualityComparer.Default);

        var classNames = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);

        foreach (var (symbol, export) in candidates)
        {
            var emitter = new TypeEmitter(
                symbol, emitters.Count, mapping, diagnostics, export, NearestExportedBase(symbol, exportedTypes));
            if (!emitter.Analyze())
            {
                continue;
            }

            if (classNames.TryGetValue(emitter.PythonName, out var existing))
            {
                diagnostics.Add(Diagnostic.Create(
                    Diagnostics.NameCollision,
                    export?.Location ?? symbol.Locations.FirstOrDefault(),
                    existing.ToDisplayString(),
                    symbol.ToDisplayString(),
                    emitter.PythonName));
                continue;
            }

            classNames.Add(emitter.PythonName, symbol);
            emitters.Add(emitter);
        }

        foreach (var diagnostic in diagnostics)
        {
            output.ReportDiagnostic(diagnostic);
        }

        if (diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) || emitters.Count == 0)
        {
            return;
        }

        var stub = BuildStub(compilation.AssemblyName ?? module, emitters, mapping);
        output.AddSource("PyDotNetExports.g.cs", BuildSource(compilation.AssemblyName ?? module, module, stub, emitters));

        // The conversions the exported signatures need under NativeAOT. ConversionGenerator
        // can't see them: generators don't see each other's output, and these signatures are
        // only spelled out in the delegates generated above.
        var conversions = ConversionGenerator.ForMembers(emitters.SelectMany(e => e.Exported), compilation);
        if (conversions.Count > 0 && ConversionGenerator.Available(compilation))
        {
            output.AddSource(
                "PyDotNetExports.Conversions.g.cs",
                ConversionGenerator.BuildSource("PyExportConversionRegistration", conversions));
        }
    }

    private static int Depth(INamedTypeSymbol type)
    {
        var depth = 0;
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>
    /// The nearest base class this module also exports, whose Python class the class's
    /// Python class derives from.
    /// </summary>
    private static INamedTypeSymbol? NearestExportedBase(INamedTypeSymbol type, HashSet<INamedTypeSymbol> exported)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (exported.Contains(current))
            {
                return current;
            }
        }

        return null;
    }

    /// <summary>
    /// On a class, the attribute takes no arguments: the class's own attributes name and
    /// exclude its members.
    /// </summary>
    private static void CheckClassAttribute(INamedTypeSymbol symbol, List<Diagnostic> diagnostics)
    {
        var withArguments = symbol.GetAttributes().Where(attribute =>
            attribute.AttributeClass?.ToDisplayString() == ExportAttribute &&
            (attribute.ConstructorArguments.Length > 0 || attribute.NamedArguments.Length > 0));

        foreach (var attribute in withArguments)
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.UnsupportedType,
                attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? symbol.Locations.FirstOrDefault(),
                symbol.ToDisplayString(),
                "on a class, [PyExport] takes no arguments; use [PyName] and [PyIgnore], and " +
                "[assembly: PyExport(typeof(T))] for a class this assembly does not declare"));
        }
    }

    /// <summary>
    /// The classes named by <c>[assembly: PyExport(typeof(T))]</c>, with what is wrong with
    /// any that cannot be exported reported at its attribute.
    /// </summary>
    private static List<(INamedTypeSymbol Type, ForeignExport Export)> ForeignExports(
        List<AttributeData> attributes, string module, List<Diagnostic> diagnostics)
    {
        var result = new List<(INamedTypeSymbol, ForeignExport)>();
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var attribute in attributes)
        {
            var location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? Location.None;

            void Reject(string name, string reason) =>
                diagnostics.Add(Diagnostic.Create(Diagnostics.UnsupportedType, location, name, reason));

            if (attribute.ConstructorArguments.Length != 1)
            {
                Reject("[assembly: PyExport]", "name the class to export, as in [assembly: PyExport(typeof(StringBuilder))]");
                continue;
            }

            // A missing or misspelled type is the compiler's error to report.
            if (attribute.ConstructorArguments[0].Value is not ITypeSymbol exported || exported.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (exported is not INamedTypeSymbol named)
            {
                Reject(exported.ToDisplayString(), "only classes can be exported");
                continue;
            }

            if (!seen.Add(named))
            {
                Reject(named.ToDisplayString(), "it is exported more than once");
                continue;
            }

            if (Naming.HasAttribute(named, ExportAttribute))
            {
                Reject(named.ToDisplayString(), "it is marked [PyExport] where it is declared");
                continue;
            }

            // Exporting a type PyDotNet already converts would replace its conversion
            // everywhere: every string, list or PyObject would become an instance.
            var probe = new TypeMapping(module);
            if (probe.Return(named) is not null || probe.Parameter(named) is not null)
            {
                Reject(named.ToDisplayString(), "PyDotNet already converts it to a Python value");
                continue;
            }

            string? name = null;
            var ignore = ImmutableArray<string>.Empty;
            foreach (var argument in attribute.NamedArguments)
            {
                switch (argument.Key)
                {
                    case "Name":
                        name = argument.Value.Value as string;
                        break;

                    case "Ignore" when !argument.Value.IsNull:
                        ignore = argument.Value.Values
                            .Select(v => v.Value as string)
                            .Where(v => v is not null)
                            .Select(v => v!)
                            .ToImmutableArray();
                        break;
                }
            }

            result.Add((named, new ForeignExport(location, name, ignore)));
        }

        return result;
    }

    private static string BuildStub(string assembly, List<TypeEmitter> emitters, TypeMapping mapping)
    {
        var stub = new StringBuilder();
        stub.Append("# Generated by PyDotNet from ").Append(assembly).Append(". Do not edit.\n");

        if (mapping.Imports.Count > 0)
        {
            stub.Append('\n');
            foreach (var line in mapping.Imports)
            {
                stub.Append(line).Append('\n');
            }
        }

        stub.Append("\n__all__ = [")
            .Append(string.Join(", ", emitters.Select(e => "'" + e.PythonName + "'").OrderBy(n => n, StringComparer.Ordinal)))
            .Append("]\n");

        foreach (var emitter in emitters)
        {
            stub.Append("\n\n").Append(emitter.Stub);
        }

        return stub.ToString();
    }

    private static string BuildSource(string assembly, string module, string stub, List<TypeEmitter> emitters)
    {
        var className = "PyDotNetExports_" + new string(assembly.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());

        var source = new StringBuilder();
        source.Append("""
            // <auto-generated/>
            // Generated by the PyDotNet source generator from the [PyExport] classes in this assembly.
            #nullable enable
            #pragma warning disable

            namespace PyDotNet.Generated
            {
                [global::System.CodeDom.Compiler.GeneratedCode("PyDotNet.Generators", "1.0")]
                [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]

            """);
        source.Append("    internal static class ").Append(className).Append('\n');
        source.Append("    {\n");
        source.Append("        [global::System.Runtime.CompilerServices.ModuleInitializer]\n");
        source.Append("        internal static void Register()\n");
        source.Append("        {\n");
        source.Append("            global::PyDotNet.Exports.PyExportRegistry.Register(\n");
        source.Append("                typeof(").Append(className).Append(").Assembly,\n");
        source.Append("                ").Append(Literal(module)).Append(",\n");
        source.Append("                Stub,\n");
        source.Append("                new global::PyDotNet.Exports.PyExportedType[]\n");
        source.Append("                {\n");
        foreach (var emitter in emitters)
        {
            source.Append(emitter.Registration);
        }

        source.Append("                });\n");
        source.Append("        }\n");

        foreach (var emitter in emitters)
        {
            source.Append(emitter.Wrappers);
        }

        source.Append("\n        internal const string Stub = ").Append(Literal(stub)).Append(";\n");
        source.Append("    }\n");
        source.Append("}\n");

        return source.ToString();
    }

    internal static string Literal(string? value) =>
        value is null ? "null" : SymbolDisplay.FormatLiteral(value, quote: true);
}
