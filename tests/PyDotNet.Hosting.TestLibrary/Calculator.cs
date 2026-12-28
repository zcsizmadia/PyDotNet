using PyDotNet.Exports;

[assembly: PyModule("hosting_testlib")]

namespace PyDotNet.Hosting.TestLibrary;

/// <summary>A running total, exported to the hosting Python process.</summary>
[PyExport]
public sealed class Calculator(double start = 0)
{
    /// <summary>The current total.</summary>
    public double Total { get; set; } = start;

    public int Operations { get; private set; }

    /// <summary>Adds <paramref name="value"/> to the total.</summary>
    public double Add(double value)
    {
        Operations++;
        return Total += value;
    }

    public double Divide(double divisor) =>
        divisor == 0 ? throw new DivideByZeroException("cannot divide the total by zero") : Total /= divisor;

    public async Task<double> AddSlowlyAsync(double value, int delayMilliseconds, CancellationToken cancellationToken = default)
    {
        await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
        return Add(value);
    }

    public Calculator Fork() => new(Total);

    public static double Sum(IReadOnlyList<Calculator> calculators) => calculators.Sum(c => c.Total);

    public static string Version() => typeof(Calculator).Assembly.GetName().Version?.ToString() ?? "?";

    /// <summary>Captures the total, to be restored later.</summary>
    public Snapshot Save() => new(Total, Operations);

    public void Restore(Snapshot snapshot) => (Total, Operations) = (snapshot.Total, snapshot.Operations);

    public override string ToString() => $"Calculator(total={Total})";
}

/// <summary>Not exported: reaches Python as an opaque handle.</summary>
public sealed record Snapshot(double Total, int Operations);
