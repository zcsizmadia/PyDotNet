namespace PyDotNet.Generators.Tests;

/// <summary>The <c>[DataFrameRecord]</c> materializer generator (#246).</summary>
public sealed class DataFrameRecordGeneratorTests
{
    private const string Usings = """
        using System;
        using System.Diagnostics.CodeAnalysis;
        using PyDotNet.DataFrames;

        """;

    private static GeneratorHarness.Result Run(string source) =>
        GeneratorHarness.Run(Usings + source, generator: new DataFrameRecordGenerator());

    [Test]
    public async Task NoRecords_GeneratesNothing()
    {
        var result = Run("public sealed record Plain(int N);");

        await Assert.That(result.Source).IsNull();
        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
    }

    [Test]
    public async Task AwkwardTypes_GenerateCodeThatCompiles()
    {
        var result = Run("""
            namespace Sample;

            public enum Level : byte { Low, High }

            [DataFrameRecord]
            public readonly record struct Reading(string Sensor, double? Value, Level? Level)
            {
                public long Sequence { get; init; }
            }

            [DataFrameRecord]
            public sealed class Account
            {
                public required string Owner { get; init; }
                public required decimal Balance { get; set; }
                public int @class { get; set; }
            }

            [DataFrameRecord]
            public sealed class Checked
            {
                [SetsRequiredMembers]
                public Checked(string owner) => Owner = owner;
                public Checked() { }
                public required string Owner { get; set; }
            }

            public class Entity
            {
                public long Id { get; init; }
                public string Hidden { get; set; } = "";
            }

            [DataFrameRecord]
            public sealed class Customer : Entity
            {
                public Customer(string name, ref int unusable) => Name = name;
                public Customer(string name) => Name = name;
                public string Name { get; }
                public new int Hidden { get; set; }
                public Uri? Link { get; set; }
                public int this[int i] { get => i; set { } }
                public static int Shared { get; set; }
                public int Private { get; private set; }
            }

            public static class Outer
            {
                [DataFrameRecord]
                internal struct Nested
                {
                    public DateTime When { get; set; }
                }
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source!).Contains("DataFrameRecords.Register<global::Sample.Outer.Nested>");

        // The by-reference constructor, the indexer, the static and the privately set
        // properties are left out; the hiding property wins over the hidden one.
        await Assert.That(result.Source!).DoesNotContain("\"unusable\"");
        await Assert.That(result.Source!).DoesNotContain("\"Shared\"");
        await Assert.That(result.Source!).DoesNotContain("\"Private\"");
        await Assert.That(result.Source!).Contains("new global::PyDotNet.DataFrames.Materialization.RecordMember(\"Hidden\", typeof(int), -1)");
        await Assert.That(result.Source!).DoesNotContain("RecordMember(\"Hidden\", typeof(string)");
    }

    [Test]
    [Arguments("[DataFrameRecord] public sealed record Box<T>(T Value);", "it is generic")]
    [Arguments("[DataFrameRecord] public abstract record Shape(int Sides);", "it is abstract")]
    [Arguments("public class Outer { [DataFrameRecord] private sealed record Hidden(int N); }", "isn't visible")]
    [Arguments("public class Outer<T> { [DataFrameRecord] public sealed record Inner(int N); }", "generic type")]
    [Arguments(
        "public class Base<T> { public T? Value { get; init; } } [DataFrameRecord] public sealed class Derived : Base<int> { }",
        "init-only property 'Value'")]
    public async Task Unsupported_Types_AreErrors(string source, string reason)
    {
        var result = Run(source);

        var diagnostic = result.GeneratorDiagnostics.Single();
        await Assert.That(diagnostic.Id).IsEqualTo("PYR001");
        await Assert.That(diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Contains(reason);
        await Assert.That(result.CompilationErrors).IsEmpty();
    }
}
