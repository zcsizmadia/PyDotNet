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

        var patterns = new List<Pattern>();
        foreach (var symbol in owned)
        {
            var includeDerived = symbol.GetAttributes().Any(a =>
                a.AttributeClass?.ToDisplayString() == ExportAttribute &&
                a.NamedArguments.Any(n => n.Key == "IncludeDerived" && n.Value.Value is true));
            if (includeDerived)
            {
                patterns.Add(new Pattern(
                    symbol.Locations.FirstOrDefault() ?? Location.None, $"IncludeDerived on {symbol.Name}", symbol, null));
            }
        }

        var generics = new List<(INamedTypeSymbol Definition, ForeignExport? Export, Location Location, string Description)>();
        var foreign = ForeignExports(assemblyExports, module, diagnostics, patterns, generics);
        foreach (var (type, export) in foreign)
        {
            mapping.ForeignExports[type] = export.Name ?? Naming.ForeignName(type);
        }

        var candidates = new List<(INamedTypeSymbol Type, ForeignExport? Export)>();
        foreach (var symbol in owned)
        {
            if (symbol.IsGenericType && symbol.ContainingType is null)
            {
                generics.Add((symbol, null, symbol.Locations.FirstOrDefault() ?? Location.None, $"[PyExport] on {symbol.ToDisplayString()}"));
            }
            else
            {
                candidates.Add((symbol, null));
            }
        }

        foreach (var (type, export) in foreign)
        {
            candidates.Add((type, export));
        }

        // The classes IncludeDerived and namespace patterns name. One declared here is the
        // author's, so it follows the rules for [PyExport] classes; one from another assembly
        // follows those for a class exported with typeof.
        var named = new HashSet<INamedTypeSymbol>(candidates.Select(c => c.Type), SymbolEqualityComparer.Default);
        foreach (var pattern in patterns)
        {
            var included = new List<string>();
            foreach (var type in Expand(compilation, pattern))
            {
                if (named.Contains(type) || Naming.HasAttribute(type, ExportAttribute))
                {
                    continue;
                }

                var reason = Excluded(compilation, type, module);
                if (reason is not null)
                {
                    diagnostics.Add(Diagnostic.Create(
                        Diagnostics.ClassSkipped, pattern.Location, type.ToDisplayString(), pattern.Description, reason));
                    continue;
                }

                named.Add(type);
                included.Add(type.ToDisplayString());
                var isOwned = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
                mapping.ForeignExports[type] = isOwned ? Naming.ExplicitName(type) ?? type.Name : Naming.ForeignName(type);
                candidates.Add((type, isOwned ? null : new ForeignExport(pattern.Location, null, ImmutableArray<string>.Empty)));
            }

            diagnostics.Add(Diagnostic.Create(
                Diagnostics.ClassesIncluded,
                pattern.Location,
                pattern.Description,
                included.Count,
                included.Count == 0 ? "none" : string.Join(", ", included.Take(20)) + (included.Count > 20 ? ", ..." : "")));
        }

        // Open generics, closed over the exported types their constraints admit. Only the
        // types exported so far are type arguments, never other constructions, so nesting
        // such as CustomList<CustomList<X>> can't multiply out.
        var arguments = named
            .Where(t => !t.IsGenericType)
            .OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal)
            .ToList();
        foreach (var (definition, export, location, description) in generics)
        {
            var constructions = Close(definition, arguments, location, description, diagnostics);
            var included = new List<string>();
            foreach (var construction in constructions)
            {
                if (!named.Add(construction))
                {
                    continue;
                }

                included.Add(construction.ToDisplayString());
                mapping.ForeignExports[construction] = Naming.ForeignName(construction);
                candidates.Add((construction, export is null ? null : new ForeignExport(export.Location, null, ImmutableArray<string>.Empty)));
            }

            if (constructions.Count > 0)
            {
                diagnostics.Add(Diagnostic.Create(
                    Diagnostics.ClassesIncluded, location, description, included.Count, string.Join(", ", included.Take(20)) + (included.Count > 20 ? ", ..." : "")));
            }
        }

        // Bases first, so each Python class is built after the class it derives from, and
        // the stub defines a base before using it. OrderBy is stable, so classes at the same
        // depth keep their order.
        var depths = new Dictionary<INamedTypeSymbol, int>(SymbolEqualityComparer.Default);
        candidates = candidates.OrderBy(c => Depth(c.Type, depths)).ToList();
        var exportedTypes = new HashSet<INamedTypeSymbol>(candidates.Select(c => c.Type), SymbolEqualityComparer.Default);

        var classNames = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);

        foreach (var (symbol, export) in candidates)
        {
            var exportedBase = symbol.TypeKind == TypeKind.Class ? NearestExportedBase(symbol, exportedTypes) : null;
            var emitter = new TypeEmitter(
                symbol, emitters.Count, mapping, diagnostics, export, exportedBase,
                ExportedInterfaces(symbol, exportedBase, exportedTypes));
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

        // Each construction of a generic reports the same problem with a member once more.
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var diagnostic in diagnostics)
        {
            if (reported.Add(diagnostic.Id + "|" + diagnostic.Location + "|" + diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            {
                output.ReportDiagnostic(diagnostic);
            }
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

    /// <summary>A class hierarchy (<see cref="Root"/>) or namespace exported as a whole.</summary>
    private sealed class Pattern(Location location, string description, INamedTypeSymbol? root, string? @namespace)
    {
        internal Location Location { get; } = location;

        internal string Description { get; } = description;

        internal INamedTypeSymbol? Root { get; } = root;

        internal string? Namespace { get; } = @namespace;
    }

    /// <summary>
    /// The classes a pattern names, in a stable order. For a hierarchy, only this assembly
    /// and the assemblies that reference the root's can derive from it, so the rest, such
    /// as the framework, are not searched.
    /// </summary>
    private static IEnumerable<INamedTypeSymbol> Expand(Compilation compilation, Pattern pattern)
    {
        IEnumerable<INamedTypeSymbol> types;
        if (pattern.Root is { } root)
        {
            var rootAssembly = root.ContainingAssembly;
            var assemblies = compilation.SourceModule.ReferencedAssemblySymbols
                .Where(a => SymbolEqualityComparer.Default.Equals(a, rootAssembly) ||
                            a.Modules.Any(m => m.ReferencedAssemblySymbols.Contains(rootAssembly, SymbolEqualityComparer.Default)))
                .Prepend(compilation.Assembly);
            types = assemblies
                .SelectMany(a => AllTypes(a.GlobalNamespace))
                .Where(t => t.TypeKind is TypeKind.Class or TypeKind.Interface && DerivesFrom(t, root));
        }
        else
        {
            var ns = compilation.GlobalNamespace;
            foreach (var part in pattern.Namespace!.Split('.'))
            {
                ns = ns?.GetNamespaceMembers().FirstOrDefault(n => n.Name == part);
            }

            types = ns is null ? [] : ns.GetTypeMembers().Where(t => t.TypeKind is TypeKind.Class or TypeKind.Interface or TypeKind.Struct);
        }

        return types
            .Where(t => t.CanBeReferencedByName)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal);
    }

    private static IEnumerable<INamedTypeSymbol> AllTypes(INamespaceSymbol ns)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            yield return type;
            foreach (var nested in Nested(type))
            {
                yield return nested;
            }
        }

        foreach (var child in ns.GetNamespaceMembers())
        {
            foreach (var type in AllTypes(child))
            {
                yield return type;
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> Nested(INamedTypeSymbol type)
    {
        foreach (var nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (var deeper in Nested(nested))
            {
                yield return deeper;
            }
        }
    }

    private static bool DerivesFrom(INamedTypeSymbol type, INamedTypeSymbol root)
    {
        if (root.TypeKind == TypeKind.Interface)
        {
            return type.AllInterfaces.Contains(root, SymbolEqualityComparer.Default);
        }

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, root))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Why a class a pattern names cannot be exported, or <see langword="null"/>.</summary>
    private static string? Excluded(Compilation compilation, INamedTypeSymbol type, string module)
    {
        if (!compilation.IsSymbolAccessibleWithin(type, compilation.Assembly))
        {
            return "it is not accessible from this assembly; instances arrive as its nearest exported base";
        }

        if (type.IsGenericType)
        {
            return "it is generic; export a construction with typeof";
        }

        if (type.IsRefLikeType)
        {
            return "it is a ref struct";
        }

        var isOwned = SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
        if (isOwned && type.ContainingType is not null)
        {
            return "it is nested";
        }

        if (!isOwned)
        {
            for (var current = type; current is not null; current = current.ContainingType)
            {
                if (current.DeclaredAccessibility != Accessibility.Public)
                {
                    return "it is not public";
                }
            }
        }

        var probe = new TypeMapping(module);
        if (probe.Return(type) is not null || probe.Parameter(type) is not null)
        {
            return "PyDotNet already converts it to a Python value";
        }

        return null;
    }

    /// <summary>
    /// How far a type is from having no base class or interface, so that ordering by it
    /// puts every base class and interface before the types deriving from it.
    /// </summary>
    private const int MaxConstructions = 64;

    /// <summary>
    /// The constructions of an open generic that its constraints admit, each type argument
    /// one of the exported, non-generic types. Reports, and returns none, when a type
    /// parameter is unconstrained, so that any type would do, or when there are too many.
    /// </summary>
    private static List<INamedTypeSymbol> Close(
        INamedTypeSymbol definition,
        List<INamedTypeSymbol> arguments,
        Location location,
        string description,
        List<Diagnostic> diagnostics)
    {
        var choices = new List<List<INamedTypeSymbol>>();
        foreach (var parameter in definition.TypeParameters)
        {
            string? reason = null;
            if (parameter.ConstraintTypes.IsEmpty)
            {
                reason = $"type parameter '{parameter.Name}' has no base class or interface constraint, so any type would do; " +
                    "constrain it to an exported type, or export a construction such as typeof(" + definition.Name + "<string>)";
            }
            else if (parameter.ConstraintTypes.Any(ContainsTypeParameter) || parameter.HasUnmanagedTypeConstraint)
            {
                reason = $"the constraints on '{parameter.Name}' can't be satisfied from the exported types alone; export a construction with typeof";
            }

            if (reason is not null)
            {
                diagnostics.Add(Diagnostic.Create(Diagnostics.UnsupportedType, location, definition.ToDisplayString(), reason));
                return [];
            }

            choices.Add(arguments.Where(a => Satisfies(parameter, a)).ToList());
        }

        var count = choices.Aggregate(1L, (product, choice) => product * choice.Count);
        if (count > MaxConstructions)
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.UnsupportedType, location, definition.ToDisplayString(),
                $"its constraints admit {count} constructions, more than {MaxConstructions}; narrow them, or export the ones Python needs with typeof"));
            return [];
        }

        if (count == 0)
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.ClassSkipped, location, definition.ToDisplayString(), description, "no exported type satisfies its constraints"));
            return [];
        }

        IEnumerable<ImmutableArray<ITypeSymbol>> combinations = [ImmutableArray<ITypeSymbol>.Empty];
        foreach (var choice in choices)
        {
            combinations = combinations.SelectMany(prefix => choice.Select(a => prefix.Add(a))).ToList();
        }

        return combinations.Select(args => definition.Construct([.. args])).ToList();
    }

    private static bool ContainsTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        INamedTypeSymbol named => named.TypeArguments.Any(ContainsTypeParameter),
        IArrayTypeSymbol array => ContainsTypeParameter(array.ElementType),
        _ => false,
    };

    private static bool Satisfies(ITypeParameterSymbol parameter, INamedTypeSymbol argument)
    {
        if ((parameter.HasReferenceTypeConstraint && argument.IsValueType) ||
            (parameter.HasValueTypeConstraint && !argument.IsValueType))
        {
            return false;
        }

        if (parameter.HasConstructorConstraint &&
            !argument.IsValueType &&
            (argument.IsAbstract || !argument.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.IsEmpty)))
        {
            return false;
        }

        return parameter.ConstraintTypes.All(constraint =>
            constraint is INamedTypeSymbol named &&
            (SymbolEqualityComparer.Default.Equals(argument, named) ||
             DerivesFrom(argument, named) ||
             argument.AllInterfaces.Contains(named, SymbolEqualityComparer.Default)));
    }

    private static int Depth(INamedTypeSymbol type, Dictionary<INamedTypeSymbol, int> depths)
    {
        if (depths.TryGetValue(type, out var known))
        {
            return known;
        }

        var depth = 0;
        if (type.BaseType is { } baseType)
        {
            depth = Depth(baseType, depths) + 1;
        }

        foreach (var implemented in type.Interfaces)
        {
            depth = Math.Max(depth, Depth(implemented, depths) + 1);
        }

        depths[type] = depth;
        return depth;
    }

    /// <summary>
    /// The exported interfaces a type's Python class derives from, besides its base class:
    /// those it implements that its exported base does not already, leaving out any that
    /// another in the list derives from, so the Python bases are the fewest that give
    /// <c>isinstance</c> its .NET answer.
    /// </summary>
    private static List<INamedTypeSymbol> ExportedInterfaces(
        INamedTypeSymbol type, INamedTypeSymbol? exportedBase, HashSet<INamedTypeSymbol> exported)
    {
        var inherited = exportedBase is null
            ? new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            : new HashSet<INamedTypeSymbol>(exportedBase.AllInterfaces, SymbolEqualityComparer.Default);

        var candidates = type.AllInterfaces
            .Where(i => exported.Contains(i) && !inherited.Contains(i))
            .ToList();

        return candidates
            .Where(i => !candidates.Any(other =>
                !SymbolEqualityComparer.Default.Equals(other, i) &&
                other.AllInterfaces.Contains(i, SymbolEqualityComparer.Default)))
            .ToList();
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
    /// On a class, the attribute takes only IncludeDerived: the class's own attributes name and
    /// exclude its members.
    /// </summary>
    private static void CheckClassAttribute(INamedTypeSymbol symbol, List<Diagnostic> diagnostics)
    {
        var withArguments = symbol.GetAttributes().Where(attribute =>
            attribute.AttributeClass?.ToDisplayString() == ExportAttribute &&
            (attribute.ConstructorArguments.Length > 0 ||
             attribute.NamedArguments.Any(a => a.Key != "IncludeDerived")));

        foreach (var attribute in withArguments)
        {
            diagnostics.Add(Diagnostic.Create(
                Diagnostics.UnsupportedType,
                attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? symbol.Locations.FirstOrDefault(),
                symbol.ToDisplayString(),
                "on a class, [PyExport] takes only IncludeDerived; use [PyName] and [PyIgnore], and " +
                "[assembly: PyExport(typeof(T))] for a class this assembly does not declare"));
        }
    }

    /// <summary>
    /// The classes named by <c>[assembly: PyExport(typeof(T))]</c>, with what is wrong with
    /// any that cannot be exported reported at its attribute.
    /// </summary>
    private static List<(INamedTypeSymbol Type, ForeignExport Export)> ForeignExports(
        List<AttributeData> attributes,
        string module,
        List<Diagnostic> diagnostics,
        List<Pattern> patterns,
        List<(INamedTypeSymbol Definition, ForeignExport? Export, Location Location, string Description)> generics)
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

            if (attribute.ConstructorArguments[0].Value is string namespacePattern)
            {
                if (!namespacePattern.EndsWith(".*", StringComparison.Ordinal) ||
                    namespacePattern.Length < 3 ||
                    namespacePattern.Substring(0, namespacePattern.Length - 2).Split('.').Any(part => !SyntaxFacts.IsValidIdentifier(part)))
                {
                    Reject($"\"{namespacePattern}\"", "name a namespace followed by .*, as in [assembly: PyExport(\"Contoso.Geometry.*\")]");
                }
                else
                {
                    patterns.Add(new Pattern(location, $"[assembly: PyExport(\"{namespacePattern}\")]", null,
                        namespacePattern.Substring(0, namespacePattern.Length - 2)));
                }

                continue;
            }

            // A missing or misspelled type is the compiler's error to report.
            if (attribute.ConstructorArguments[0].Value is not ITypeSymbol exported || exported.TypeKind == TypeKind.Error)
            {
                continue;
            }

            if (exported is not INamedTypeSymbol named)
            {
                Reject(exported.ToDisplayString(), "only classes, interfaces and structs can be exported");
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

                    case "IncludeDerived" when argument.Value.Value is true:
                        patterns.Add(new Pattern(location, $"IncludeDerived on {named.Name}", named, null));
                        break;
                }
            }

            if (named.IsUnboundGenericType)
            {
                generics.Add((named.OriginalDefinition, new ForeignExport(location, null, ignore), location,
                    $"[assembly: PyExport(typeof({named.ToDisplayString()}))]"));
                continue;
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
