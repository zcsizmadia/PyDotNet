using PyDotNet.DataFrames.Tests.Infrastructure;
using PyDotNet.Runtime;

namespace PyDotNet.DataFrames.Tests;

/// <summary>
/// <see cref="ArrowExport"/> of nullable and temporal columns (#202), checked by reading the
/// values back in Python.
/// </summary>
public sealed class ArrowExportNullableTests
{
    // Builds a Polars frame from the exported stream in __main__, under a name of its own:
    // tests run in parallel and share __main__. Expressions then refer to it as _frame.
    private static Func<string, string> ToPolars(PyInterpreter interp, PyDotNet.Types.PyObject exported)
    {
        var name = $"_aen_{Guid.NewGuid():N}";
        using var main = interp.ImportModule("__main__");
        main.SetAttr(name + "_stream", exported);
        interp.Execute($"{name} = __import__('polars').DataFrame({name}_stream)");
        return expression =>
        {
            using var result = interp.Evaluate(expression.Replace("_frame", name, StringComparison.Ordinal));
            return result.As<string>();
        };
    }

    [Test]
    public async Task NullableColumns_ExportNulls_ToPolars()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var exported = ArrowExport.FromColumns(new Dictionary<string, Array>
        {
            ["i"] = new int?[] { 1, null, 3 },
            ["l"] = new long?[] { null, 2, null },
            ["d"] = new double?[] { 1.5, null, double.NaN },
            ["b"] = new bool?[] { true, null, false },
            ["s"] = new string?[] { "x", null, "" },
            ["plain"] = new long[] { 7, 8, 9 },
        });
        var python = ToPolars(interp, exported);

        await Assert.That(python("str(_frame['i'].to_list())")).IsEqualTo("[1, None, 3]");
        await Assert.That(python("str(_frame['l'].to_list())")).IsEqualTo("[None, 2, None]");
        await Assert.That(python("str(_frame['d'].to_list())")).IsEqualTo("[1.5, None, nan]");
        await Assert.That(python("str(_frame['b'].to_list())")).IsEqualTo("[True, None, False]");
        await Assert.That(python("str(_frame['s'].to_list())")).IsEqualTo("['x', None, '']");
        await Assert.That(python("str(_frame.null_count().row(0))")).IsEqualTo("(1, 2, 1, 1, 1, 0)");
    }

    [Test]
    public async Task TemporalColumns_ExportAsArrowTemporalTypes_ToPolars()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        var instant = new DateTime(2024, 2, 29, 13, 14, 15, 123, 456, DateTimeKind.Utc).AddTicks(7);
        using var exported = ArrowExport.FromColumns(new Dictionary<string, Array>
        {
            ["utc"] = new[] { instant, DateTime.UnixEpoch.AddTicks(-5) },
            ["wall"] = new DateTime?[] { new DateTime(2024, 1, 2, 3, 4, 5), null },
            ["offset"] = new[] { new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), DateTimeOffset.UnixEpoch },
            ["date"] = new DateOnly?[] { new DateOnly(2024, 2, 29), null },
            ["time"] = new[] { new TimeOnly(13, 14, 15, 123, 456), TimeOnly.MinValue },
            ["span"] = new TimeSpan?[] { TimeSpan.FromHours(1) + TimeSpan.FromTicks(15), TimeSpan.FromTicks(-5) },
        });
        var python = ToPolars(interp, exported);

        await Assert.That(python("str(_frame.schema['utc'])")).IsEqualTo("Datetime(time_unit='us', time_zone='UTC')");
        await Assert.That(python("str(_frame.schema['wall'])")).IsEqualTo("Datetime(time_unit='us', time_zone=None)");
        await Assert.That(python("_frame['utc'][0].isoformat()")).IsEqualTo("2024-02-29T13:14:15.123456+00:00");
        await Assert.That(python("_frame['utc'][1].isoformat()")).IsEqualTo("1969-12-31T23:59:59.999999+00:00");
        await Assert.That(python("str(_frame['wall'].to_list())")).IsEqualTo("[datetime.datetime(2024, 1, 2, 3, 4, 5), None]");
        await Assert.That(python("_frame['offset'][0].isoformat()")).IsEqualTo("2024-01-02T01:04:05+00:00");
        await Assert.That(python("str(_frame['date'].to_list())")).IsEqualTo("[datetime.date(2024, 2, 29), None]");
        await Assert.That(python("_frame['time'][0].isoformat()")).IsEqualTo("13:14:15.123456");
        await Assert.That(python("str(_frame['span'].to_list())"))
            .IsEqualTo("[datetime.timedelta(seconds=3600, microseconds=1), datetime.timedelta(days=-1, seconds=86399, microseconds=999999)]");
    }

    [Test]
    public async Task ArrowTypes_AreTheExpectedOnes_InPyArrow()
    {
        await PythonEnvironment.SkipIfPyArrowUnavailableAsync();
        using var interp = PyRuntime.CreateInterpreter();
        using var pa = PyArrowModule.Import(interp);
        using var exported = ArrowExport.FromColumns(new Dictionary<string, Array>
        {
            ["n"] = new short?[] { 1, null },
            ["mixed"] = new[] { DateTime.UtcNow, DateTime.Now },
            ["d"] = new[] { new DateOnly(2024, 1, 1), new DateOnly(1969, 12, 31) },
            ["t"] = new TimeOnly?[] { null, new TimeOnly(1, 2) },
            ["dur"] = new[] { TimeSpan.Zero, TimeSpan.FromDays(1) },
        });
        using var table = pa.FromArrowStream(exported);

        await Assert.That(string.Join(",", table.ColumnTypes))
            .IsEqualTo("int16,timestamp[us],date32[day],time64[us],duration[us]");
    }

    [Test]
    public async Task UnsupportedType_IsRejected_BeforeExporting()
    {
        await PythonEnvironment.SkipIfPolarsUnavailableAsync();
        await Assert.That(() => ArrowExport.FromColumns(new Dictionary<string, Array> { ["m"] = new decimal?[] { 1m } }))
            .Throws<ArgumentException>();
    }
}
