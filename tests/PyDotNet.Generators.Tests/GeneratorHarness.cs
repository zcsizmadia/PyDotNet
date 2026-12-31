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

            // The test process loads PyDotNet.Arrow; a compilation has it only when asked.
            .Where(path => !string.Equals(Path.GetFileName(path), "PyDotNet.Arrow.dll", StringComparison.OrdinalIgnoreCase))
            .Append(typeof(PyExportAttribute).Assembly.Location)

            // Apache.Arrow always, so a test can use its types without PyDotNet.Arrow.
            .Append(typeof(Apache.Arrow.RecordBatch).Assembly.Location);

        return [.. paths.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))];
    });

    private static readonly Lazy<MetadataReference> _arrowPackage = new(() =>
        MetadataReference.CreateFromFile(typeof(PyDotNet.Arrow.PyArrowInterop).Assembly.Location));

    internal sealed class Result(
        ImmutableArray<Diagnostic> generatorDiagnostics,
        ImmutableArray<Diagnostic> compilationDiagnostics,
        string? source,
        string? conversions,
        Compilation compilation)
    {
        /// <summary>What the generator reported.</summary>
        internal ImmutableArray<Diagnostic> GeneratorDiagnostics { get; } = generatorDiagnostics;

        /// <summary>Errors in the compilation with the generated source added.</summary>
        internal ImmutableArray<Diagnostic> CompilationErrors { get; } = compilationDiagnostics;

        /// <summary>The generated C#, or null if nothing was generated.</summary>
        internal string? Source { get; } = source;

        /// <summary>
        /// The NativeAOT conversion registrations <see cref="PyExportGenerator"/> emits beside
        /// the exports, or null if their signatures need none.
        /// </summary>
        internal string? Conversions { get; } = conversions;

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

    /// <param name="arrow">Whether the compilation references PyDotNet.Arrow.</param>
    /// <param name="generator">The generator to run; <see cref="PyExportGenerator"/> by default.</param>
    internal static Result Run(
        string source,
        string assemblyName = "Sample.Library",
        DocumentationMode documentation = DocumentationMode.None,
        bool arrow = false,
        IIncrementalGenerator? generator = null)
    {
        var options = new CSharpParseOptions(LanguageVersion.Preview, documentation);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, options)],
            arrow ? _references.Value.Add(_arrowPackage.Value) : _references.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [(generator ?? new PyExportGenerator()).AsSourceGenerator()],
            parseOptions: options);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        var trees = driver.GetRunResult().GeneratedTrees;
        var conversions = trees.SingleOrDefault(t => t.FilePath.EndsWith("PyDotNetExports.Conversions.g.cs", StringComparison.Ordinal));
        var generated = trees.Where(t => t != conversions).SingleOrDefault()?.ToString();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();

        return new Result(diagnostics, errors, generated, conversions?.ToString(), output);
    }
}
