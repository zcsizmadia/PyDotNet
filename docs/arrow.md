# PyDotNet.Arrow

Apache Arrow for [PyDotNet](https://github.com/zcsizmadia/PyDotNet) exports. C# methods exported to Python take and return [Apache.Arrow](https://www.nuget.org/packages/Apache.Arrow) record batches and streams, exchanged with pyarrow, Polars and pandas without copying.

## Installation

```bash
dotnet add package PyDotNet.Arrow
```

Reference it from the assembly that exports to Python. PyDotNet's source generator notices it, and exchanges these types as Arrow data:

| .NET | From Python | To Python |
|---|---|---|
| `RecordBatch` | a `pyarrow.RecordBatch`, or any Arrow stream of exactly one batch | `pydotnet.ArrowStream` |
| `IArrowArrayStream` | a pyarrow `Table` or `RecordBatchReader`, a Polars `DataFrame`, a pandas `DataFrame` (2.2 and later): anything with `__arrow_c_stream__` | `pydotnet.ArrowStream` |

Python needs no extra package to call these methods. Reading the results needs an Arrow library, such as pyarrow or Polars.

## Example

```csharp
using Apache.Arrow;
using PyDotNet.Exports;

[PyExport]
public static class Prices
{
    public static double Average(RecordBatch batch)
    {
        var close = (DoubleArray)batch.Column("close");
        ...
    }

    public static RecordBatch Returns(RecordBatch batch) { ... }
}
```

```python
import pyarrow as pa
import pydotnet

prices = pydotnet.load("bin/Release/net11.0/Prices.dll").Prices
batch = pa.record_batch({"close": [101.0, 102.5, 99.8]})

prices.average(batch)                   # reads pyarrow's buffers in place
table = pa.table(prices.returns(batch)) # or pl.from_arrow(...)
```

Without this package, PyDotNet reports warning PYX013 for every exported member that uses these types. They still cross, as opaque `pydotnet.Handle`s.

See [Exporting C# classes to Python](exports.md#arrow-tables) for the full rules: lifetime, results, and what is refused.

## Embedding: `PyArrowBridge`

.NET code that embeds Python can use the same exchange directly, without exporting a method. `PyArrowBridge` reads any Python object with `__arrow_c_stream__` as Apache.Arrow data, and hands Apache.Arrow data to any Python Arrow consumer, without copying either way:

| Call | Does |
|---|---|
| `ImportStream(PyObject)` | Reads a pyarrow `Table` or `RecordBatchReader`, a Polars or pandas `DataFrame` as an `IArrowArrayStream`. The caller owns it. |
| `ImportRecordBatch(PyObject)` | Reads a `pyarrow.RecordBatch`, or a stream of exactly one batch, as a `RecordBatch`. The caller owns it. |
| `Export(IArrowArrayStream)`, `Export(RecordBatch)` | Wraps the data as a `pydotnet.ArrowStream`, which owns it from then on. Read it once, with `pyarrow.table(s)`, `polars.DataFrame(s)` or PyDotNet.DataFrames' `PolarsModule.FromArrow`. |

With PyDotNet.DataFrames, `DataFrame.AsPyObject()` hands a frame over. This gives Apache.Arrow's full type system (nulls, dates, dictionaries, nesting), and `Microsoft.Data.Analysis` through `DataFrame.FromArrowRecordBatch`:

```csharp
using var interp = PyRuntime.CreateInterpreter();
using var pl = PolarsModule.Import(interp);
using var df = pl.ReadParquet("trades.parquet");

using (var stream = PyArrowBridge.ImportStream(df.AsPyObject()))
{
    while (await stream.ReadNextRecordBatchAsync() is { } batch)
    {
        using (batch) { /* views Polars' buffers */ }
    }
}

RecordBatch summary = Summarize();                     // built with Apache.Arrow
using var exported = PyArrowBridge.Export(summary);    // Python owns summary now
using var back = pl.FromArrow(exported);
```

The imported data views Python's buffers, which stay alive until it's disposed.
