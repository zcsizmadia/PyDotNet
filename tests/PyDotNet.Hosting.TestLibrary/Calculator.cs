using System.Text;

using PyDotNet.Exports;

[assembly: PyModule("hosting_testlib")]

// A class this library does not own (Phase 2c).
[assembly: PyExport(typeof(StringBuilder))]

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

    /// <summary>Where a buffer's first element is, to show a span reads it in place.</summary>
    public static unsafe long AddressOf(ReadOnlySpan<double> values)
    {
        fixed (double* first = values)
        {
            return (long)first;
        }
    }

    /// <summary>Multiplies every value of a buffer by factor, in place.</summary>
    public static void ScaleInPlace(Span<double> values, double factor)
    {
        foreach (ref var value in values)
        {
            value *= factor;
        }
    }

    /// <summary>Adds every value in a buffer, read in place.</summary>
    public double AddAll(ReadOnlySpan<double> values)
    {
        foreach (var value in values)
        {
            Add(value);
        }

        return Total;
    }

    /// <summary>Memory registers, shared with Python: what it writes there, .NET sees.</summary>
    public Memory<double> Registers() => _registers;

    /// <summary>Adds the registers to the total.</summary>
    public double AddRegisters() => AddAll(_registers);

    private readonly double[] _registers = new double[4];

    /// <summary>A rows-by-columns table of running totals, as a DLPack array.</summary>
    public PyDotNet.Types.DLPackArray Table(int rows, int columns)
    {
        var values = new double[rows * columns];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Total + i;
        }

        return PyDotNet.Types.DLPackArray.Create<double>(values, rows, columns);
    }

    /// <summary>Adds every value of a float64 tensor, read in place; returns its shape.</summary>
    public long[] AddTensor(PyDotNet.Types.DLPackTensor tensor)
    {
        AddAll(tensor.AsSpan<double>());
        return [.. tensor.Shape];
    }

    /// <summary>The total and operation count, as one Arrow row.</summary>
    public Apache.Arrow.RecordBatch Ledger() => new Apache.Arrow.RecordBatch.Builder()
        .Append("total", false, new Apache.Arrow.DoubleArray.Builder().Append(Total).Build())
        .Append("operations", false, new Apache.Arrow.Int32Array.Builder().Append(Operations).Build())
        .Build();

    /// <summary>Adds every value of a float64 column.</summary>
    public double AddColumn(Apache.Arrow.RecordBatch batch, string column)
    {
        var values = (Apache.Arrow.DoubleArray)batch.Column(column);
        return AddAll(values.Values);
    }

    /// <summary>A report of the total, as a builder Python can add to.</summary>
    public StringBuilder Report() => new StringBuilder("total=").Append(Total);

    /// <summary>Captures the total, to be restored later.</summary>
    public Snapshot Save() => new(Total, Operations);

    public void Restore(Snapshot snapshot) => (Total, Operations) = (snapshot.Total, snapshot.Operations);

    public override string ToString() => $"Calculator(total={Total})";
}

/// <summary>Not exported: reaches Python as an opaque handle.</summary>
public sealed record Snapshot(double Total, int Operations);
