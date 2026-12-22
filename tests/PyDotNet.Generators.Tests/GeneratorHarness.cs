using System.Collections.Immutable;
using System.Reflection;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using PyDotNet.Exports;

namespace PyDotNet.Generators.Tests;

/// <summary>Runs the generator over a source string, as the compiler would.</summary>
internal static class GeneratorHarness
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> _references = new(() =>
    {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Append(typeof(PyExportAttribute).Assembly.Location);

        return [.. paths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];
    });

    internal sealed class Result(
        ImmutableArray<Diagnostic> generatorDiagnostics,
        ImmutableArray<Diagnostic> compilationDiagnostics,
        string? source,
        Compilation compilation)
    {
        /// <summary>What the generator reported.</summary>
        internal ImmutableArray<Diagnostic> GeneratorDiagnostics { get; } = generatorDiagnostics;

        /// <summary>Errors in the compilation with the generated source added.</summary>
        internal ImmutableArray<Diagnostic> CompilationErrors { get; } = compilationDiagnostics;

        /// <summary>The generated C#, or null if nothing was generated.</summary>
        internal string? Source { get; } = source;

        internal Compilation Compilation { get; } = compilation;

        internal IEnumerable<string> Ids => GeneratorDiagnostics.Select(d => d.Id);

        /// <summary>The stub, read from the generated source's constant.</summary>
        internal string? Stub
        {
            get
            {
                if (Source is null)
                {
                    return null;
                }

                using var stream = new MemoryStream();
                var emit = Compilation.Emit(stream);
                if (!emit.Success)
                {
                    throw new InvalidOperationException(string.Join("\n", emit.Diagnostics));
                }

                var assembly = System.Reflection.Assembly.Load(stream.ToArray());
                var type = assembly.GetTypes().Single(t => t.Namespace == "PyDotNet.Generated");
                return (string?)type.GetField("Stub", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue();
            }
        }
    }

    internal static Result Run(string source, string assemblyName = "Sample.Library", DocumentationMode documentation = DocumentationMode.None)
    {
        var options = new CSharpParseOptions(LanguageVersion.Preview, documentation);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, options)],
            _references.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new PyExportGenerator().AsSourceGenerator()],
            parseOptions: options);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        var generated = driver.GetRunResult().GeneratedTrees.SingleOrDefault()?.ToString();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();

        return new Result(diagnostics, errors, generated, output);
    }
}
