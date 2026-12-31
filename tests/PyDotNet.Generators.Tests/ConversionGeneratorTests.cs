namespace PyDotNet.Generators.Tests;

/// <summary>The registrations <see cref="ConversionGenerator"/> emits for NativeAOT (#107).</summary>
public sealed class ConversionGeneratorTests
{
    private const string Api = "global::PyDotNet.Marshaling.PyConversions.";

    private static GeneratorHarness.Result Run(string body, string assemblyAttributes = "") =>
        GeneratorHarness.Run(
            """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using PyDotNet;
            using PyDotNet.Types;

            """ + assemblyAttributes + """

            namespace Sample;

            """ + body,
            generator: new ConversionGenerator());

    [Test]
    public async Task TypeArguments_RegisterTheirCompositesAndElements()
    {
        var result = Run("""
            public enum Color { Red }

            public static class Uses
            {
                public static void M(PyObject value)
                {
                    _ = value.As<List<(int, string[])>>();
                    _ = value.As<IReadOnlyList<Color?>>();
                    _ = value.As<int>();
                    _ = value.As<string>();
                }
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var source = result.Source!;
        await Assert.That(source).Contains(Api + "RegisterList<(int, string[])>();");
        await Assert.That(source).Contains(Api + "RegisterTuple<int, string[]>();");
        await Assert.That(source).Contains(Api + "RegisterValue<(int, string[])>();");
        await Assert.That(source).Contains(Api + "RegisterArray<string>();");
        await Assert.That(source).Contains(Api + "RegisterList<global::Sample.Color?>();");
        await Assert.That(source).Contains(Api + "RegisterValue<global::Sample.Color>();");
        await Assert.That(source).Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]");

        // Leaf types need nothing generated.
        await Assert.That(source).DoesNotContain("RegisterValue<int>");
        await Assert.That(source).DoesNotContain("<string>();\n            " + Api + "RegisterValue");
    }

    [Test]
    public async Task DelegatesPassedIn_RegisterTheirParametersAndAwaitedResults()
    {
        var result = Run("""
            public static class Uses
            {
                public static void M(PyObject callable)
                {
                    Func<int[], List<double>, Task<int>> sum = (a, b) => Task.FromResult(0);
                    _ = PyObject.FromDelegate(sum);
                    _ = PyObject.FromDelegate((Func<(long, bool), ValueTask<string[]>>)(t => default));
                }
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();

        var source = result.Source!;
        await Assert.That(source).Contains(Api + "RegisterArray<int>();");
        await Assert.That(source).Contains(Api + "RegisterList<double>();");
        await Assert.That(source).Contains(Api + "RegisterTask<int>();");
        await Assert.That(source).Contains(Api + "RegisterTuple<long, bool>();");
        await Assert.That(source).Contains(Api + "RegisterValueTask<string[]>();");

        // A result goes to Python, which needs no conversion generated.
        await Assert.That(source).DoesNotContain("RegisterArray<string>");
    }

    [Test]
    public async Task PyConversionAttribute_RegistersTypesSeenNowhereElse()
    {
        var result = Run(
            "public struct Point { public int X; }",
            "[assembly: PyConversion(typeof(List<Sample.Point>))]");

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source!).Contains(Api + "RegisterList<global::Sample.Point>();");
        await Assert.That(result.Source!).Contains(Api + "RegisterValue<global::Sample.Point>();");
    }

    [Test]
    public async Task OpenOrInaccessibleTypes_AreLeftOut()
    {
        var result = Run("""
            public static class Uses
            {
                private sealed class Hidden { }

                public static List<T> Open<T>(PyObject value) => value.As<List<T>>();

                public static void M(PyObject value) => _ = value.As<List<Hidden>>();
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source).IsNull();
    }

    [Test]
    public async Task CallsOutsidePyDotNet_AreIgnored()
    {
        var result = Run("""
            public static class Uses
            {
                public static List<int[]> M() => new List<int[]>();
            }
            """);

        await Assert.That(result.Source).IsNull();
    }
}
