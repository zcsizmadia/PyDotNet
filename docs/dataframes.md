# PyDotNet.DataFrames

A typed DataFrame plugin for [PyDotNet](https://github.com/zcsizmadia/PyDotNet) — idiomatic .NET access to Pandas and Polars DataFrames with zero-copy Arrow column reads.

## Installation

```bash
dotnet add package PyDotNet.DataFrames
```

Pandas and/or Polars must be installed in the active Python environment:

```bash
pip install pandas polars pyarrow
```

## Quick start

```csharp
using PyDotNet.DataFrames;
using PyDotNet.Runtime;

PyRuntime.Initialize(new PyRuntimeOptions { ReleaseGilAfterInit = true });

using var interp = PyRuntime.CreateInterpreter();
using var pd     = PandasModule.Import(interp);

// Create a DataFrame from C# arrays
using var df = pd.FromColumns(new Dictionary<string, Array>
{
    ["product"]  = new string[] { "Apple", "Banana", "Cherry" },
    ["quantity"] = new long[]   { 120L, 85L, 200L },
    ["price"]    = new double[] { 1.20, 0.50, 3.00 },
});

Console.WriteLine($"Rows: {df.RowCount}"); // 3

// Inspect
using var top2 = df.Head(2);                // first 2 rows
using var sorted = df.Sort("price");        // ascending by price
using var cheap  = df.Filter("product", "Banana");

// Column statistics
using var prices = df["price"];
Console.WriteLine($"Mean price: {prices.Mean():F2}");

// Group-by
using var grouped = df.GroupBySum("product", "quantity");

// Export
df.ToCsv("/tmp/products.csv");

// Read a column as managed array
using var qty = df["quantity"];
long total = qty.ToArray<long>().Sum();

// Zero-copy Arrow read
using var reader = df.ToArrowBatches();
foreach (var batch in reader)
{
    ReadOnlySpan<double> p = batch.GetColumn<double>("price");
    // p points directly into Python-owned Arrow buffer — no copy
}

PyRuntime.Shutdown();
```

## API reference

### `PandasModule`

| Member | Description |
|---|---|
| `PandasModule.Import(interp)` | Imports `pandas` and returns a new instance. |
| `FromColumns(dict)` | Creates a DataFrame from `Dictionary<string, Array>`. |
| `ReadCsv(path)` | Calls `pandas.read_csv(path)`. |
| `ReadParquet(path)` | Calls `pandas.read_parquet(path)`. |
| `ReadJson(path)` | Calls `pandas.read_json(path)`. |
| `ReadCsv(path, CsvReadOptions)` | `read_csv` with [options](#csv-options). |
| `ReadNdjson(path)` | JSON Lines (`read_json(lines=True)`). |
| `ReadIpc(path)` | An Arrow IPC / Feather file (`read_feather`). Needs `pyarrow`. |
| `FromArrow(PyObject)` | A frame from Arrow data: an `ArrowExport` stream, a `pyarrow.Table`, or anything with `__arrow_c_stream__`. Needs `pyarrow`. |
| `Concat(params DataFrame[])` | Stacks frames vertically with a fresh index (`pd.concat(..., ignore_index=True)`); columns matched by name. |
| `Module` | The underlying `pandas` module `PyObject`. |

### `PolarsModule`

| Member | Description |
|---|---|
| `PolarsModule.Import(interp)` | Imports `polars` and returns a new instance. |
| `FromColumns(dict)` | Creates a DataFrame from `Dictionary<string, Array>`. |
| `ReadCsv(path)` | Calls `polars.read_csv(path)`. |
| `ReadParquet(path)` | Calls `polars.read_parquet(path)`. |
| `ReadJson(path)` | Calls `polars.read_json(path)`. |
| `ReadCsv(path, CsvReadOptions)` | `read_csv` with [options](#csv-options). |
| `ReadNdjson(path)` | JSON Lines (`read_ndjson`). |
| `ReadIpc(path)` | An Arrow IPC / Feather file (`read_ipc`). |
| `FromArrow(PyObject)` | A frame from Arrow data: an `ArrowExport` stream, a `pyarrow.Table` or `RecordBatch`, or anything with `__arrow_c_stream__`. |
| `Concat(params DataFrame[])` | Stacks frames vertically (`pl.concat(..., how="vertical")`); same columns, order and types. |
| `ScanParquet(path)` / `ScanCsv(path)` / `ScanNdjson(path)` | Start a [lazy query](#lazy-queries-polars) over a file or glob. |
| `Sql(query, tables)` | A lazy SQL query over `DataFrame`s or `LazyFrame`s registered by name (`pl.SQLContext`). |
| `Module` | The underlying `polars` module `PyObject`. |

### `DataFrame`

| Member | Description |
|---|---|
| `Columns` | `IReadOnlyList<string>` of column names. |
| `RowCount` | Number of rows (reads `shape[0]`). |
| `SupportsArrow` | `true` when `__arrow_c_stream__` is available. |
| `this[columnName]` | Returns a `Series` for the named column. |
| `Select(params string[])` | Returns a new `DataFrame` with only the specified columns. |
| `Head(int n = 5)` | Returns the first `n` rows. |
| `Tail(int n = 5)` | Returns the last `n` rows. |
| `Sort(string column, bool descending = false)` | Returns a new `DataFrame` sorted by `column`. |
| `Sort(params DataFrameSortKey[] keys)` | Sorts by several columns, each with its own direction. |
| `Filter(string column, object value)` | Returns rows where `column == value`. |
| `Filter(Series mask)` | Returns rows where a boolean `Series` is true. |
| `Query(string predicate)` | Returns rows matching a predicate expression. |
| `Drop(params string[] columns)` | Returns a new `DataFrame` without the specified columns. |
| `Rename(string oldName, string newName)` | Returns a new `DataFrame` with one column renamed. |
| `FillNull(double value)` | Replaces all nulls / NaNs with `value`. |
| `FillNull(string value)` | Replaces nulls in string columns only, on both backends. |
| `Rename(IReadOnlyDictionary<string, string>)` | Renames several columns at once. |
| `DropNulls(params string[] subset)` | Drops rows with a null in `subset`, or in any column. pandas also drops `NaN`; Polars doesn't, as `NaN` isn't null there. |
| `Unique(params string[] subset)` | Keeps the first of each duplicate row, compared on `subset` or all columns, in order. |
| `Pivot(index, on, values, aggregate = "first")` | Long to wide: a column per value of `on`. See [Reshaping](#reshaping). |
| `Melt(idColumns, valueColumns?, variableName, valueName)` | Wide to long (`melt` / `unpivot`). |
| `WithColumn(name, Series)` | Adds a column, or replaces one, matching rows by position. |
| `Join(DataFrame other, string on, string how = "inner")` | Joins two DataFrames on a key column, with the backend's own spelling of `how`. |
| `Join(DataFrame other, string on, DataFrameJoinType how)` | The same, with the join type named rather than spelled. |
| `CrossJoin(DataFrame other)` | Every combination of rows from both frames. |
| `Describe()` | Returns descriptive statistics (count, mean, std, min, max, percentiles). |
| `GroupBy(params string[] keys)` | Returns a `DataFrameGroupBy` over one or more key columns. |
| `GroupBySum(string groupCol, string valueCol)` | Group-by aggregate: sum of `valueCol` per `groupCol`. |
| `GroupByMean(string groupCol, string valueCol)` | Group-by aggregate: mean of `valueCol` per `groupCol`. |
| `ToCsv(string path)` | Writes the DataFrame to a CSV file. |
| `ToParquet(string path)` | Writes the DataFrame to a Parquet file. |
| `ToJson(string path)` | Writes the DataFrame as a JSON array of row objects. |
| `ToArrowBatches()` | Returns an `ArrowBatchReader` over the Arrow C stream. |
| `ToRecords<T>()` | Reads every row into a `T`, through the Arrow batches. See [Typed rows](#typed-rows). |
| `DataFrame.FromPyObject(obj)` | Wraps an existing `PyObject` as a `DataFrame`. |
| `DataFrame.IsDataFrame(obj)` | Heuristic check for `columns` + `shape` attributes. |

### `PyArrowModule` / `PyArrowTable`

| Member | Description |
|---|---|
| `PyArrowModule.Import(interp)` | Imports `pyarrow`. |
| `pa.FromColumns(dict)` | Builds a table from named .NET arrays. |
| `pa.FromDataFrame(frame)` | Converts a pandas or polars frame to a table. |
| `pa.FromArrowStream(source)` | Builds a table from anything exposing `__arrow_c_stream__`. |
| `ArrowExport.FromColumns(dict)` | Exports .NET arrays to Python over the Arrow C stream. |
| `pa.ReadParquet(path)` / `ReadIpc(path)` | Reads Parquet or Arrow IPC into a table. |
| `table.RowCount` / `ColumnCount` / `ColumnNames` | Shape and schema. |
| `table.ColumnTypes` | Arrow type names as pyarrow spells them (`int64`, `timestamp[us]`). |
| `table.ByteSize` | What the buffers occupy (`Table.nbytes`). |
| `table.ToArrowBatches()` | Zero-copy `ArrowBatchReader` over the C stream. |
| `table.ToPandas()` / `ToPolars(interp)` | Converts to either frame library. |
| `table.WriteParquet(interp, path)` / `WriteIpc(interp, path)` | Write paths. |
| `PyArrowTable.IsTable(obj)` | Heuristic check for a `pyarrow.Table`. |

### `Series`

| Member | Description |
|---|---|
| `Length` | Number of elements. |
| `Mean()` | Mean of the series values as `double`. |
| `Sum()` | Sum of the series values as `double`. |
| `Min()` | Minimum value as `double`. |
| `Max()` | Maximum value as `double`. |
| `Std()` | Standard deviation as `double`. |
| `Unique()` | Returns a new `Series` with deduplicated values. |
| `Eq` / `Ne` / `Gt` / `Ge` / `Lt` / `Le` | Compare every element with a value, returning a boolean `Series` for `DataFrame.Filter`. |
| `ToArray<T>()` | Copies numeric column data via `to_numpy()` + buffer protocol. |
| `ToStringArray()` | Copies string column data via `to_list()`. |

### `ArrowBatchReader`

Implements `IEnumerable<RecordBatch>` and `IDisposable`. Iterates Arrow record batches exported from the DataFrame via `__arrow_c_stream__()`.

| Member | Description |
|---|---|
| `Schema` | `IReadOnlyList<ColumnInfo>` describing each column. |

### `RecordBatch`

Disposed automatically when the enclosing `foreach` loop advances or completes.

| Member | Description |
|---|---|
| `RowCount` | Rows in this batch. |
| `Schema` | `IReadOnlyList<ColumnInfo>` describing each column. |
| `GetColumn<T>(name)` | Zero-copy `ReadOnlySpan<T>` over the raw data buffer. `T` must match the column's type (see the table below), or it throws. |
| `GetStringColumn(name)` | Copies a `String`, `LargeString` or `StringView` column into `string[]`. Nulls come back as `""`. |
| `GetNullableStringColumn(name)` | The same as `string?[]`, keeping nulls apart from empty strings. |
| `GetNullCount(name)` | The number of nulls in a column. |
| `GetValidity(name)` | `bool[]`, `false` where an entry is null; for any column type. |
| `GetNullableColumn<T>(name)` | Copies a fixed-width column as `T?[]`, such as `long?[]` or `double?[]`, with `null` for nulls. With `bool`, reads a boolean column as `bool?[]`. |
| `GetBooleanColumn(name)` | Unpacks a bit-packed `Bool` column into `bool[]`; nulls read as `false`. |
| `GetDateTimeColumn(name)` | A `Timestamp` column as `DateTime[]`: `Utc` when the column has a time zone, `Unspecified` (wall-clock) when not. |
| `GetDateColumn(name)` | A `Date` column (date32 or date64) as `DateOnly[]`. |
| `GetTimeColumn(name)` | A `Time` column (time of day) as `TimeOnly[]`. |
| `GetDurationColumn(name)` | A `Duration` column as `TimeSpan[]`. |
| `GetDictionaryValues(name)` | The distinct values of a string `Dictionary` column (a categorical), in code order. |

The four temporal readers return `default` for a null entry. `GetNullableColumn<T>` with
`DateTime`, `DateOnly`, `TimeOnly` or `TimeSpan` keeps it null. Nanosecond values round down
to .NET's 100 ns tick, and a timestamp outside `DateTime`'s years 1 to 9999 throws.

A categorical column (a Polars `Categorical` or `Enum`, a pandas `category`) arrives
dictionary-encoded: each row holds an integer code into a set of distinct values.
`GetStringColumn` and `GetNullableStringColumn` decode it to the row values,
`GetDictionaryValues` returns the distinct values, and `GetColumn<T>` reads the codes
themselves, zero-copy, as their integer type (`uint` for a Polars categorical).

`GetColumn<T>` is zero-copy and ignores nulls: their slots hold unspecified values. Use
`GetValidity` beside it, or `GetNullableColumn<T>`, which copies, when a column can hold nulls.

```csharp
foreach (var batch in reader)
{
    long?[] quantities = batch.GetNullableColumn<long>("quantity");
    bool?[] shipped = batch.GetNullableColumn<bool>("shipped");
    string?[] notes = batch.GetNullableStringColumn("notes");
}
```

### `ColumnInfo`

```csharp
public readonly struct ColumnInfo
{
    public string     Name     { get; }
    public ColumnDType DType    { get; }
    public int        Index    { get; }
    public string?    TimeZone { get; }   // a Timestamp column's zone, such as "UTC"; else null
    public ColumnDType? ValueType { get; } // a Dictionary column's value type; else null
}
```

### `ColumnDType`

Arrow format codes mapped to .NET names:

| Value | Arrow format | .NET type |
|---|---|---|
| `Int8` | `"c"` | `sbyte` |
| `Int16` | `"s"` | `short` |
| `Int32` | `"i"` | `int` |
| `Int64` | `"l"` | `long` |
| `UInt8` | `"C"` | `byte` |
| `UInt16` | `"S"` | `ushort` |
| `UInt32` | `"I"` | `uint` |
| `UInt64` | `"L"` | `ulong` |
| `Float32` | `"f"` | `float` |
| `Float64` | `"g"` | `double` |
| `Bool` | `"b"` | packed bits |
| `String` | `"u"` | UTF-8 (int32 offsets) |
| `LargeString` | `"U"` | UTF-8 (int64 offsets) |
| `StringView` | `"vu"` | UTF-8 in the view layout, which Polars uses for strings |
| `Binary` / `LargeBinary` | `"z"` / `"Z"` | bytes (no reader yet) |
| `BinaryView` | `"vz"` | bytes in the view layout (no reader yet) |
| `Date` | `"tdD"`, `"tdm"` | `DateOnly`, via `GetDateColumn` |
| `Timestamp` | `"tss:"`…`"tsn:"`, plus an optional time zone | `DateTime`, via `GetDateTimeColumn` |
| `Time` | `"tts"`, `"ttm"`, `"ttu"`, `"ttn"` | `TimeOnly`, via `GetTimeColumn` |
| `Duration` | `"tDs"`…`"tDn"` | `TimeSpan`, via `GetDurationColumn` |
| `Dictionary` | an integer format, plus a dictionary schema | categorical; strings via `GetStringColumn`, codes via `GetColumn<T>` |
| `Unknown` | anything else | — |

`GetColumn<T>` reads the numeric types above, float16 (which reports `Unknown`) as `Half`, and
the temporal types as their storage, without converting: date32 and time32 as `int`, and
date64, time64, timestamp and duration as `long` (days, or units since the epoch or midnight). It throws for `Bool`, which is
bit-packed, and for the string, binary and nested types, which have no span form.

## Transformations

Row selection, grouping, joining and ordering are backend-neutral: the same call means the
same thing whether the frame came from pandas or polars, which is more work than it sounds
because the two libraries disagree about more than spelling.

### Selecting rows

```csharp
using var large = sales.Query("amount > 150 and region == 'EU'");
```

pandas evaluates this with `DataFrame.query`; polars evaluates it as a SQL `WHERE` clause.
The two dialects agree on ordinary predicates — comparisons, `and`, `or`, quoted string
literals — which is the range the method is for. Beyond that they diverge: pandas accepts
Python expressions and `@variable` references, polars accepts SQL functions.

For a predicate that must be portable in every detail, build a mask instead. The comparison
methods on `Series` are named identically in both libraries, so there is no divergence to
be exposed to:

```csharp
using var amounts = sales["amount"];
using var mask = amounts.Gt(150.0);
using var large = sales.Filter(mask);
```

### Grouping and aggregating

```csharp
using var summary = sales
    .GroupBy("region", "quarter")
    .Agg(
        DataFrameAggregation.Sum("revenue", "total"),
        DataFrameAggregation.Mean("margin"),
        DataFrameAggregation.DistinctCount("rep", "reps"));
```

The result has the key columns first, then one column per aggregation in the order given.
Aggregations without an alias are named `{column}_{function}` — `margin_mean` above.

That naming is deliberate rather than inherited. Left to themselves, pandas returns the
keys as an *index* and polars returns them as *columns*, they name aggregated columns
differently, and polars does not promise a row order at all. A caller would have to know
which library it had. `GroupBy` pins all three.

`DistinctCount` is the one aggregate whose method name genuinely differs — `nunique` in
pandas, `n_unique` in polars.

### Joining

```csharp
using var enriched = sales.Join(regions, "region", DataFrameJoinType.FullOuter);
```

Naming the join type rather than passing a string is what makes this portable: a full outer
join is `outer` in pandas and `full` in polars, and polars deprecated the pandas spelling.

`Semi` and `Anti` are polars-only. On a pandas frame they raise `NotSupportedException`
naming the alternative, rather than producing a wrong answer or an opaque Python error.
`CrossJoin` is a separate method because a cross join has no key column and both backends
reject one being supplied.

### Reshaping

`Pivot` spreads one column's values into new columns, and `Melt` folds columns back into rows:

```csharp
// region | quarter | amount     →     region | q1 | q2
using var wide = sales.Pivot("region", "quarter", "amount", aggregate: "sum");
using var tall = wide.Melt(["region"], variableName: "quarter", valueName: "amount");
```

The backends' own pivots differ, so `Pivot` pins down the result:
- **Aggregate:** stated explicitly, `first` by default. Use `first`, `last`, `sum`, `mean`, `median`, `min`, `max` or `count`. pandas `pivot_table` would take the mean, and Polars `pivot` refuses duplicate index/column pairs without an aggregate.
- **Rows and columns:** a flat frame with `index` first, then the new columns. They are named by their value as text, so a year column gives `"2024"`, `"2025"`, and they are sorted. Rows are sorted by `index`.
- **Missing combinations:** null, and pandas keeps all-null columns too (`dropna=False`), as Polars does.

### Ordering

```csharp
using var ranked = sales.Sort(
    new DataFrameSortKey("region"),
    new DataFrameSortKey("revenue", Descending: true));
```

Direction is per column, which a single flag cannot express. pandas asks which columns
*ascend* and polars asks which *descend* — same information, opposite polarity, inverted
here so the caller writes it once.

### Writing

`ToCsv`, `ToParquet` and `ToJson` mirror the read paths. `ToJson` writes an array of row
objects on both backends: pandas defaults `to_json` to a column-oriented layout and polars
writes rows, so the orientation is stated explicitly and the output is readable by something
that does not know which library wrote it.

`WriteNdjson` writes JSON Lines, one object per row, and `WriteIpc` writes an Arrow IPC
(Feather v2) file. Either backend reads both back, whichever one wrote them. pandas'
`to_feather` refuses any index but the default, so `WriteIpc` drops the index first: a
filtered pandas frame saves without error, and the index is not saved.

### CSV options

`CsvReadOptions` means the same on both backends:

| Option | Polars | pandas |
|---|---|---|
| `Separator` | `separator` | `sep` |
| `HasHeader` | `has_header` | `header=None` when `false` |
| `Columns` | `columns` | `usecols` |
| `RowLimit` | `n_rows` | `nrows` |
| `ColumnTypes` | `schema_overrides` | `dtype` |

- **Column types** use portable names: `int8`…`int64`, `uint8`…`uint64`, `float32`,
  `float64`, `string` and `bool`. An unknown name throws `ArgumentException` before anything
  is read.
- **Without a header,** both backends name the columns `column_1`, `column_2`, and so on.
  pandas would otherwise use 0, 1, …. `Columns` and `ColumnTypes` pick columns by name, so
  they need a header.

```csharp
using var orders = pl.ReadCsv("orders.csv", new CsvReadOptions
{
    Separator = ';',
    Columns = ["id", "amount"],
    ColumnTypes = new Dictionary<string, string> { ["amount"] = "float64" },
});
```

## Typed rows

`ToRecords<T>()` reads a frame into a `List<T>`, matching columns to constructor parameters
and properties by name:

```csharp
public sealed record Person(long Id, string? FirstName, double? Score);

using var df = pl.ReadCsv("people.csv");          // id, first_name, score, ...
List<Person> people = df.ToRecords<Person>();
```

- **Which members.** The public constructor with the most parameters that all match a column
  is called; a struct with none uses its default constructor. Then each settable or `init`
  property that matches a column, and wasn't a constructor parameter, is set. Columns that
  match nothing are ignored, and so are properties that match no column.
- **Matching names.** A member matches the column of the same name, or failing that the one
  column whose name is the same ignoring case and underscores: `first_name` fills `FirstName`.
  Two columns matching one member is an error.
- **Nulls.** A null reads as `null` into a nullable member (`int?`, `DateTime?`, `string`), and
  throws, naming the row, for a non-nullable value type.
- **Conversions.** The column's type must suit the member's, and a mismatch is reported before
  any data is read:

| Column | Member |
|---|---|
| any integer | any numeric type, checked: a value that doesn't fit throws `OverflowException`; or an enum |
| float32, float64 | `float`, `double`, `decimal` (not an integer type, which would truncate) |
| bool | `bool` |
| string, categorical | `string`, or an enum by name, ignoring case |
| timestamp | `DateTime`; `DateTimeOffset` when the column has a time zone |
| date | `DateOnly`, `DateTime` |
| time | `TimeOnly`, `TimeSpan` |
| duration | `TimeSpan` |

The columns are read a batch at a time through the typed `RecordBatch` readers, without
boxing. Building each object uses reflection, annotated so it stays trim-safe, and boxes the
values on their way into the constructor and setters.

### Generated materializers

Mark the type `[DataFrameRecord]` and the PyDotNet source generator, which comes with the
PyDotNet package, emits code that reads each column into an array of the member's type and
calls the constructor and setters directly: no reflection, and no boxing.

```csharp
[DataFrameRecord]
public sealed record Person(long Id, string? FirstName, double? Score);

List<Person> people = df.ToRecords<Person>();   // same call, generated code
```

The rules above apply unchanged. The generated code describes the type's public constructors
and properties, and the constructor and columns are still chosen at run time against the
frame's schema, so both paths read the same columns into the same members and fail with the
same errors. `init` and `required` properties work, set as they are through reflection.

The type can't be generic, abstract or nested in a private type; marking one of those is build
error `PYR001`. `DataFrameRecords.IsRegistered<T>()` tells whether a type has a generated
materializer.

## Lazy queries (Polars)

A `LazyFrame` records steps without running them. `Collect` hands the whole plan to Polars,
which optimizes it (filters and column selection are pushed down into the file scan, so a
Parquet scan reads only the row groups and columns it needs) and runs it in Rust without
holding the GIL.

```csharp
using var pl = PolarsModule.Import(interp);

using var scan    = pl.ScanParquet("sales/*.parquet");
using var eu      = scan.Filter("region = 'EU' AND amount > 100");
using var gross   = eu.WithColumn("gross", "amount * 1.2");
using var byMonth = gross.GroupByAgg(["month"], DataFrameAggregation.Sum("gross", "total"));
using var sorted  = byMonth.Sort(new DataFrameSortKey("month"));
using var result  = await sorted.CollectAsync();
```

Predicates and computed columns are Polars SQL expressions (`pl.sql_expr`); one Polars
can't parse throws `ArgumentException`. Each step returns a new `LazyFrame` that the caller
disposes; disposing one doesn't affect the frames built from it.

| Member | Polars | Description |
|---|---|---|
| `DataFrame.Lazy()` | `df.lazy()` | Start from an eager Polars frame; a pandas frame throws `NotSupportedException`. |
| `Select(columns)` | `select` | Keep these columns, in this order. |
| `Filter(predicate)` | `filter(pl.sql_expr(...))` | Keep matching rows. |
| `WithColumn(name, expression)` | `with_columns(pl.sql_expr(...).alias(name))` | Add or replace a computed column. |
| `GroupByAgg(keys, aggregations)` | `group_by(..., maintain_order=True).agg(...)` | Same naming as the eager `GroupBy(...).Agg(...)`. |
| `Join(other, on, how)` | `join` | Join with another `LazyFrame`. |
| `Sort(keys)` / `Limit(n)` | `sort` / `limit` | Order and truncate. |
| `Explain()` | `explain()` | The optimized plan, to check what was pushed down. |
| `Collect(streaming)` | `collect()` | Run the query. `streaming: true` uses Polars' streaming engine (`engine="streaming"`), which processes batches and handles data larger than memory. |
| `CollectAsync(streaming, token)` | `collect()` on the thread pool | The token is checked before the query starts; a running query can't be stopped and finishes in the background. |
| `SinkParquet(path)` / `SinkCsv(path)` | `sink_parquet` / `sink_csv` | Run the query and write the result without collecting it in memory. |
| `AsPyObject()` | | The underlying `polars.LazyFrame`; don't dispose it. |

SQL over several frames:

```csharp
using var query = pl.Sql(
    "SELECT s.region, SUM(s.amount) AS total FROM sales s GROUP BY s.region",
    new Dictionary<string, LazyFrame> { ["sales"] = scan });
using var totals = query.Collect();
```

## Arrow tables

`pyarrow.Table` is the type Arrow-shaped Python code passes around, and the one pandas and
polars both convert through. `PyArrowTable` gives .NET somewhere to stand that is neither
frame library — useful when the data is columnar but the workflow is not a DataFrame
workflow.

```csharp
using var pa = PyArrowModule.Import(interp);
using var table = pa.ReadParquet("events.parquet");

Console.WriteLine($"{table.RowCount} rows, {table.ByteSize / 1024} KiB");

foreach (var batch in table.ToArrowBatches())
{
    var ids = batch.GetColumn<long>("id");     // no copy
    batch.Dispose();
}
```

It is also the neutral ground between the two frame libraries:

```csharp
using var fromPandas = pa.FromDataFrame(pandasFrame);
using var asPolars = fromPandas.ToPolars(interp);
```

`FromDataFrame` goes through the Arrow C stream protocol where the frame exposes it —
pandas 3.0 and polars both do — so the column buffers are shared rather than copied.
`ToPolars` is likewise a view over the same buffers, because polars shares Arrow's memory
model; `ToPandas` materialises pandas' own representation for anything that is not already
a compatible block.

`ColumnTypes` reports what the table declares, in pyarrow's spelling. That is deliberately
richer than `ColumnDType`, which covers only the subset the zero-copy reader can hand back
as a typed span.

### Handing .NET data to Python

The other direction. `ArrowExport.FromColumns` produces an object implementing
`__arrow_c_stream__`, which pandas, polars and pyarrow all consume:

```csharp
using var exported = ArrowExport.FromColumns(new Dictionary<string, Array>
{
    ["id"] = ids,          // long[]
    ["name"] = names,      // string[]
    ["score"] = scores,    // double[]
});

using var table = pa.FromArrowStream(exported);

// Or straight into a frame (each stream is read once, so export again for a second):
using var frame = pl.FromArrow(ArrowExport.FromColumns(columns));
```

**Numeric columns are handed over, not copied.** The .NET array is pinned and Arrow points
straight at it. Every other column is copied once, when the batch is read, because its .NET
layout isn't Arrow's:

| .NET element type | Arrow type | Why it's copied |
|---|---|---|
| `sbyte` … `ulong`, `float`, `double` | `int8` … `uint64`, `float`, `double` | Not copied: pinned. |
| `bool` | `bool` | Arrow packs one bit per value. |
| `string` | `utf8` | .NET strings are UTF-16 and separately allocated; Arrow wants one UTF-8 block. |
| `int?`, `double?`, `bool?`, … (any of the above, nullable) | the same type, with nulls | A validity bitmap is built, and the values are copied out of `Nullable<T>`. |
| `DateTime` | `timestamp[us]`, or `timestamp[us, UTC]` when every value is `DateTimeKind.Utc` | Ticks become microseconds since 1970. |
| `DateTimeOffset` | `timestamp[us, UTC]` | The same, from the UTC instant. |
| `DateOnly` | `date32` | Days since 1970. |
| `TimeOnly` | `time64[us]` | Microseconds since midnight. |
| `TimeSpan` | `duration[us]` | Microseconds. |

`null` entries, in a nullable column or a `string[]`, become Arrow nulls. The temporal types,
nullable or not, round sub-microsecond ticks down. Every column must be the same length —
Arrow has no representation for a ragged batch, so a mismatch throws rather than producing
something that fails later.

Ownership follows the model `DLPackTensor.Export` already uses: the pins belong to the
exported *array*, and Python's release callback frees them when it is done. That matters
because a consumer may release the stream while still holding the batches it took, so the
data has to outlive the stream. In practice it means the exported data stays valid after
the .NET wrapper is disposed, for exactly as long as Python is still using it.

A stream can be consumed once — the consumer takes ownership and releases it. Asking twice
raises on the Python side rather than releasing the same buffers twice. Export again to
read the data a second time.

## Zero-copy usage notes

- `GetColumn<T>` returns a `ReadOnlySpan<T>` that points directly into Python-owned memory. The span is valid only until the enclosing `RecordBatch` is disposed (i.e., until the `foreach` body exits). **Do not store the span.**
- `GetColumn<T>` covers the values buffer only. Where a column has nulls, their slots hold unspecified values; the validity bitmap is not applied.
- A stream may contain zero-row batches (after a filter, say); the reader returns them and carries on to the end. If the producer fails, iteration throws `InvalidOperationException` with its message.
- The GIL is held during all Python-backed callbacks (schema reads, `GetNext`, `Release`).
- Pandas ≥ 3.0 and Polars expose `__arrow_c_stream__` natively (`SupportsArrow` returns `true`). Pandas 2.x requires `pyarrow` for the protocol to be available.

## Supported frameworks

`net10.0` · `net11.0`
