using System.Globalization;
using Microsoft.CodeAnalysis;

namespace PyDotNet.Generators.Tests;

public sealed class PyExportGeneratorTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using PyDotNet.Exports;

        """;

    [Test]
    public async Task NoExports_GeneratesNothing()
    {
        var result = GeneratorHarness.Run(Usings + "public class Plain { }");

        await Assert.That(result.Source).IsNull();
        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
    }

    [Test]
    public async Task ExportedSignatures_RegisterTheirConversionsForNativeAot()
    {
        // The delegates the export generator emits are invisible to ConversionGenerator, so
        // it registers what their parameters and awaited results need itself (#105 R1).
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Calculator(List<int> seed)
            {
                public IReadOnlyList<(string, double)> Pairs { get; set; } = [];
                public double Sum(IReadOnlyList<Calculator> others, int[] weights, (int, string) tag) => 0;
                public Task<double> LaterAsync(double[]? values) => Task.FromResult(0d);
                public ValueTask<long> CountAsync() => default;
                public int Plain(int value, string text) => value;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        const string Api = "global::PyDotNet.Marshaling.PyConversions.";
        var conversions = result.Conversions!;
        await Assert.That(conversions).Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]");
        await Assert.That(conversions).Contains(Api + "RegisterList<int>();");
        await Assert.That(conversions).Contains(Api + "RegisterList<(string, double)>();");
        await Assert.That(conversions).Contains(Api + "RegisterTuple<string, double>();");
        await Assert.That(conversions).Contains(Api + "RegisterList<global::Sample.Calculator>();");
        await Assert.That(conversions).Contains(Api + "RegisterArray<int>();");
        await Assert.That(conversions).Contains(Api + "RegisterTuple<int, string>();");
        await Assert.That(conversions).Contains(Api + "RegisterValue<(int, string)>();");
        await Assert.That(conversions).Contains(Api + "RegisterArray<double>();");
        await Assert.That(conversions).Contains(Api + "RegisterTask<double>();");
        await Assert.That(conversions).Contains(Api + "RegisterValueTask<long>();");
    }

    [Test]
    public async Task ExportedSignatures_OfPlainTypes_RegisterNothing()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Plain
            {
                public int Add(int left, double right, string name) => left;
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source).IsNotNull();
        await Assert.That(result.Conversions).IsNull();
    }

    [Test]
    public async Task ExportedClass_GeneratesCodeThatCompiles()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Calculator(int seed = 0)
            {
                public const double Pi = 3.14;
                public int Total { get; set; } = seed;
                public int Add(int left, int right = 2) => Total += left + right;
                public static string Greet(string name) => name;
                public Task<int> LaterAsync(int value, CancellationToken cancellationToken = default) => Task.FromResult(value);
                public override string ToString() => "calc";
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source).Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]");
    }

    [Test]
    public async Task Stub_DescribesTheProjection()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            /// <summary>Adds numbers.</summary>
            [PyExport]
            public sealed class Calculator(int seed = 0)
            {
                /// <summary>Close enough.</summary>
                public const double Pi = 3.14;

                /// <summary>The running total.</summary>
                public int Total { get; set; } = seed;

                public string? Name { get; init; }

                /// <summary>Adds <paramref name="left"/> and <paramref name="right"/>.</summary>
                public int Add(int left, int right = 2) => Total += left + right;

                public static string Greet(string name) => name;

                public Task<int> LaterAsync(int value, CancellationToken cancellationToken = default) => Task.FromResult(value);

                public Calculator Copy() => new(Total);

                public List<double> History(IEnumerable<int> from) => [];

                public int? Maybe(DateTime when, Guid id) => null;

                public void Reset() { }

                public override string ToString() => "calc";
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.Stub).IsEqualTo(""""
            # Generated by PyDotNet from Sample.Library. Do not edit.

            from collections.abc import Awaitable
            from collections.abc import Sequence
            from typing import Final
            import datetime
            import uuid

            __all__ = ['Calculator']


            class Calculator:
                """Adds numbers."""

                def __init__(self, seed: int = ...) -> None: ...

                PI: Final[float]
                """Close enough."""

                @property
                def total(self) -> int:
                    """The running total."""
                    ...
                @total.setter
                def total(self, value: int) -> None: ...

                @property
                def name(self) -> str | None: ...

                def add(self, left: int, right: int = ...) -> int:
                    """Adds left and right."""
                    ...

                @staticmethod
                def greet(name: str) -> str: ...

                def later_async(self, value: int) -> Awaitable[int]: ...

                def copy(self) -> Calculator: ...

                def history(self, from_: Sequence[int]) -> list[float]: ...

                def maybe(self, when: datetime.datetime, id: uuid.UUID | str) -> int | None: ...

                def reset(self) -> None: ...

                def __str__(self) -> str: ...

            """".Replace("\r\n", "\n"));
    }

    [Test]
    [Arguments(DocumentationMode.None)]
    [Arguments(DocumentationMode.Parse)]
    [Arguments(DocumentationMode.Diagnose)]
    public async Task Docstrings_DoNotDependOnTheDocumentationMode(DocumentationMode mode)
    {
        var result = GeneratorHarness.Run(Usings + """
            /// <summary>
            /// First line,
            /// continued. See <see cref="System.String"/>.
            /// </summary>
            [PyExport]
            public static class Documented { }
            """, documentation: mode);

        await Assert.That(result.Source).Contains("\"First line, continued. See String.\"");
    }

    [Test]
    public async Task ModuleName_DefaultsToTheAssemblyName()
    {
        var result = GeneratorHarness.Run(Usings + "[PyExport] public static class A { }", assemblyName: "Acme.Data-Tools");

        await Assert.That(result.Source).Contains("\"acme_data_tools\",");
    }

    [Test]
    public async Task ModuleName_ComesFromPyModule()
    {
        var result = GeneratorHarness.Run(Usings + """
            [assembly: PyModule("acme")]
            [PyExport] public static class A { }
            """);

        await Assert.That(result.Source).Contains("\"acme\",");
    }

    [Test]
    public async Task InvalidModuleName_IsReported()
    {
        var result = GeneratorHarness.Run(Usings + """
            [assembly: PyModule("not valid")]
            [PyExport] public static class A { }
            """);

        await Assert.That(result.Ids).Contains("PYX009");
        await Assert.That(result.Source).IsNull();
    }

    [Test]
    public async Task Hierarchy_DerivedClassesNameTheirExportedBase_BasesComeFirst()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Circle : NamedShape
            {
                public Circle(double radius) => Radius = radius;
                public double Radius { get; }
                public override double Area() => 3.0 * Radius * Radius;
            }

            public abstract class NamedShape : Shape
            {
                public string Describe() => "a shape";
                public new string Kind => "named";
            }

            [PyExport]
            public abstract class Shape
            {
                public abstract double Area();
                public string Kind => "shape";
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var source = result.Source!;
        await Assert.That(source.IndexOf("typeof(global::Sample.Shape),\n                        null,", StringComparison.Ordinal))
            .IsLessThan(source.IndexOf("typeof(global::Sample.Circle),\n                        typeof(global::Sample.Shape),", StringComparison.Ordinal))
            .And.IsGreaterThanOrEqualTo(0);

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class Shape:");
        await Assert.That(stub).Contains("class Circle(Shape):");
        await Assert.That(stub.IndexOf("class Shape:", StringComparison.Ordinal))
            .IsLessThan(stub.IndexOf("class Circle(Shape):", StringComparison.Ordinal));

        // Circle gets what NamedShape, which is not exported, adds: Describe, and the Kind
        // that hides Shape's. Shape's own members come from the Python base class.
        var circle = stub.Substring(stub.IndexOf("class Circle(Shape):", StringComparison.Ordinal));
        await Assert.That(circle).Contains("def describe(self) -> str:");
        await Assert.That(circle).Contains("def kind(self) -> str:");
        await Assert.That(circle).Contains("def area(self) -> float:");
        await Assert.That(circle.Split(["def area("], StringSplitOptions.None).Length).IsEqualTo(2);
    }

    [Test]
    public async Task IncludeDerived_ExportsTheHierarchy_AndReportsWhatItLeftOut()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport(IncludeDerived = true)]
            public abstract class Node
            {
                public abstract int Count();
            }

            public sealed class Leaf : Node
            {
                public override int Count() => 1;
            }

            public sealed class Pair(Node left, Node right) : Node
            {
                public Node Left => left;
                public override int Count() => left.Count() + right.Count();
            }

            internal sealed class Internal : Node
            {
                public override int Count() => 0;
            }

            public sealed class Box<T> : Node
            {
                public override int Count() => 1;
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class Leaf(Node):");
        await Assert.That(stub).Contains("class Pair(Node):");
        await Assert.That(stub).Contains("class Internal(Node):");   // this assembly's own
        await Assert.That(stub).Contains("def left(self) -> Node:");
        await Assert.That(stub).DoesNotContain("class Box");

        var included = result.GeneratorDiagnostics.Single(d => d.Id == "PYX014").GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(included).IsEqualTo("IncludeDerived on Node exports 3 type(s): Sample.Internal, Sample.Leaf, Sample.Pair");
        var skipped = result.GeneratorDiagnostics.Single(d => d.Id == "PYX015").GetMessage(CultureInfo.InvariantCulture);
        await Assert.That(skipped).StartsWith("'Sample.Box<T>' is not exported by IncludeDerived on Node: it is generic");
    }

    [Test]
    public async Task IncludeDerived_OnTheAssemblyForm_ExportsTheRootAndItsHierarchy()
    {
        var result = GeneratorHarness.Run(Usings + """
            [assembly: PyExport(typeof(Sample.Animal), IncludeDerived = true)]

            namespace Sample;

            public class Animal
            {
                public virtual string Sound() => "...";
            }

            public class Dog : Animal
            {
                public override string Sound() => "woof";
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Stub!).Contains("class Animal:");
        await Assert.That(result.Stub!).Contains("class Dog(Animal):");
    }

    [Test]
    public async Task NamespacePattern_ExportsTheNamespacesClasses_NotNestedNamespaces()
    {
        var result = GeneratorHarness.Run(Usings + """
            [assembly: PyExport("Geometry.*")]

            namespace Geometry
            {
                public sealed class Point(double x, double y)
                {
                    public double X => x;
                    public double Y => y;
                }

                public static class Distance
                {
                    public static double Between(Point a, Point b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
                }

                public interface IShape { }

                public struct Size { }
            }

            namespace Geometry.Solids
            {
                public sealed class Cube { }
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        var stub = result.Stub!;
        await Assert.That(stub).Contains("class Point:");
        await Assert.That(stub).Contains("def between(a: Point, b: Point) -> float:");
        await Assert.That(stub).DoesNotContain("class Cube");
        await Assert.That(stub).Contains("class IShape:");
        await Assert.That(stub).Contains("class Size:");
        await Assert.That(result.GeneratorDiagnostics.Single(d => d.Id == "PYX014").GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("[assembly: PyExport(\"Geometry.*\")] exports 4 type(s): Geometry.Distance, Geometry.IShape, Geometry.Point, Geometry.Size");
    }

    [Test]
    [Arguments("Geometry")]
    [Arguments("Geometry.**")]
    [Arguments("*")]
    public async Task NamespacePattern_Malformed_IsReported(string pattern)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            [assembly: PyExport("{{pattern}}")]
            namespace Geometry { public sealed class Point { } }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX001"]);
    }

    [Test]
    public async Task Interfaces_AreExported_AndClassesDeriveFromThem()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public interface INamed
            {
                string Name { get; }
            }

            [PyExport]
            public interface IAccount : INamed
            {
                double Balance { get; }
                void Deposit(double amount);
            }

            public interface IHidden
            {
                int Secret();
            }

            [PyExport]
            public interface IAudited : IHidden
            {
                int Changes { get; }
            }

            [PyExport]
            public sealed class Vault : IAccount, IAudited
            {
                private double _balance;
                string INamed.Name => "vault";
                double IAccount.Balance => _balance;
                void IAccount.Deposit(double amount) => _balance += amount;
                int IAudited.Changes => 0;
                int IHidden.Secret() => 42;
                public static IAccount Open() => new Vault();
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class INamed:");
        await Assert.That(stub).Contains("class IAccount(INamed):");
        await Assert.That(stub).Contains("class Vault(IAccount, IAudited):");
        await Assert.That(stub).Contains("def open() -> IAccount:");

        // IHidden isn't exported, so IAudited carries its members.
        var audited = stub.Substring(stub.IndexOf("class IAudited", StringComparison.Ordinal));
        await Assert.That(audited.Substring(0, audited.IndexOf("\n\n\n", StringComparison.Ordinal))).Contains("def secret(self) -> int:");

        // Explicit implementations are called through the interface.
        await Assert.That(result.Source!).Contains("global::Sample.IAccount self, double amount");
        await Assert.That(stub.IndexOf("class INamed:", StringComparison.Ordinal))
            .IsLessThan(stub.IndexOf("class IAccount(INamed):", StringComparison.Ordinal));
    }

    [Test]
    public async Task Interfaces_StaticAbstractMembers_AreReported()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport]
            public interface IParse
            {
                static abstract IParse Parse(string text);
            }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX003"]);
    }

    [Test]
    public async Task IncludeDerived_OnAnInterface_ExportsItsImplementations()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport(IncludeDerived = true)]
            public interface IShape
            {
                double Area();
            }

            public sealed class Square(double side) : IShape
            {
                public double Area() => side * side;
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Stub!).Contains("class Square(IShape):");
    }

    [Test]
    public async Task Structs_AreExported_ReadOnly_WithTheirDeclaredConstructor()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public struct Money(decimal amount, string currency)
            {
                public decimal Amount { get; set; } = amount;
                public string Currency = currency;
                public readonly Money Add(Money other) => new(Amount + other.Amount, Currency);
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class Money:");
        await Assert.That(stub).Contains("def __init__(self, amount: decimal.Decimal, currency: str) -> None:");
        await Assert.That(stub).Contains("def add(self, other: Money) -> Money:");
        await Assert.That(stub).DoesNotContain(".setter");
    }

    [Test]
    public async Task ConstrainedGenerics_AreClosedOverTheExportedTypesTheyAdmit()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public abstract class Shape
            {
                public abstract double Area();
            }

            [PyExport]
            public sealed class Circle : Shape
            {
                public override double Area() => 3;
            }

            [PyExport]
            public sealed class Square : Shape
            {
                public override double Area() => 4;
            }

            [PyExport]
            public sealed class Unrelated { }

            [PyExport]
            public sealed class Bag<T> where T : Shape
            {
                private readonly List<T> _items = [];
                public void Add(T item) => _items.Add(item);
                public T First() => _items[0];
                public int Count => _items.Count;
            }
            """);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class BagOfCircle:");
        await Assert.That(stub).Contains("class BagOfShape:");
        await Assert.That(stub).Contains("class BagOfSquare:");
        await Assert.That(stub).DoesNotContain("BagOfUnrelated");
        await Assert.That(stub).Contains("def add(self, item: Circle) -> None:");
        await Assert.That(stub).Contains("def first(self) -> Square:");
        await Assert.That(result.GeneratorDiagnostics.Single(d => d.Id == "PYX014").GetMessage(CultureInfo.InvariantCulture))
            .IsEqualTo("[PyExport] on Sample.Bag<T> exports 3 type(s): Sample.Bag<Sample.Circle>, Sample.Bag<Sample.Shape>, Sample.Bag<Sample.Square>");
    }

    [Test]
    public async Task ConstrainedGenerics_WithTooManyConstructions_AreReported()
    {
        var classes = string.Join("\n", Enumerable.Range(0, 9).Select(i => $"[PyExport] public sealed class C{i} : Base {{ }}"));
        var result = GeneratorHarness.Run(Usings + $$"""
            namespace Sample;

            [PyExport]
            public abstract class Base { }

            {{classes}}

            [PyExport]
            public sealed class Pair<TLeft, TRight> where TLeft : Base where TRight : Base { }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX001"]);
        await Assert.That(result.GeneratorDiagnostics.Single().GetMessage(CultureInfo.InvariantCulture)).Contains("100 constructions");
    }

    [Test]
    public async Task Hierarchy_BasesFromOtherAssemblies_ContributeNoMembers()
    {
        // Exception is in another assembly: reaching its members means exporting it.
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Failure : Exception
            {
                public int Code => 7;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Stub!).Contains("def code(self) -> int:");
        await Assert.That(result.Stub!).DoesNotContain("def message(");
    }

    [Test]
    public async Task Hierarchy_UnsupportedInheritedMember_IsReportedAtTheBase()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            public abstract class Base
            {
                public void Change(ref int value) { }
            }

            [PyExport]
            public sealed class Derived : Base { }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX006"]);
    }

    [Test]
    [Arguments("[PyExport] public ref struct S { }")]
    [Arguments("[PyExport] public class G<T> { }")]
    [Arguments("public class Outer { [PyExport] public class Inner { } }")]
    public async Task UnsupportedTypes_AreReported(string declaration)
    {
        var result = GeneratorHarness.Run(Usings + declaration);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX001"]);
    }

    [Test]
    [Arguments("public C() { } public C(int x) { }", "PYX002")]
    [Arguments("public event EventHandler? Changed;", "PYX003")]
    [Arguments("public int this[int i] => i;", "PYX003")]
    [Arguments("public static int Shared { get; set; }", "PYX003")]
    [Arguments("public static int Field;", "PYX003")]
    [Arguments("public int Set { set { } }", "PYX003")]
    [Arguments("public static C operator +(C a, C b) => a;", "PYX003")]
    [Arguments("public void M(IntPtr p) { }", "PYX004")]
    [Arguments("public void M(short s) { }", "PYX004")]
    [Arguments("public void M(CancellationToken t, int x) { }", "PYX004")]
    [Arguments("public IntPtr M() => default;", "PYX005")]
    [Arguments("public Task<IntPtr> M() => default!;", "PYX005")]
    [Arguments("public ReadOnlyMemory<decimal> M() => default;", "PYX005")]
    [Arguments("public void M(ref int x) { }", "PYX006")]
    [Arguments("public void M(out int x) { x = 0; }", "PYX006")]
    [Arguments("public void M(in int x) { }", "PYX006")]
    [Arguments("public void M<T>(T x) { }", "PYX007")]
    [Arguments("public void Add(int x) { } public void Add(string x) { }", "PYX008")]
    [Arguments("public int Value { get; set; } public void value() { }", "PYX008")]
    [Arguments("[PyName(\"no good\")] public void M() { }", "PYX009")]
    [Arguments("public void M(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16) { }", "PYX010")]
    public async Task UnsupportedMembers_AreReported(string member, string id)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            [PyExport]
            public class C
            {
                {{member}}
            }
            """);

        await Assert.That(result.Ids).IsEquivalentTo([id]);
        await Assert.That(result.Source).IsNull();
    }

    [Test]
    [Arguments("[PyIgnore] public event EventHandler? Changed;")]
    [Arguments("[PyIgnore] public C(int x) { } public C() { }")]
    [Arguments("public void Add(int x) { } [PyName(\"add_text\")] public void Add(string x) { }")]
    [Arguments("public void M(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15) { }")]
    [Arguments("public static void M(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16) { }")]
    [Arguments("internal void NotPublic(ref int x) { }")]
    public async Task ResolvedMembers_Compile(string member)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            [PyExport]
            public class C
            {
                {{member}}
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
    }

    [Test]
    public async Task Record_ProjectsDeclaredMembersOnly()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport]
            public sealed record Point(double X, double Y)
            {
                public double Length() => Math.Sqrt((X * X) + (Y * Y));
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("def __init__(self, x: float, y: float) -> None: ...");
        await Assert.That(stub).Contains("def x(self) -> float: ...");
        await Assert.That(stub).Contains("def length(self) -> float: ...");
        await Assert.That(stub).DoesNotContain("deconstruct");
        await Assert.That(stub).DoesNotContain("x.setter");
    }

    [Test]
    public async Task RequiredMembers_WithoutSetsRequiredMembers_AreReported()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport]
            public class C
            {
                public required int Value { get; set; }
            }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX003"]);
    }

    [Test]
    public async Task DefaultValues_AreCarriedIntoTheWrapper()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport]
            public static class Defaults
            {
                public static string M(
                    string text = "a\"b", bool flag = true, long big = -5, float f = 0.1f,
                    double d = double.NaN, decimal m = 1.25m, int? none = null, DateTime when = default) => text;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Source).Contains("long big = (long)(-5)");
        await Assert.That(result.Source).Contains("double d = double.NaN");
        await Assert.That(result.Source).Contains("decimal m = 1.25m");
    }

    [Test]
    public async Task PythonKeywordsAndCSharpKeywords_AreEscaped()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport]
            public static class Keywords
            {
                public static int Import(int from, int @class, int self) => from;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.Stub!).Contains("def import_(from_: int, class_: int, self_: int) -> int: ...");
    }

    [Test]
    public async Task ExportedTypesFromTheSameModule_AreReferencedByName()
    {
        var result = GeneratorHarness.Run(Usings + """
            [PyExport] public sealed class Node { public Node? Next { get; set; } }
            [PyExport] public static class Nodes { public static Node Make() => new(); public static int Count(IReadOnlyList<Node> nodes) => nodes.Count; }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("__all__ = ['Node', 'Nodes']");
        await Assert.That(stub).Contains("def next(self) -> Node | None: ...");
        await Assert.That(stub).Contains("def make() -> Node: ...");
        await Assert.That(stub).Contains("def count(nodes: Sequence[Node]) -> int: ...");
    }

    [Test]
    public async Task DuplicateClassNames_AreReported()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace A { [PyExport] public static class Same { } }
            namespace B { [PyExport] public static class Same { } }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX008"]);
    }

    [Test]
    public async Task UnconvertibleTypes_CrossAsHandles()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            public sealed class Connection { }

            public struct Ticket { }

            [PyExport]
            public sealed class Client(Connection connection)
            {
                public Connection Connection { get; set; } = connection;

                public Connection? Previous { get; }

                public static Connection Open(string name) => new();

                public Task<Connection> OpenAsync() => Task.FromResult(new Connection());

                public ValueTask<Ticket> TicketAsync() => default;

                public bool Same(Connection other, Connection? maybe = null) => ReferenceEquals(other, maybe);

                public IDisposable Lease() => null!;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("from pydotnet import Handle");
        await Assert.That(stub).Contains("from typing import Literal");
        await Assert.That(stub).Contains("def __init__(self, connection: Handle[Literal['Sample.Connection']]) -> None: ...");
        await Assert.That(stub).Contains("def connection(self) -> Handle[Literal['Sample.Connection']]: ...");
        await Assert.That(stub).Contains("def connection(self, value: Handle[Literal['Sample.Connection']]) -> None: ...");
        await Assert.That(stub).Contains("def previous(self) -> Handle[Literal['Sample.Connection']] | None: ...");
        await Assert.That(stub).Contains("def open(name: str) -> Handle[Literal['Sample.Connection']]: ...");
        await Assert.That(stub).Contains("def open_async(self) -> Awaitable[Handle[Literal['Sample.Connection']]]: ...");
        await Assert.That(stub).Contains("def ticket_async(self) -> Awaitable[Handle[Literal['Sample.Ticket']]]: ...");
        await Assert.That(stub).Contains("def same(self, other: Handle[Literal['Sample.Connection']], maybe: Handle[Literal['Sample.Connection']] | None = ...) -> bool: ...");
        await Assert.That(stub).Contains("def lease(self) -> Handle[Literal['System.IDisposable']]: ...");

        await Assert.That(result.Source).Contains("global::PyDotNet.Exports.PyHandle.Unwrap<global::Sample.Connection>(other, \"Client.same() argument 'other'\", false)");
        await Assert.That(result.Source).Contains("global::PyDotNet.Exports.PyHandle.Unwrap<global::Sample.Connection?>(maybe, \"Client.same() argument 'maybe'\", true)");
    }

    [Test]
    [Arguments("public void M(Span<char> s) { }", "PYX004")]
    [Arguments("public void M(ReadOnlySpan<decimal> s) { }", "PYX004")]
    [Arguments("public void M(List<Opaque> items) { }", "PYX004")]
    [Arguments("public void M(Opaque[] items) { }", "PYX004")]
    [Arguments("public void M((Opaque, int) pair) { }", "PYX004")]
    [Arguments("public void M(OpaqueStruct? item) { }", "PYX004")]
    [Arguments("public void M(DayOfWeek day) { }", "PYX004")]
    [Arguments("public List<Opaque> M() => [];", "PYX005")]
    [Arguments("public Task<List<Opaque>> M() => default!;", "PYX005")]
    public async Task TypesAHandleCannotHold_AreStillReported(string member, string id)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            public sealed class Opaque { }
            public struct OpaqueStruct { }

            [PyExport]
            public class C
            {
                {{member}}
            }
            """);

        await Assert.That(result.Ids).IsEquivalentTo([id]);
    }

    [Test]
    public async Task ForeignTypes_AreExportedFromTheAssembly()
    {
        var result = GeneratorHarness.Run(Usings + """
            using System.Text;

            [assembly: PyExport(typeof(StringBuilder))]
            [assembly: PyExport(typeof(Queue<string>))]
            [assembly: PyExport(typeof(Math))]
            [assembly: PyExport(typeof(System.IO.Stream))]

            namespace Sample;

            [PyExport]
            public sealed class Factory
            {
                public StringBuilder Builder() => new();

                public System.IO.Stream Open() => System.IO.Stream.Null;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("__all__ = ['Factory', 'Math', 'QueueOfString', 'Stream', 'StringBuilder']");

        // Overloads: the one Python reaches most naturally.
        await Assert.That(stub).Contains("def append(self, value: str | None) -> StringBuilder: ...");
        await Assert.That(stub).Contains("def max(val1: float, val2: float) -> float: ...");
        await Assert.That(stub).Contains("def __str__(self) -> str: ...");

        // A closed generic, named after its type arguments.
        await Assert.That(stub).Contains("class QueueOfString:");
        await Assert.That(stub).Contains("def enqueue(self, item: str) -> None: ...");

        // Abstract: exported for the instances .NET returns, never constructed.
        var stream = stub.Substring(stub.IndexOf("class Stream:", StringComparison.Ordinal));
        var next = stream.IndexOf("\nclass ", StringComparison.Ordinal);
        stream = next < 0 ? stream : stream.Substring(0, next);
        await Assert.That(stream).DoesNotContain("def __init__");

        // Other exported members see them as classes, not handles.
        await Assert.That(stub).Contains("def builder(self) -> StringBuilder: ...");
        await Assert.That(stub).Contains("def open(self) -> Stream: ...");

        // What was left out, and which overload was chosen, is reported as information.
        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity != DiagnosticSeverity.Info)).IsEmpty();
        // The number of other overloads depends on the BCL version, so only the choice is checked.
        await Assert.That(result.GeneratorDiagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            .Contains(m => m.StartsWith("'StringBuilder.Append' is exported as 'Append(string)', and its ", StringComparison.Ordinal));
        await Assert.That(result.Ids).Contains("PYX011");
    }

    [Test]
    public async Task ForeignTypes_NameAndIgnore()
    {
        var result = GeneratorHarness.Run(Usings + """
            using System.Text;

            [assembly: PyExport(typeof(StringBuilder), Name = "Builder", Ignore = ["Append(string)", "Clear", ".ctor()"])]
            """);

        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("class Builder:");
        await Assert.That(stub).Contains("def append(self, value: float) -> Builder: ...");
        await Assert.That(stub).DoesNotContain("def clear(");
        // With the parameterless constructor ignored, the next by preference: string
        // ranks above int.
        await Assert.That(stub).Contains("def __init__(self, value: str | None) -> None: ...");
    }

    [Test]
    [Arguments("[assembly: PyExport(typeof(List<>))]", "has no base class or interface constraint")]
    [Arguments("[assembly: PyExport(typeof(string))]", "PyDotNet already converts it")]
    [Arguments("[assembly: PyExport(typeof(List<int>))]", "PyDotNet already converts it")]
    [Arguments("[assembly: PyExport(typeof(int[]))]", "only classes, interfaces and structs can be exported")]
    [Arguments("[assembly: PyExport(typeof(Uri))][assembly: PyExport(typeof(Uri))]", "it is exported more than once")]
    [Arguments("[assembly: PyExport(typeof(Sample.Owned))]", "it is marked [PyExport] where it is declared")]
    [Arguments("[assembly: PyExport]", "name the class to export")]
    [Arguments("[PyExport(typeof(Uri))] public class OnAClass { }", "on a class, [PyExport] takes only IncludeDerived")]
    [Arguments("[PyExport(Name = \"X\")] public class OnAClass { }", "on a class, [PyExport] takes only IncludeDerived")]
    public async Task ForeignTypes_ThatCannotBeExported_AreErrors(string declaration, string reason)
    {
        var result = GeneratorHarness.Run(Usings + declaration + """

            namespace Sample
            {
                [PyExport]
                public sealed class Owned { }
            }
            """);

        var errors = result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        await Assert.That(errors.Select(d => d.Id)).IsEquivalentTo(["PYX001"]);
        await Assert.That(errors[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Contains(reason);
    }

    [Test]
    public async Task ForeignTypes_PythonNameCollision_IsAnError()
    {
        var result = GeneratorHarness.Run(Usings + """
            [assembly: PyExport(typeof(Uri))]

            namespace Sample;

            [PyExport]
            public sealed class Uri { }
            """);

        await Assert.That(result.GeneratorDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id))
            .IsEquivalentTo(["PYX008"]);
    }

    [Test]
    public async Task ForeignTypes_OverloadPreference()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            public static class Overloaded
            {
                public static void M(bool b) { }
                public static void M(int i) { }
                public static void M(long l) { }
                public static void M(object o) { }
                public static void M(string s, int i) { }
                public static void M(double d) { }
                public static void M(string s) { }
                public static void M() { }
            }
            """);

        var type = result.Compilation.GetTypeByMetadataName("Sample.Overloaded")!;
        var order = ForeignExport.ByPreference(type.GetMembers("M").OfType<IMethodSymbol>()).Select(ForeignExport.Signature);

        // Fewest parameters, then string, double, long, int, bool, anything else.
        await Assert.That(string.Join(" ", order))
            .IsEqualTo("M() M(string) M(double) M(long) M(int) M(bool) M(object) M(string,int)");
    }

    [Test]
    public async Task SpanParameters_BorrowThePythonBuffer()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Stats
            {
                public Stats(ReadOnlySpan<byte> seed) { }

                public static double Sum(ReadOnlySpan<double> values) => 0;

                public void Scale(Span<float> values, float factor) { }

                public static long Mixed(ReadOnlySpan<sbyte> a, ReadOnlySpan<short> b, ReadOnlySpan<ushort> c,
                    ReadOnlySpan<int> d, ReadOnlySpan<uint> e, ReadOnlySpan<long> f, Span<ulong> g, Span<byte> h) => 0;

                public Task<int> CountAsync(ReadOnlySpan<int> values) => Task.FromResult(values.Length);
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("from typing_extensions import Buffer");
        await Assert.That(stub).Contains("def __init__(self, seed: Buffer) -> None: ...");
        await Assert.That(stub).Contains("def sum(values: Buffer) -> float: ...");
        await Assert.That(stub).Contains("def scale(self, values: Buffer, factor: float) -> None: ...");
        await Assert.That(stub).Contains("def count_async(self, values: Buffer) -> Awaitable[int]: ...");

        var source = result.Source!;
        await Assert.That(source).Contains(
            "using var __buffer_values = global::PyDotNet.Exports.PySpanArgument" +
            ".Acquire<double>(values, false, \"Stats.sum() argument 'values'\");");
        await Assert.That(source).Contains("PySpanArgument.Acquire<float>(values, true, \"Stats.scale() argument 'values'\");");
        await Assert.That(source).Contains("__buffer_values.Span, factor");
    }

    [Test]
    public async Task MemoryResults_AreLentAsMemoryviews()
    {
        var result = GeneratorHarness.Run(Usings + """
            namespace Sample;

            [PyExport]
            public sealed class Samples
            {
                public ReadOnlyMemory<double> Values { get; } = new double[3];

                public static Memory<float> Scratch() => new float[2];

                public static ReadOnlyMemory<byte> Bytes() => default;

                public static ReadOnlyMemory<sbyte> A() => default;
                public static ReadOnlyMemory<short> B() => default;
                public static ReadOnlyMemory<ushort> C() => default;
                public static Memory<int> D() => default;
                public static Memory<uint> E() => default;
                public static Memory<long> F() => default;
                public static Memory<ulong> G() => default;

                public Task<ReadOnlyMemory<int>> LoadAsync() => Task.FromResult<ReadOnlyMemory<int>>(new int[1]);

                public ValueTask<Memory<double>> LoadValueAsync() => default;
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("def values(self) -> memoryview:");
        await Assert.That(stub).Contains("def scratch() -> memoryview: ...");
        await Assert.That(stub).Contains("def bytes() -> memoryview: ...");
        await Assert.That(stub).Contains("def load_async(self) -> Awaitable[memoryview]: ...");
        await Assert.That(stub).Contains("def load_value_async(self) -> Awaitable[memoryview]: ...");

        var source = result.Source!;
        await Assert.That(source).Contains("global::PyDotNet.Exports.PyMemoryResult.Wrap(global::Sample.Samples.Scratch())");
        await Assert.That(source).Contains("global::PyDotNet.Exports.PyMemoryResult.Wrap(self.Values)");
        await Assert.That(source).Contains("global::PyDotNet.Exports.PyMemoryResult.WrapAsync(self.LoadAsync())");
    }

    [Test]
    public async Task DLPackArrays_AreImportedAndExported()
    {
        var result = GeneratorHarness.Run(Usings + """
            using PyDotNet.Types;

            namespace Sample;

            [PyExport]
            public static class Tensors
            {
                public static DLPackArray Scale(DLPackTensor tensor, double factor) => DLPackArray.Create<double>(new double[1], 1);

                public static long Count(DLPackTensor? tensor = null) => tensor?.ElementCount ?? 0;

                public static Task<DLPackArray> LoadAsync() => Task.FromResult(DLPackArray.Create<float>(new float[2], 2));
            }
            """);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("from pydotnet import DLPackArray");
        await Assert.That(stub).Contains("from pydotnet import DLPackExportable");
        await Assert.That(stub).Contains("def scale(tensor: DLPackExportable, factor: float) -> DLPackArray: ...");
        await Assert.That(stub).Contains("def count(tensor: DLPackExportable | None = ...) -> int: ...");
        await Assert.That(stub).Contains("def load_async() -> Awaitable[DLPackArray]: ...");

        var source = result.Source!;
        await Assert.That(source).Contains(
            "using var __dlpack_tensor = global::PyDotNet.Exports.PyDLPackArgument.Import(tensor, \"Tensors.scale() argument 'tensor'\", false);");
        await Assert.That(source).Contains("global::Sample.Tensors.Scale(__dlpack_tensor!, factor)");
        await Assert.That(source).Contains("global::Sample.Tensors.Count(__dlpack_tensor)");
    }

    [Test]
    public async Task DLPackParameters_OnAsyncMethods_AreReported()
    {
        var result = GeneratorHarness.Run(Usings + """
            using PyDotNet.Types;

            namespace Sample;

            [PyExport]
            public static class Tensors
            {
                public static Task<int> M(DLPackTensor tensor) => Task.FromResult(0);
            }
            """);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX003"]);
        await Assert.That(result.GeneratorDiagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Contains("async methods");
    }

    private const string ArrowSample = """
        using Apache.Arrow;
        using Apache.Arrow.Ipc;

        namespace Sample;

        [PyExport]
        public static class Frames
        {
            public static RecordBatch Normalize(RecordBatch batch) => batch;

            public static long CountRows(IArrowArrayStream stream) => 0;

            public static RecordBatch? Maybe(RecordBatch? batch = null) => batch;

            public static IArrowArrayStream Open() => null!;

            public static Task<RecordBatch> LoadAsync() => Task.FromResult<RecordBatch>(null!);
        }
        """;

    [Test]
    public async Task ArrowData_IsExchangedThroughPyDotNetArrow()
    {
        var result = GeneratorHarness.Run(Usings + ArrowSample, arrow: true);

        await Assert.That(result.GeneratorDiagnostics).IsEmpty();
        await Assert.That(result.CompilationErrors).IsEmpty();

        var stub = result.Stub!;
        await Assert.That(stub).Contains("from pydotnet import ArrowStream");
        await Assert.That(stub).Contains("def normalize(batch: ArrowArrayExportable | ArrowStreamExportable) -> ArrowStream: ...");
        await Assert.That(stub).Contains("def count_rows(stream: ArrowStreamExportable) -> int: ...");
        await Assert.That(stub).Contains("def maybe(batch: ArrowArrayExportable | ArrowStreamExportable | None = ...) -> ArrowStream | None: ...");
        await Assert.That(stub).Contains("def open() -> ArrowStream: ...");
        await Assert.That(stub).Contains("def load_async() -> Awaitable[ArrowStream]: ...");

        var source = result.Source!;
        await Assert.That(source).Contains(
            "using var __arrow_batch = global::PyDotNet.Arrow.PyArrowInterop.ImportRecordBatch(batch, \"Frames.normalize() argument 'batch'\", false);");
        await Assert.That(source).Contains("PyArrowInterop.ImportStream(stream, \"Frames.count_rows() argument 'stream'\", false);");
        await Assert.That(source).Contains("global::PyDotNet.Arrow.PyArrowInterop.Export(global::Sample.Frames.Normalize(__arrow_batch.Value!))");
        await Assert.That(source).Contains("global::PyDotNet.Arrow.PyArrowInterop.ExportAsync(global::Sample.Frames.LoadAsync())");
    }

    [Test]
    public async Task ArrowData_WithoutPyDotNetArrow_WarnsAndCrossesAsAHandle()
    {
        var result = GeneratorHarness.Run(Usings + ArrowSample);

        await Assert.That(result.CompilationErrors).IsEmpty();
        await Assert.That(result.GeneratorDiagnostics.All(d => d.Id == "PYX013")).IsTrue();
        await Assert.That(result.GeneratorDiagnostics.Select(d => d.Severity).Distinct()).IsEquivalentTo([DiagnosticSeverity.Warning]);
        await Assert.That(result.GeneratorDiagnostics.Select(d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)))
            .Contains("Frames.Normalize(RecordBatch) uses Apache.Arrow's RecordBatch, which crosses to Python as an opaque handle. " +
                      "Reference the PyDotNet.Arrow package to exchange it as Arrow data, without copying.");
        await Assert.That(result.Stub!).Contains("Handle[Literal['Apache.Arrow.RecordBatch']]");
    }

    [Test]
    [Arguments("public static Task<int> M(RecordBatch batch) => Task.FromResult(0);", "async methods")]
    [Arguments("public RecordBatch Batch { get; } = null!;", "not properties")]
    public async Task ArrowData_WhereItCannotBeLent_IsReported(string member, string reason)
    {
        var result = GeneratorHarness.Run(Usings + $$"""
            using Apache.Arrow;

            namespace Sample;

            [PyExport]
            public sealed class Holder
            {
                {{member}}
            }
            """, arrow: true);

        await Assert.That(result.Ids).IsEquivalentTo(["PYX003"]);
        await Assert.That(result.GeneratorDiagnostics[0].GetMessage(System.Globalization.CultureInfo.InvariantCulture)).Contains(reason);
    }

    [Test]
    public async Task SnakeCase_HandlesAcronymsAndDigits()
    {
        await Assert.That(Naming.ToSnakeCase("AddNumbers")).IsEqualTo("add_numbers");
        await Assert.That(Naming.ToSnakeCase("HTTPServer")).IsEqualTo("http_server");
        await Assert.That(Naming.ToSnakeCase("ToJSON")).IsEqualTo("to_json");
        await Assert.That(Naming.ToSnakeCase("firstValue")).IsEqualTo("first_value");
        await Assert.That(Naming.ToSnakeCase("X")).IsEqualTo("x");
    }
}
