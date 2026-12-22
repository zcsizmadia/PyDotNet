using PyDotNet.Exports;
using PyDotNet.Types;

namespace PyDotNet.Tests.Exports;

// Classes exported to Python by the source generator, into this assembly's module
// "pydotnet_tests". Projected at build time; ExportTests drives them from Python.
//
// Instance members that touch no state, and a public field, are what the projection is
// being tested on, so the analyzers that would make them static or properties are off.
#pragma warning disable CA1051, CA1822

/// <summary>A counter exported to Python.</summary>
[PyExport]
public sealed class ExportedCounter(int start = 0)
{
    /// <summary>The largest value a counter reaches.</summary>
    public const int MaxValue = 1000;

    /// <summary>Where the counter started.</summary>
    public readonly int Start = start;

    /// <summary>The current value.</summary>
    public int Value { get; set; } = start;

    public string? Label { get; set; }

    public int Doubled => Value * 2;

    /// <summary>Adds <paramref name="amount"/>, <paramref name="times"/> times over.</summary>
    public int Add(int amount, int times = 1)
    {
        Value = Math.Min(MaxValue, Value + (amount * times));
        return Value;
    }

    public async Task<int> AddLaterAsync(int amount, CancellationToken cancellationToken = default)
    {
        await Task.Delay(1, cancellationToken).ConfigureAwait(false);
        return Add(amount);
    }

    public static string Describe(string name) => $"counter {name}";

    public ExportedCounter Copy() => new(Value);

    public static int Total(ExportedCounter first, ExportedCounter second) => first.Value + second.Value;

    public bool IsSameAs(ExportedCounter other) => ReferenceEquals(this, other);

    public static ExportedCounter? Nothing() => null;

    public int? Halve(int? value) => value / 2;

    public List<int> Range(int count) => Enumerable.Range(Value, count).ToList();

    public int SumAll(IReadOnlyList<int> values) => values.Sum();

    public Dictionary<string, int> Snapshot() => new() { ["value"] = Value, ["start"] = Start };

    public object Echo(object value) => value;

    public void Fail() => throw new InvalidOperationException("counter failure");

    [PyIgnore]
    public void Hidden()
    {
    }

    [PyName("reset_to_zero")]
    public void Reset() => Value = 0;

    public override string ToString() => $"Counter({Value})";
}

/// <summary>A point: a record, whose synthesized members are not projected.</summary>
[PyExport]
public sealed record ExportedPoint(double X, double Y)
{
    public double Length() => Math.Sqrt((X * X) + (Y * Y));
}

/// <summary>Functions only: a static class projects as a class with static methods.</summary>
[PyExport]
public static class ExportedMath
{
    public static int Square(int value) => value * value;

    public static PyObject PassThrough(PyObject value) => value;
}

/// <summary>Created only from .NET.</summary>
[PyExport]
public sealed class ExportedToken
{
    private ExportedToken()
    {
    }

    public int Answer => 42;

    public static ExportedToken Create() => new();
}
