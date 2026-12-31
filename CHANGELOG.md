# Changelog

Notable changes to PyDotNet and its plugin packages. All seven packages version together.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the
project follows [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Since v1.2.0
that is checked rather than asserted: every packable project is validated against the
previously published version, and the build fails on an unintended breaking API change.

## [Unreleased]

### Added

- **Exports: class hierarchies.** An exported class's Python class derives from the nearest
  base class the same assembly exports, so `isinstance` and `issubclass` follow .NET, and
  base-class methods dispatch to overrides. Members inherited from bases that aren't exported
  are projected too, when those bases are in the same assembly. Abstract classes can be
  exported (no constructor), and the `.pyi` stub declares the hierarchy.
  ([#266](https://github.com/zcsizmadia/PyDotNet/issues/266))
- **Exports: whole hierarchies and namespaces.** `[PyExport(IncludeDerived = true)]`, or
  `IncludeDerived` on `[assembly: PyExport(typeof(T))]`, exports a class and every class
  derived from it, in this assembly and in referenced ones. `[assembly: PyExport("Ns.*")]`
  exports the public classes in a namespace. Classes that can't be exported are skipped and
  reported as information (PYX015), and each pattern reports what it exported (PYX014).
  ([#266](https://github.com/zcsizmadia/PyDotNet/issues/266))
- **Exports: interfaces.** `[PyExport]` on an interface, or `typeof` an interface on the
  assembly, exports it as a Python class whose methods call through the interface, so
  explicitly implemented members work without a cast and the implementing class needn't be
  exported. Classes derive from the exported interfaces they implement in Python too, and an
  object of a class that isn't exported arrives as a class deriving from its nearest exported
  base and its exported interfaces, so `isinstance` follows .NET.
  ([#266](https://github.com/zcsizmadia/PyDotNet/issues/266))
- **Exports: structs.** A struct is exported like a class and crosses as a copy, so it's
  read-only in Python: properties and fields have no setters. Equality and hashing are the
  struct's own, and a struct that declares a constructor is built with it. `ref struct`
  types are still PYX001.
  ([#266](https://github.com/zcsizmadia/PyDotNet/issues/266))
- **Exports: constrained generics.** An open generic named by `[PyExport]` or `typeof(T<>)`
  is exported once per construction its constraints admit, each type argument an exported
  type that isn't generic itself: `ShapeBag<T> where T : Shape` becomes `ShapeBagOfShape`,
  `ShapeBagOfCircle` and so on. A type parameter without a base class or interface
  constraint, or more than 64 constructions, is an error.
  ([#266](https://github.com/zcsizmadia/PyDotNet/issues/266))

## [2.0.0] — 2026-12-31

### Upgrading from 1.x

The public API is compatible with 1.4.0: package validation finds no removed or changed
member, only the dropped `net8.0` target. What to check:

- **Target framework.** The packages need .NET 10 or later. Applications on .NET 8 or 9
  stay on 1.4.0.
- **Matplotlib figures are no longer in pyplot's registry.** `Figure()` and `Subplots()`
  create `matplotlib.figure.Figure` objects directly, so `plt.gcf()`, `plt.savefig()` and
  other pyplot state don't see them. Use the `Figure` methods instead.
- **A cancelled `CallAsync` / `EvaluateAsync` completes later.** Its task now completes
  once the coroutine's `except CancelledError` and `finally` blocks have run, rather than
  at once. A coroutine that swallows `CancelledError` keeps the task running.
- **`DataFrame.Pivot` on Polars treats nulls as pandas does.** Results change for data
  with null values: nulls are skipped, and a combination with no rows is null rather than
  `0`.
- **Exported methods:** a trailing `CancellationToken` parameter is no longer a Python
  argument (see *Changed*).

### Removed

- **.NET 8.** .NET 8 reached end of support on November 10, 2026. Every package now targets
  `net10.0` and `net11.0`. Applications on .NET 8 or 9 stay on the last release that
  targeted `net8.0`. This is a breaking change, so the next release is **2.0.0**.
  ([#182](https://github.com/zcsizmadia/PyDotNet/issues/182))

### Added

- **Reverse hosting: the `pydotnet-host` wheel.** `pip install pydotnet-host`, then
  `import pydotnet` (the name `pydotnet` on PyPI belongs to an unrelated project). Each release
  publishes it to PyPI through trusted publishing and attaches it to the GitHub release.
  `python/build_wheel.py` builds the `py3-none-any`
  wheel, carrying the loader and PyDotNet's managed files, built for .NET 10 and set to roll
  forward to the newest .NET installed. The loader now finds `hostfxr` itself, for the
  interpreter's own architecture (x64 Python emulated on ARM64 gets the x64 .NET), where the
  `dotnet` host looks (`DOTNET_ROOT`, the registered install location, the default folder,
  with `dotnet` on `PATH` as a fallback), and tries the next installation if one won't load,
  so no native file ships. CI installs the wheel into a venv and runs the
  hosted and export tests against it on every OS.
  ([#105](https://github.com/zcsizmadia/PyDotNet/issues/105))
- **Exports: DLPack tensors.** Exported methods take `DLPackTensor` parameters from any
  DLPack producer (NumPy, PyTorch, JAX) and return `DLPackArray` results that
  `numpy.from_dlpack` or `torch.from_dlpack` reads, without copying in either direction.
  ([#105](https://github.com/zcsizmadia/PyDotNet/issues/105))
- **NativeAOT and trimming.** The packages are marked AOT-compatible (and so trimmable), with no
  trim or AOT warnings. The conversions PyDotNet used to build by reflection (lists, arrays and
  tuples over an element type, the `Task<T>` a callback returns, value-type defaults) are now
  written at build time by a source generator shipped in the PyDotNet package, from the type
  arguments of calls into PyDotNet, the signatures of delegates passed to it, and the
  signatures of `[PyExport]` members.
  `[assembly: PyConversion(typeof(T))]` names types it can't see. Under the JIT, conversions
  it didn't generate are still built on first use; under NativeAOT they throw a
  `NotSupportedException` naming the type. CI publishes and runs a NativeAOT app on Linux,
  Windows and macOS. See [NativeAOT and trimming](docs/native-aot.md).
  ([#107](https://github.com/zcsizmadia/PyDotNet/issues/107))
- **Torch: `TorchBatcher`.** Collects single-example `InferAsync` requests from concurrent callers
  into batches, up to a size or a delay, runs each batch in one forward pass, and hands each
  caller its row. ([#200](https://github.com/zcsizmadia/PyDotNet/issues/200))
- **Arrow: `ArrowExchange` for embedding.** Reads any Python object with `__arrow_c_stream__`
  (pyarrow, Polars, pandas) as an Apache.Arrow `IArrowArrayStream` or `RecordBatch`, and hands
  Apache.Arrow data back to Python, without copying. `DataFrame.AsPyObject()` connects it to
  PyDotNet.DataFrames. ([#203](https://github.com/zcsizmadia/PyDotNet/issues/203))
- **DataFrames: generated `ToRecords<T>()` materializers.** Mark a type `[DataFrameRecord]`
  and the source generator emits code that calls its constructor and setters directly, with
  no reflection and no boxing. Columns match and convert by the same rules as before.
  ([#246](https://github.com/zcsizmadia/PyDotNet/issues/246))
- **Hosting: `PyBackgroundService`.** Runs an `async def` function for the life of the host;
  stopping the host cancels it and waits for its cleanup. Register it with
  `AddPyBackgroundService(module, function)`, or derive from it to pass arguments. ([#212](https://github.com/zcsizmadia/PyDotNet/issues/212))

- **Torch: safetensors.** `TorchModel.LoadSafetensors(path, strict)` loads a `.safetensors`
  file into a module, restoring tied weights, and `TorchSafetensors.Load` / `Save` read and
  write named tensors, with header metadata. Both need the `safetensors` package.
  ([#200](https://github.com/zcsizmadia/PyDotNet/issues/200))

- **Torch: create tensors on a device.** `Zeros`, `Ones`, `Empty`, `Full`, `Arange`,
  `Linspace` and `FromArray` have overloads taking a `string device` (`"cuda"`, `"mps"`, …).
  The factories allocate directly on the device; `FromArray` stays zero-copy on `"cpu"` and
  copies to any other device. ([#200](https://github.com/zcsizmadia/PyDotNet/issues/200))

- **`DataFrame.ToRecords<T>()`.** Reads a frame into a `List<T>` of records, classes or
  structs, matching columns to constructor parameters and properties by name (`first_name`
  fills `FirstName`). Nulls read into nullable members; integers convert checked, strings and
  categoricals read into enums, and the temporal types into their .NET counterparts. A type
  mismatch is reported before any data is read. ([#204](https://github.com/zcsizmadia/PyDotNet/issues/204))

- **DataFrames: categorical (dictionary-encoded) columns in Arrow batches.** They report
  `ColumnDType.Dictionary`, with `ColumnInfo.ValueType` for the values' type, instead of their
  codes' integer type. `GetStringColumn` and `GetNullableStringColumn` decode string
  dictionaries, such as Polars `Categorical` and `Enum` columns; `GetDictionaryValues` returns
  the distinct values; and `GetColumn<T>` still reads the codes. ([#202](https://github.com/zcsizmadia/PyDotNet/issues/202))

- **`ArrowExport`: nullable and temporal columns.** `FromColumns` accepts nullable value
  arrays (`int?[]`, `double?[]`, `bool?[]`, …), whose nulls become Arrow nulls, and
  `DateTime` (`timestamp[us]`, UTC when every value is `Utc`), `DateTimeOffset`, `DateOnly`
  (`date32`), `TimeOnly` (`time64[us]`) and `TimeSpan` (`duration[us]`), nullable or not.
  These are copied; plain numeric columns are still pinned. ([#202](https://github.com/zcsizmadia/PyDotNet/issues/202))
- **DataFrames: dates, timestamps, times and durations in Arrow batches.** `ColumnDType` gains
  `Date`, `Timestamp`, `Time` and `Duration`, which used to report `Unknown`, and
  `ColumnInfo.TimeZone` gives a timestamp's zone. `RecordBatch.GetDateTimeColumn`,
  `GetDateColumn`, `GetTimeColumn` and `GetDurationColumn` convert them to `DateTime`,
  `DateOnly`, `TimeOnly` and `TimeSpan`, and `GetNullableColumn<T>` keeps their nulls. ([#202](https://github.com/zcsizmadia/PyDotNet/issues/202))

- **DataFrames: nulls and booleans in Arrow batches.** `RecordBatch` gains `GetNullCount`,
  `GetValidity`, `GetNullableColumn<T>` (`long?[]`, `double?[]`, and `bool?[]` for boolean
  columns), `GetBooleanColumn`, which unpacks the bit-packed layout, and
  `GetNullableStringColumn`, which keeps nulls apart from empty strings. ([#202](https://github.com/zcsizmadia/PyDotNet/issues/202))
- **Torch: range indexing.** `PyTorchTensor` indexes with one `Range` per leading dimension,
  `t[1..3, .., ^2..]` (also `Slice(...)`), giving a view like Python's `t[1:3, :, -2:]`. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))
- **DataFrames: `Pivot` and `Melt`.** `DataFrame.Pivot(index, on, values, aggregate)` and
  `Melt(idColumns, valueColumns, variableName, valueName)` return the same flat frame on pandas
  and Polars: an explicit aggregate (`first` by default), new columns named by their value as
  text and sorted, rows sorted by the index, and nulls for missing combinations. ([#206](https://github.com/zcsizmadia/PyDotNet/issues/206))

- **Torch: `FromMemory` and `CopyTo`.** `PyTorchTensor.FromMemory<T>(interp, Memory<T>, shape)`
  lays a tensor over any .NET memory without copying, and `CopyTo<T>(Span<T>)` copies a tensor
  into memory you own, from a GPU tensor, a strided view or a grad-tracking tensor. `FromArray`
  now goes through the same core DLPack export, replacing Torch's own copy of the capsule
  code. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))
- **DataFrames: CSV options, NDJSON and Arrow IPC.** `ReadCsv(path, CsvReadOptions)` on both
  modules takes a separator, header flag, column subset, row limit and column types, with the
  same meaning on pandas and Polars. `ReadNdjson`/`ReadIpc` on both modules and
  `DataFrame.WriteNdjson`/`WriteIpc` read and write JSON Lines and Arrow IPC (Feather) files,
  readable by either backend. ([#206](https://github.com/zcsizmadia/PyDotNet/issues/206))

- **NumPy: FFT, complex and half-precision arrays, and an exact `Sum<T>`.** `NumpyModule.Fft`
  wraps `fft`/`ifft`/`rfft`/`irfft`/`fftfreq`/`rfftfreq`. `System.Numerics.Complex` (complex128)
  and `Half` (float16) now cross in both directions: `FromMemory`/`FromSpan` (zero-copy) and
  `ToArray<T>`, so complex results such as `Linalg.Eig` can be read. `NdArray.Sum<T>()` returns
  the sum as `T`, exact for int64 sums past 2^53. ([#208](https://github.com/zcsizmadia/PyDotNet/issues/208))

- **Torch: BFloat16 and Half.** `TensorDataType.BFloat16` (`torch.bfloat16`, recognised from torch
  and DLPack, usable in `ToDtype` and the factories), and `System.Half` in
  `PyTorchTensor.FromArray`, `ToArray` and `Item` for float16 tensors. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))
- **Matplotlib: Pcolormesh and Contour.** `Axes.Pcolormesh` (optionally at x/y coordinates)
  returns a `QuadMesh`, and `Axes.Contour` draws lines or filled bands (`ContourOptions`) and
  returns a `ContourSet` with `Levels` and `Label()`. `Figure.Colorbar` takes either through
  the new `IColorMappable`, which `AxesImage` also implements. ([#209](https://github.com/zcsizmadia/PyDotNet/issues/209))

- **Torch: model loading and inference.** `TorchModel` loads a `torch.export` program
  (`LoadExported`), a TorchScript file where torch still supports it, or wraps a Python module
  (`FromPyObject`, with `LoadStateDict` using `weights_only`), and runs it with `Forward`,
  `ForwardMany` or `ForwardDict` inside `torch.inference_mode()`. `TorchScope` holds
  `NoGrad`, `InferenceMode` or `Autocast` for a block, checked to end on its own thread, and
  `TorchDevice` reports CUDA/MPS availability and memory. ([#200](https://github.com/zcsizmadia/PyDotNet/issues/200))
- **Matplotlib: zero-copy inputs.** `Axes.Plot` and `Scatter` take `ReadOnlyMemory<double>`,
  and `Imshow` takes row-major `ReadOnlyMemory<double>` or any 2-D array `PyObject`. The
  memory is pinned and handed over as a NumPy view until the figure is disposed, instead of
  being converted value by value; `Imshow(double[,])` now copies once instead of twice. ([#209](https://github.com/zcsizmadia/PyDotNet/issues/209))

- **NumPy: more axis reductions.** `NdArray.MinAxis`, `MaxAxis`, `ArgMinAxis` and `ArgMaxAxis`
  (int64 positions), `CumsumAxis` and `CumprodAxis`, and a `keepDims` option on them and on
  `SumAxis`, `MeanAxis`, `VarAxis` and `StdAxis`. ([#208](https://github.com/zcsizmadia/PyDotNet/issues/208))
- **NumPy: slicing and element access.** `NdArray.Slice(params Range[])` returns a view, like
  `a[1:3, :, -2:]` written `a.Slice(1..3, .., ^2..)`; `Take(indices, axis?)`; and
  `GetItem<T>`/`SetItem<T>` for single elements. `ToArray<T>` now reads strided views (slices,
  transposes) in logical order instead of refusing them. ([#207](https://github.com/zcsizmadia/PyDotNet/issues/207))

- **DataFrames: Polars lazy queries.** `PolarsModule.ScanParquet`/`ScanCsv`/`ScanNdjson` and
  `DataFrame.Lazy()` return a `LazyFrame` with `Select`, `Filter` and `WithColumn` (SQL
  expressions), `GroupByAgg`, `Join`, `Sort`, `Limit` and `Explain`, run by `Collect` or
  `CollectAsync` (optionally on the streaming engine) or written with `SinkParquet`/`SinkCsv`;
  `PolarsModule.Sql` runs SQL over registered frames. ([#205](https://github.com/zcsizmadia/PyDotNet/issues/205))
- **Matplotlib: more plot options.** `LineOptions` (markers, marker size, line width,
  alpha), `BarOptions` (`Bottom` for stacked bars, `Width`) and `ErrorBarOptions` (`XErr`,
  `CapSize`) overloads of `Plot`, `Bar` and `ErrorBar`; `Axes.Stackplot` and `Violinplot`;
  `SetXTicks`/`SetYTicks` with labels and rotation, and `RotateXTickLabels`; and
  `Figure.Call`/`Axes.Call` for any method the wrappers don't cover. ([#210](https://github.com/zcsizmadia/PyDotNet/issues/210))

- **NumPy: generators, linear algebra and files.** `np.Random.CreateGenerator(seed)` returns
  a `NumpyRandomGenerator` (`numpy.random.Generator`) with its own state; `np.Linalg` has
  `Inv`, `Solve`, `Det`, `Norm`, `Eig`, `Eigh`, `Svd`, `Qr` and `Lstsq`, throwing
  `NumpyLinAlgException` for a `LinAlgError`; `Save`/`Load` and `Savez`/`LoadNpz` read and
  write `.npy` and `.npz` files without unpickling; and `NdArray.FromPyObject` and
  `ToString` (NumPy's repr). ([#208](https://github.com/zcsizmadia/PyDotNet/issues/208))
- **DataFrames: common verbs and Arrow input.** `DataFrame.Unique`, `DropNulls`,
  `FillNull(string)`, `Rename(mapping)` and `WithColumn`; `Concat` and `FromArrow` on
  `PolarsModule` and `PandasModule`, so `ArrowExport` output becomes a frame in one call.
  ([#206](https://github.com/zcsizmadia/PyDotNet/issues/206))

- **Hosting: Python logging forwarded to `ILogger`.** With `ForwardPythonLogging`, records
  from Python's `logging` module go to `ILogger` under `python.<logger name>`, with mapped
  levels and the exception info as a `PythonException`. `PythonLoggingMinimumLevel` sets the
  lowest level forwarded. ([#211](https://github.com/zcsizmadia/PyDotNet/issues/211))
- **Matplotlib: colour bars, heatmap options and date axes.** `Axes.Imshow(data,
  HeatmapOptions)` takes `VMin`/`VMax`, `Interpolation` and `Origin` and returns an
  `AxesImage`, which `Figure.Colorbar` takes; `Axes.Plot(DateTime[], double[])` plots a
  time series and `SetXDateFormat` labels it. ([#209](https://github.com/zcsizmadia/PyDotNet/issues/209))
- **Torch: dtype conversion, comparisons and indexing.** `PyTorchTensor.ToDtype`;
  `Greater`, `GreaterOrEqual`, `Less`, `LessOrEqual`, `Equal` and `NotEqual`;
  `Narrow`, `Select`, `IndexSelect`, `Gather`, `MaskedSelect`, `TopK` and
  `PyTorchTensor.Where`; and `Arange` overloads for integers. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))
- **Torch: C# operators.** `PyTorchTensor` has `+ - * /` (tensor or scalar on either side)
  and unary `-`, and `Add`, `Subtract`, `Multiply` and `Divide` take a scalar.
  ([#194](https://github.com/zcsizmadia/PyDotNet/issues/194))

- **Hosting: required packages, preloaded modules, and option validation at startup.**
  `RequiredPackages` (such as `numpy>=2,<3`) are checked through `importlib.metadata` and
  `PreloadModules` are imported when the host starts; either failing fails startup, and the
  versions found appear in the health check and `PyDotNetStartupReport`. `PyDotNetOptions` is
  validated at startup too (`ValidateOnStart`), reporting every bad setting by name. ([#212](https://github.com/zcsizmadia/PyDotNet/issues/212))
- **NumPy: comparisons and boolean masks.** `NdArray.Greater`, `GreaterOrEqual`, `Less`,
  `LessOrEqual`, `Equal` and `NotEqual` (with an array or a scalar) return `bool` masks;
  `&`, `|` and `~` combine them; `Any`, `All` and `CountNonzero` summarise them; and
  `Select(mask)` and `SetWhere(mask, value)` read and write through them (`a[mask]`,
  `a[mask] = value`). ([#207](https://github.com/zcsizmadia/PyDotNet/issues/207))
- **Matplotlib: save options, stream output, and more figure and axes calls.**
  `SaveOptions` (`Dpi`, `Transparent`, `FaceColor`, and `TightBoundingBox`, which can be
  turned off for an image of exactly width × height × dpi pixels); `Figure.SaveTo` and
  `SaveToAsync` write to a `Stream`; `Figure.SupTitle` and `UseConstrainedLayout`;
  `Axes.Barh`, `AxHLine`, `AxVLine` and `Legend(location)`; and `AsPyObject()` on `Figure`
  and `Axes` for anything not wrapped. ([#210](https://github.com/zcsizmadia/PyDotNet/issues/210))

- **PyDotNet.Arrow: Arrow tables in exported methods (preview).** A new package.
  - With it referenced, exported methods take and return Apache.Arrow `RecordBatch` and
    `IArrowArrayStream`.
  - These are exchanged with pyarrow, Polars and pandas through the Arrow PyCapsule
    interface, without copying.
  - Results arrive in Python as `pydotnet.ArrowStream`.
  - Without the package, the new warning PYX013 says to add it.

  See [PyDotNet.Arrow](docs/arrow.md) and
  [Exporting C# classes to Python](docs/exports.md#arrow-tables).
  ([#192](https://github.com/zcsizmadia/PyDotNet/issues/192))
- **Memory results lent to Python (preview).** An exported method or property returning
  `Memory<T>` or `ReadOnlyMemory<T>`, `T` a primitive number, gives Python a
  `memoryview` over the .NET memory, without copying. So does a `Task` or `ValueTask` of
  one.
  - The memory stays pinned until Python releases the last view, including slices and
    NumPy arrays over it.
  - `ReadOnlyMemory<T>` views are read-only.
  - An exported `ReadOnlyMemory<byte>` result used to arrive as `bytes`; it is now a
    read-only `memoryview`. Call `bytes(result)` for a copy. Conversion outside exports is
    unchanged.

  See [Exporting C# classes to Python](docs/exports.md#returning-memory).
  ([#190](https://github.com/zcsizmadia/PyDotNet/issues/190))
- **Span parameters over Python buffers (preview).** An exported method's
  `ReadOnlySpan<T>` or `Span<T>` parameter reads or writes a NumPy array, `bytes`,
  `bytearray`, `array.array` or `memoryview` in place, without copying.
  - `T` is a primitive number.
  - A buffer of the wrong element type, a non-contiguous one, or a read-only one for
    `Span<T>` raises `TypeError` naming the argument.

  See [Exporting C# classes to Python](docs/exports.md#buffers-as-spans).
  ([#188](https://github.com/zcsizmadia/PyDotNet/issues/188))
- **Exporting classes you do not own (preview).** `[assembly: PyExport(typeof(T))]`
  exports a BCL or third-party class, such as `StringBuilder`, `Queue<string>` or
  `Stream`, with no hand-written wrapper.
  - Members the projection can't express are left out and reported as information
    (PYX011).
  - Of overloads sharing a name, the one Python reaches most naturally is exported
    (PYX012).
  - `Name` and `Ignore` on the attribute take the place of `[PyName]` and `[PyIgnore]`.

  See [Exporting C# classes to Python](docs/exports.md#classes-you-do-not-own).
  ([#185](https://github.com/zcsizmadia/PyDotNet/issues/185))
- **Opaque handles for exported members (preview).** A parameter, return value or
  property of an exported class whose type is neither exported nor converted now crosses
  to Python as a `pydotnet.Handle`, instead of failing the build:
  - Python can hold it and pass it back, and it arrives as the same .NET object;
  - the wrong value raises `TypeError` naming the expected type;
  - stubs write it as `Handle[Literal['Namespace.Type']]`.

  Primitives, enums, by-ref-like types, and unconvertible types inside a collection are
  still build errors. See [Exporting C# classes to Python](docs/exports.md#opaque-handles).
  ([#177](https://github.com/zcsizmadia/PyDotNet/issues/177))

- **Exporting C# classes to Python (preview).** Mark a class with `[PyExport]` and the
  source generator, which now ships inside the PyDotNet package, projects it at build
  time:
  - its constructor, methods, properties, fields and constants, with `snake_case` names,
    keyword arguments, defaults and docstrings from XML comments;
  - a `.pyi` stub of the module.

  A member the projection cannot express is a build error (`PYX001`–`PYX010`) rather
  than being left out. Python loads the assembly with `pydotnet.load()` (reverse hosting,
  #105). See [Exporting C# classes to Python](docs/exports.md).
  ([#175](https://github.com/zcsizmadia/PyDotNet/issues/175))
- **`Nullable<T>` parameters.** A Python value converts to `int?` and the other nullable
  value types, with `None` becoming `null`. Previously such a parameter could not be
  converted at all. ([#175](https://github.com/zcsizmadia/PyDotNet/issues/175))

- **Cancelling an async callback from Python cancels its .NET work.** A delegate returning a
  task that has a trailing `CancellationToken` parameter now receives a token that is
  cancelled when Python cancels the future: `asyncio.wait_for` timing out, `task.cancel()`,
  or a cancelled `gather`. The parameter is controlled by the bridge and is not visible
  from Python. A synchronous delegate with a trailing token receives
  `CancellationToken.None`. ([#98](https://github.com/zcsizmadia/PyDotNet/issues/98))

### Changed

- **A trailing `CancellationToken` parameter can no longer be passed from Python.**
  Previously it was bound like any other parameter, which could only ever fail to convert
  or fall back to its default. The call now reports one argument fewer.
  ([#98](https://github.com/zcsizmadia/PyDotNet/issues/98))

### Fixed

- **Exports: generated `.pyi` stubs failed type checking on Python 3.11.** A `Span<T>`
  parameter was typed with `collections.abc.Buffer`, new in 3.12; stubs now import it from
  `typing_extensions`. CI now runs `mypy --strict` over a generated stub for 3.11 and 3.14,
  checks that `PyDotNet.Embedding` references nothing but `PyDotNet`, and tests that a
  NumPy array reaches a `Span<T>` at its own address.
- **Torch: one cancelled `TorchBatcher` request failed its whole batch.** A caller that
  cancelled while its request was already gathered, and then disposed its input as the
  documented pattern does, made the batch's `torch.stack` throw `ObjectDisposedException` for
  every other caller. The batcher now holds its own reference to each input until its batch
  has run, so an input may be disposed as soon as its task completes. `PyTorchTensor.Stack`
  and `Cat` also no longer leak the tensors already listed when a later one is disposed.
- **DataFrames: `Pivot` gave different results on pandas and Polars when values were null.**
  Polars counted null rows, took a null as `first`, and filled combinations with no rows with
  `0` for `sum` and `count`. Both backends now follow pandas' `pivot_table`: nulls are
  skipped, a missing combination is null, and an all-null group is null (`0` for `sum` and
  `count`).
- **NumPy: `NdArray.ToArray<T>()` threw on read-only contiguous arrays**, such as a broadcast
  to `(1, n)`, `np.frombuffer`, or an array with `writeable=False`: NumPy won't export those
  over DLPack. They are now copied, as strided views already were.
- **Hosting: forwarding Python logging left the root logger lowered.** The level `Install`
  lowered the root logger to is now put back when the host stops, unless something else
  changed it in between.
- **DataFrames: a cancelled `LazyFrame.CollectAsync` leaked its result.** The query can't be
  stopped once running; the frame it collects after the caller gave up is now disposed.
- **Doc samples:** the `PyDotNet.Arrow.ArrowExchange` remarks disposed `df.AsPyObject()`, a
  reference borrowed from the frame; the `TorchBatcher` remarks passed a shape as separate
  arguments to `FromArray`.
- **`DLPackTensor.From` leaked the capsule it imported from.** The `dltensor` capsule was
  never released, and wasn't renamed `used_dltensor` as the DLPack protocol requires of a
  consumer. It is now marked used and released, and the producer frees the tensor when the
  `DLPackTensor` is disposed, as before.
- **Matplotlib: figures created at the same time could be the same figure.** `Figure()` and
  `Subplots()` went through `plt.subplots`, whose figure numbering isn't thread-safe: two
  threads could get the same number, and so one figure, each adding its axes to it. Figures
  are now created as `matplotlib.figure.Figure` objects, outside pyplot's registry.
- **A cancelled async call completed before the coroutine had finished.** Cancelling the token
  of `CallAsync` / `EvaluateAsync` completed the .NET task at once, while the coroutine's
  `except CancelledError` and `finally` blocks were still running, and shutdown didn't wait for
  them either, contrary to the docs. Each call now runs as an asyncio task, and its .NET task
  completes when the coroutine has finished. The asyncio task is cancelled once, however many
  times .NET asks, so a second request can't interrupt the cleanup it started
  ([#264](https://github.com/zcsizmadia/PyDotNet/issues/264)). Shutdown gives cancelled coroutines five seconds to
  clean up and then abandons them, so a coroutine that ignores cancellation can't hang it. An
  operation cancelled by shutdown now completes cancelled rather than with a `PythonException`
  for `CancelledError`. ([#212](https://github.com/zcsizmadia/PyDotNet/issues/212))

- **`ArrowExport` sent a `null` string as `""`.** A `null` entry in a `string[]` column now
  exports as an Arrow null. ([#202](https://github.com/zcsizmadia/PyDotNet/issues/202))

- **`PyTorchTensor.ToArray` threw on a strided view.** A transposed or sliced tensor failed
  with "requires a contiguous tensor"; `ToArray` now copies any view in row-major order, as
  `CopyTo` does, and reads GPU tensors too. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))

- **The hosted service ignored the host's shutdown timeout.** `StopAsync` waited for the
  whole Python drain, up to `AsyncShutdownTimeout`, however long the host allowed. It now
  returns when the host's token fires, logging a warning, and the drain finishes in the
  background. ([#212](https://github.com/zcsizmadia/PyDotNet/issues/212))
- **Reading a tensor as a wider element type read past its end.** `DLPackTensor.AsSpan<T>`,
  and the `ToArray<T>` methods built on it, didn't compare `T` with the tensor's element size,
  so `ToArray<double>()` on a float32 tensor returned twice as many values, half of them read
  from memory beyond the tensor. A mismatched size now throws `InvalidOperationException`. ([#201](https://github.com/zcsizmadia/PyDotNet/issues/201))
- **`PyTorchTensor.Max(dim)` and `Min(dim)` returned a broken tensor.** torch returns a
  `(values, indices)` named tuple there, which was wrapped as a tensor with an empty shape
  and an unknown dtype. They now return the values; the new `MaxWithIndices` and
  `MinWithIndices` return both. ([#194](https://github.com/zcsizmadia/PyDotNet/issues/194))
- **The `docs/torch.md` quick start didn't compile**: it used `a + b` and `a * 2f + b`, and
  `PyTorchTensor` had no operators. It now has `+ - * /` (tensor or scalar on either side)
  and unary `-`, with `Add`, `Subtract`, `Multiply` and `Divide` overloads taking a scalar.
  ([#194](https://github.com/zcsizmadia/PyDotNet/issues/194))
- **The hosted service shut down a runtime it didn't start.** With `InitializeOnStartup =
  false`, the option for when something else owns the runtime, stopping the host still
  drained and shut it down; so did a runtime already running when the host started. The
  service now shuts down only a runtime it initialized. ([#198](https://github.com/zcsizmadia/PyDotNet/issues/198))
- **Matplotlib figures were never closed.** Figures are created through `plt.subplots`,
  which registers them with pyplot's figure manager, and nothing called `plt.close`, so every
  figure stayed alive for the life of the process (and Matplotlib warns past 20). `Figure.Dispose`
  now closes it. ([#197](https://github.com/zcsizmadia/PyDotNet/issues/197))
- **`Figure.Tight()` ignored a failed `tight_layout`**, leaving the Python error set for the
  next call; it now throws it. ([#197](https://github.com/zcsizmadia/PyDotNet/issues/197))
- **`NumpyModule.FromMemory` unpinned memory NumPy could still reach.** The pin was released
  when the `NdArray` was disposed, so a view or Python reference taken from the array kept
  pointing at memory the GC was free to move. The memory is now lent through a `memoryview`
  that owns the pin (it's the array's `base`), so it stays pinned until NumPy releases the
  last reference. `NumpyModule.Import` also no longer defines a ctypes helper in `__main__`.
  ([#196](https://github.com/zcsizmadia/PyDotNet/issues/196))
- **`NdArray.Shape`, `Rank`, `ElementCount`, `DType` and `IsContiguous` threw on read-only
  arrays**, such as every `BroadcastTo` result, and on datetime64 or non-native byte order:
  they were read through DLPack, which refuses those. They're now read from the array's own
  attributes; dtypes the enum doesn't name report `NumpyDType.Unknown`. ([#196](https://github.com/zcsizmadia/PyDotNet/issues/196))
- **`PyTorchTensor.FromArray` freed memory twice when torch could not be used.** When `import
  torch` failed, or `torch.from_dlpack` was missing, the DLPack capsule was released (which
  frees the pin and the native tensor block) and then both were freed again, corrupting the
  heap. Torch is now looked up before anything is allocated, and once the capsule exists it
  alone frees them. An unsupported element type also no longer leaks a pinned array.
  ([#194](https://github.com/zcsizmadia/PyDotNet/issues/194))
- **The Arrow batch reader stopped at the first empty batch.** The end of an Arrow C
  stream is a released array, but `ArrowBatchReader` also stopped at a zero-row batch, which
  producers may emit anywhere (pyarrow does for a table with an empty chunk), and silently
  dropped every batch after it. A producer error also looked like the end of the stream; it
  now throws `InvalidOperationException` with the producer's message. ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))
- **Polars string columns could not be read.** Polars exports strings in the Arrow view
  layout (`"vu"`), which parsed as `Unknown`, so `GetStringColumn` threw. The new
  `ColumnDType.StringView` (and `BinaryView`) values cover it, and `GetStringColumn` reads it.
  `GetStringColumn` now also checks the validity bitmap, returning `""` for nulls in every
  layout. ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))
- **`RecordBatch.GetColumn<T>` reinterpreted any column as any type.** Reading an `int64`
  column as `int`, or a bit-packed boolean column at all, returned garbage. It now throws
  unless `T` matches the column's type, naming the type to use. Temporal columns (read as
  `int` or `long`) and float16 (read as `Half`) keep working. ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))
- **`Series.ToArray<T>` did the same.** An integer column with nulls converts to `float64`,
  and reading it as `long` reinterpreted the bits; it now throws and says to read `double`.
  ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))
- **`DataFrameJoinType.FullOuter` returned an extra key column on Polars** (`key` and
  `key_right`), unlike pandas. Polars full joins now coalesce the key. ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))
- **`DataFrame.RowCount` returned 0 when the shape couldn't be read**, hiding the Python
  error; it now throws it. ([#195](https://github.com/zcsizmadia/PyDotNet/issues/195))

## [1.4.0] — 2026-11-11

### Added

- **.NET 11.** Every package now also targets `net11.0`, alongside `net8.0` and `net10.0`,
  and the full test suite runs on it across every operating system and Python
  version in CI. Building the repository now needs the .NET 11 SDK; consuming the packages
  does not. ([#150](https://github.com/zcsizmadia/PyDotNet/issues/150))

### Changed

- **Python 3.15 is in the enforced CI matrix.** 3.15.0 is final and every test dependency
  now ships wheels for it, so 3.15 runs the full suite on all four operating systems
  instead of the lifecycle-only informational job, which is removed.
  ([#43](https://github.com/zcsizmadia/PyDotNet/issues/43))
- **`PyDotNet.Torch` on Python 3.15 needs torch 2.15 or later.** The torch 2.14.1 builds
  for 3.15 segfault on macOS and Windows as soon as a tensor is used from a thread other
  than Python's main thread — in plain Python as much as under PyDotNet, which always calls
  from .NET threads. Fixed upstream in 2.15
  ([pytorch/pytorch#200779](https://github.com/pytorch/pytorch/issues/200779)). CI now
  runs torch on a second thread in plain Python before the tests, so a broken build fails
  clearly instead of as a crashed test host.
  ([#136](https://github.com/zcsizmadia/PyDotNet/issues/136))
- The free-threaded CI job runs both 3.14t and 3.15t, so the newest free-threaded build is
  covered as well as the first officially supported one.

### Removed

- **The `net9.0` target.** .NET 9 reached end of support on 2026-11-10, so the packages
  now target `net8.0`, `net10.0` and `net11.0`. Applications on .NET 9 keep working:
  NuGet gives them the `net8.0` assets.
  ([#150](https://github.com/zcsizmadia/PyDotNet/issues/150))

## [1.3.0] — 2026-09-04

### Added

- **Asynchronous callbacks.** A delegate returning `Task`, `Task<T>`, `ValueTask` or
  `ValueTask<T>` is now awaitable from Python instead of being rejected at creation.
  `await` suspends the calling coroutine rather than blocking it, so callbacks driven by
  `asyncio.gather` genuinely overlap — three 150 ms calls complete in 158 ms in the
  sample. The future is created on the caller's running loop rather than the async
  bridge's, because completing a future that belongs to one loop from another is
  undefined. A faulted task raises on the Python side through the same mapping the
  synchronous path uses, with the `AggregateException` unwrapped first; a cancelled task
  raises rather than leaving the await pending.
  ([#92](https://github.com/zcsizmadia/PyDotNet/issues/92))

- **`PyArrowTable` and `PyArrowModule`**, a typed surface over `pyarrow.Table` — the type
  Arrow-shaped Python code passes around, and the one pandas and polars both convert
  through. Shape and Arrow-level schema, `nbytes`, zero-copy batch export, conversion to
  and from either frame library, and Parquet/IPC read and write. `FromDataFrame` goes
  through the Arrow C stream protocol where the frame exposes it, so buffers are shared
  rather than copied. Part of [#94](https://github.com/zcsizmadia/PyDotNet/issues/94); the
  .NET → Python import path is still outstanding.

- **`ArrowExport.FromColumns`** hands .NET columnar data to Python over the Arrow C stream
  interface, so pandas, polars and pyarrow can each consume it. Numeric and boolean columns
  are pinned and pointed at rather than copied; string columns are encoded once, which
  UTF-16 to contiguous UTF-8 requires. `PyArrowModule.FromArrowStream` builds a table from
  anything exposing `__arrow_c_stream__`. This completes the direction PyDotNet did not
  have: reading Arrow data from Python was already zero-copy, while sending it the other
  way meant converting element by element.
  ([#94](https://github.com/zcsizmadia/PyDotNet/issues/94))

### Changed

- **The callback invoke path is compiled rather than reflective.** `Delegate.DynamicInvoke`
  is replaced by one compiled invoker per delegate type, which matters because this is a
  per-element path: `sorted(key=…)` invokes the callback once per comparison. Measured end
  to end on `sorted()` over 512 strings, the median call went from 0.312 ms to 0.216 ms
  with no overlap between the two sets of readings.
  ([#93](https://github.com/zcsizmadia/PyDotNet/issues/93))

### Fixed

- **Unsigned arrays reached Python with the wrong values.** `uint[]` and `ulong[]` were
  marshaled through the signed fast paths, so `uint.MaxValue` arrived as `-1` and
  `ulong.MaxValue` likewise — silently, and for every element above the signed maximum. The
  cause is a CLR rule rather than a typo: the signed and unsigned array types of a given
  width are assignment compatible, so `arr is int[]` is true for a `uint[]` and a
  type-pattern switch matched the wrong branch. Dispatch is now on the element type.
  ([#94](https://github.com/zcsizmadia/PyDotNet/issues/94))
- Two pyarrow-dependent tests failed rather than skipped where pyarrow is absent, which is
  every Python 3.15 environment until wheels appear. Both now skip, so a local run on 3.15
  is green rather than reporting failures that say nothing about the code.
- **Two C-API functions CPython removes in 3.15 are gone.** `PyImport_ImportModuleNoBlock`
  and `PyWeakref_GetObject` are deprecated in 3.13 and removed in 3.15. Because P/Invoke
  resolves lazily they would have surfaced as a missing export at the call site rather than
  at load, on an interpreter that is now weeks from release. The first was an unused
  binding. The second is replaced by `PyWeakref_GetRef` from 3.13 upward, selected by
  version because it does not exist below that — and it is the better API regardless,
  returning a strong reference with a real error channel where its predecessor returned a
  borrowed one and signalled a dead referent by returning `Py_None`. Separately,
  `PyUnicode_AsUTF8` now forwards to the sized variant, which unlike it is in the Limited
  API, leaving `PyRun_String` the only one of the 102 entry points outside it.
  ([#108](https://github.com/zcsizmadia/PyDotNet/issues/108))

### Documentation

- The roadmap described four things that had already shipped — Matplotlib rendering to
  `byte[]`, four of the five typed plugin wrappers, the Arrow export path, and DLPack
  device inspection — and framed parallel execution as though sub-interpreters were the
  only route, omitting the free-threaded build PyDotNet already runs in CI. Corrected, with
  both routes and their trade-offs stated and the choice left open.
  ([#95](https://github.com/zcsizmadia/PyDotNet/issues/95))
- The tagline read `Python ↔ .NET`, which suggested the CLR could be hosted from Python.
  It cannot: .NET is always the host process, and calls and data flow both ways inside it.
  Now said plainly in the README, the docs landing page and the NuGet package description —
  the last being where most people meet the project first. The comparison table also
  credited `pythonnet` with no zero-copy support, which was wrong: its `PyBuffer` does
  implement the buffer protocol, exposing a raw `IntPtr` alongside copying helpers. The
  real distinction is ergonomics, and the table now says so.
  ([#104](https://github.com/zcsizmadia/PyDotNet/discussions/104))

### Internal

- **Package validation now compares against 1.2.0**, the version actually published, rather
  than 1.1.0. `PyDotNet.Extensions.Hosting` had validation disabled because a package that
  has never shipped has no baseline to compare against; now that it has one, the opt-out is
  gone and it is checked like the other five.
- `PyDotNet.Torch` shows its own guide on NuGet rather than the repository README, matching
  the other three plugin packages.
- **Trim and AOT analysis is enforced on shipping code.** Nothing checked it before, which
  is how six runtime-reflection sites accumulated unnoticed. The analyzers now run over
  `src/` with warnings already errors, so a *new* hazard fails the build; the six known
  ones are suppressed at their call sites with a note on what each costs, which records a
  tracked limitation rather than a claim that trimming is safe. `IsAotCompatible` is
  deliberately not set: it stamps metadata telling consumers trimming is safe, which is not
  yet true, and unlike the analyzers it would change the packages. Enabling the analyzers
  alone leaves every assembly byte-identical. `PyDotNet.Extensions.Hosting` is fixed rather
  than suppressed — options bind through the generated binder instead of reflection.
  ([#107](https://github.com/zcsizmadia/PyDotNet/issues/107))
- Three CodeQL style alerts cleared where a loop genuinely read better as an expression. A
  fourth was tried and reverted: routing `Path.Combine` through a field and a lambda cost
  the analyzer the dataflow that proved its arguments relative, trading one alert for
  another. The remaining alerts are dismissed rather than fixed — most are catches at
  unmanaged callback boundaries, where letting a managed exception unwind into C is
  undefined behaviour.

## [1.2.0] — 2026-08-25

### Added

- **Python 3.15 support.** Interpreter configuration now goes through the `PyInitConfig`
  API ([PEP 741](https://peps.python.org/pep-0741/)) where CPython provides it — 3.14 and
  later — falling back to the legacy globals on 3.11–3.13. Which mechanism is used is
  invisible to callers; `PyRuntimeOptions` is unchanged. ([#48](https://github.com/zcsizmadia/PyDotNet/pull/48))
- **Free-threaded CPython is verified.** The no-GIL build now runs in CI, and
  `PyRuntime.IsGilEnabled` is checked against the interpreter's build configuration rather
  than against the same call the detection makes. ([#52](https://github.com/zcsizmadia/PyDotNet/pull/52))
- **API reference site** at <https://zcsizmadia.github.io/PyDotNet/>, generated from the
  source on every push and published to GitHub Pages alongside the existing guides.
  ([#55](https://github.com/zcsizmadia/PyDotNet/pull/55))
- **Symbol packages and SourceLink**, so consumers can step into PyDotNet source while
  debugging — which matters most at the native interop boundary, where a managed stack
  trace rarely explains anything on its own. ([#49](https://github.com/zcsizmadia/PyDotNet/pull/49))
- **`PyRuntime.EffectiveConfiguration`** reports what interpreter was actually resolved —
  library, version, program name, `sys.path` entries and placement, GIL state, and which
  initialization API ran. Interpreter discovery has several fallbacks, so the interpreter a
  process hosts is not always the one its author assumed. It also carries the virtual
  environment mismatch warning, which the default `ILogger` otherwise discards.
  ([#58](https://github.com/zcsizmadia/PyDotNet/pull/58),
  [#77](https://github.com/zcsizmadia/PyDotNet/pull/77))
- **`SysPathPlacement`** lets `AdditionalSysPaths` entries take precedence over an installed
  package instead of only extending the search path. Defaults to `Append`, so existing
  callers keep the ordering they had.
  ([#60](https://github.com/zcsizmadia/PyDotNet/pull/60))
- A project mark, and with it the NuGet package icon the packages previously lacked.
  ([#59](https://github.com/zcsizmadia/PyDotNet/pull/59))
- **Marshaling for `BigInteger`, `Guid`, `DateOnly` and `TimeOnly`**, mapping to Python
  `int`, `uuid.UUID`, `datetime.date` and `datetime.time`.
  ([#65](https://github.com/zcsizmadia/PyDotNet/issues/65))
- **DataFrame transformations.** `Query` for predicate expressions, `Filter(Series)` with
  comparison methods on `Series` for masks, `GroupBy(...).Agg(...)` with multi-key grouping
  and named aggregations, `Join` with a `DataFrameJoinType` enum plus `CrossJoin`,
  multi-column `Sort` with per-column direction, and `ToJson`. Every one behaves identically
  on pandas and polars, which takes more than spelling: a full outer join is `outer` in one
  and `full` in the other, sort direction is expressed with opposite polarity, and group
  keys come back as an index in one and as columns in the other.
  ([#69](https://github.com/zcsizmadia/PyDotNet/issues/69))
- **`PyDotNet.Extensions.Hosting`**, a new package integrating with
  `Microsoft.Extensions.Hosting`. `services.AddPyDotNet()` registers a hosted service that
  initializes the runtime at startup and drains it at shutdown, binds the interpreter
  settings from the `PyDotNet` configuration section so a deployment can change which
  interpreter it uses without a rebuild, forwards the host's `ILoggerFactory` before
  initialization, and makes `PyInterpreter` injectable.
  `services.AddHealthChecks().AddPyDotNet()` adds a check reporting the runtime's state and
  which interpreter was actually resolved — `Degraded` on a virtual environment mismatch,
  which is advisory rather than fatal but should not be invisible either.
  ([#68](https://github.com/zcsizmadia/PyDotNet/issues/68))
- **.NET delegates can be passed to Python as callables.** Any `Action` or `Func<>`
  marshals to a Python function, so a .NET method can go where Python expects one —
  `key=` to `sorted()`, `DataFrame.apply`, an event handler, a hook, business logic a
  Python script calls into. `PyObject.FromDelegate` returns the callable directly. Python's
  argument rules apply: keywords bind by .NET parameter name, omitted parameters take their
  .NET defaults, and an unsatisfiable call raises `TypeError` rather than being quietly
  adjusted. Exceptions cross both ways — a .NET exception becomes a Python one, and an
  exception that started in Python is raised again as the type it was. The delegate's
  lifetime is Python's reference count, so a callable stored on the Python side keeps
  working and is released when Python collects it. Delegates returning `Task` or
  `ValueTask` are rejected with an explanation; asynchronous callbacks are not supported
  yet. ([#66](https://github.com/zcsizmadia/PyDotNet/issues/66))
- **Marshaling for strongly typed collections.** `List<T>` and the list interfaces it
  satisfies convert in both directions, and any `IEnumerable` or `IDictionary` converts to a
  Python `list` or `dict` — previously only `object`-typed collections and arrays did, which
  a delegate returning a `List<int>` runs straight into.
  ([#66](https://github.com/zcsizmadia/PyDotNet/issues/66))
- **`PyRuntime.WriteDiagnosticsReport(TextWriter)`** and `GetDiagnosticsReport()` print what
  the process actually resolved: the effective configuration, `sys.path` in search order
  with the caller's own entries flagged, `sys.prefix` against `sys.base_prefix` so an
  inactive virtual environment is visible, and the isolation flags CPython settled on. Any
  virtual environment mismatch warning is printed first. It never throws and does not
  require initialization — a process whose `Initialize` failed is precisely when it is
  wanted. A `PyDotNet.Sample.Doctor` sample prints it for any environment and exits
  non-zero when something is wrong. ([#70](https://github.com/zcsizmadia/PyDotNet/issues/70))
- **Typed Python exceptions.** `PyValueError`, `PyTypeError`, `PyKeyError`, `PyIndexError`,
  `PyAttributeError`, `PyImportError`, `PyModuleNotFoundError`, `PyOSError` and
  `PyStopIteration` can be caught by type instead of by comparing `PythonExceptionType`
  against a string. Matching follows the Python type's MRO, so a `ValueError` subclass
  defined in Python is caught by `catch (PyValueError)` exactly as `except ValueError`
  would catch it. All derive from `PythonException`, so existing catch blocks are
  unaffected, and a type without a mapping still arrives as `PythonException` rather than
  being forced into an approximate one.
  ([#67](https://github.com/zcsizmadia/PyDotNet/issues/67))
- **Chained Python exceptions reach `InnerException`.** Both `raise X from Y` (`__cause__`)
  and an error raised while another was being handled (`__context__`) are followed, and
  `raise X from None` suppresses the chain as Python intends. `ToString()` prints the chain
  cause-first, the way Python does.
  ([#67](https://github.com/zcsizmadia/PyDotNet/issues/67))

### Changed

- `InterpreterPoolSize` now states that it has no effect and logs a warning when set above
  1. There is no interpreter pool; the property is kept because
  [PEP 684](https://peps.python.org/pep-0684/) support would want the name back.
  ([#53](https://github.com/zcsizmadia/PyDotNet/pull/53))
- Package API compatibility is validated on every build against the last published
  version. ([#49](https://github.com/zcsizmadia/PyDotNet/pull/49))

### Fixed

- **Releases publish the artifact built from the tagged commit.** Previously the newest
  successful build on `main` was used, which is not necessarily the commit being released —
  so publishing while the tagged commit was still building would have shipped earlier
  binaries under the new tag, with nothing to catch it.
  ([#51](https://github.com/zcsizmadia/PyDotNet/pull/51))
- **`decimal` no longer loses precision.** It was converted through `double`, which damages
  the one .NET numeric type chosen specifically because binary floating point would — `0.1m`
  did not survive a round trip. It now maps to Python's `decimal.Decimal` through the exact
  string form. ([#65](https://github.com/zcsizmadia/PyDotNet/issues/65))
- **`sys.path` entries are no longer duplicated across Initialize/Shutdown cycles.**
  `Shutdown` leaves CPython initialized, so re-initializing re-applied the same paths; after
  N cycles the list held N copies and every failed import walked all of them.
  ([#72](https://github.com/zcsizmadia/PyDotNet/issues/72))
- **A repeat `Initialize` with different `sys.path` options is rejected rather than silently
  ignored.** The options were absent from the configuration signature, so the call returned
  successfully having changed nothing — and with `Prepend` that discard decides which module
  gets imported. ([#71](https://github.com/zcsizmadia/PyDotNet/issues/71))
- **`interp.Execute(code)` reports what Python actually raised.** It ran through
  `PyRun_SimpleString`, which prints the traceback to stderr and *clears* the error before
  returning, so nothing was left for `PythonException` to fetch: every failure surfaced as
  `PyRuntimeException: PyRun_SimpleString returned a non-zero exit code`, with the type,
  message and traceback already discarded to a stream the host may not even be watching. A
  `SystemExit` also terminated the host process outright. `Execute` now uses the same
  `PyRun_String` path as `Evaluate`; the three internal helper-installation sites that had
  copied the pattern are fixed with it.
  ([#67](https://github.com/zcsizmadia/PyDotNet/issues/67))

### Documentation

- Corrected the NuGet badge, which reported the version of an unrelated package.
  ([#46](https://github.com/zcsizmadia/PyDotNet/pull/46))
- Recorded sub-interpreters and the outstanding smaller items on the roadmap.
  ([#56](https://github.com/zcsizmadia/PyDotNet/pull/56))
- The DataFrames coverage table and the `DataFrame` class summary listed filter/query,
  groupby/aggregate, merge/join, sort, describe and the CSV/Parquet write paths as gaps
  after they had been implemented. Both now match the code.
  ([#69](https://github.com/zcsizmadia/PyDotNet/issues/69))
- A [Hosting and dependency injection](docs/hosting.md) guide covering registration,
  configuration binding, startup and shutdown ordering, and the health check.
  ([#68](https://github.com/zcsizmadia/PyDotNet/issues/68))
- A [Callbacks](docs/callbacks.md) guide covering the argument rules, the exception mapping
  in both directions, and what holding the GIL means for a callback.
  ([#66](https://github.com/zcsizmadia/PyDotNet/issues/66))
- An [Exception handling](docs/exceptions.md) guide covering the typed exceptions, how MRO
  matching picks one, and how Python's two chaining mechanisms map onto `InnerException`.
  ([#67](https://github.com/zcsizmadia/PyDotNet/issues/67))
- The bug report template now asks for the diagnostics report rather than the
  single-line effective configuration, and `CONTRIBUTING.md` points at the doctor sample —
  both answer "which interpreter did you actually get?" without a round trip.
- The roadmap and the feature table now match what shipped: callbacks, typed exceptions,
  hosting integration, the diagnostics report and the DataFrame verbs moved out of
  "planned", and what genuinely remains — async callbacks, DataFrame reshaping — is listed
  in their place.

### Internal

- Test isolation: parallel tests no longer collide in the shared `__main__` namespace, and
  a cancellation test no longer assumes Python finishes unwinding a coroutine the moment
  .NET observes the cancellation. Both were intermittent failures.
  ([#50](https://github.com/zcsizmadia/PyDotNet/pull/50),
  [#54](https://github.com/zcsizmadia/PyDotNet/pull/54))
- The gated CI steps discover their test list instead of naming methods, so a test added to
  one of those classes can no longer run nowhere while CI stays green.
  ([#75](https://github.com/zcsizmadia/PyDotNet/issues/75))
- The `sys.path` fixture cleans up its temporary directories, claims its process so a local
  unfiltered run explains itself rather than failing confusingly, and shares one gate helper
  with its siblings — the four hand-written copies had drifted far enough that
  `PYDOTNET_TEST_SYSPATH=0` enabled the tests it looks like it disables.
  ([#74](https://github.com/zcsizmadia/PyDotNet/issues/74))

## [1.1.0] — 2026-08-23

### Added

- **Virtual environment support.** `VirtualEnvironmentPath` points PyDotNet at a venv so
  its packages are importable; `ProgramName` and `PythonHome` are the underlying
  primitives. Embedded Python otherwise takes `argv[0]` from the .NET host executable, so
  `sys.prefix` resolves against the base installation and nothing installed into the
  environment can be imported. ([#36](https://github.com/zcsizmadia/PyDotNet/issues/36))
- **Interpreter isolation.** `PyIsolationOptions` controls `isolated`, `use_environment`
  and `user_site_directory`, so the host application rather than the machine decides what
  Python can see. ([#37](https://github.com/zcsizmadia/PyDotNet/issues/37))
- Samples for both, and a
  [Virtual environments and isolation](docs/virtual-environments.md) guide.
- macOS (Apple Silicon) added to the CI matrix.

### Notes

- These settings are read once, during interpreter initialization, and cannot be changed
  afterwards in the same process.
- CPython does not validate them. Given a program name pointing at a missing interpreter it
  reports a fully configured environment in which every import fails, so PyDotNet checks
  the paths itself and throws rather than leaving an undiagnosable symptom.

## [1.0.0] — 2026-05-25

### Added

- Plugin packages: `PyDotNet.NumPy`, `PyDotNet.DataFrames`, `PyDotNet.Torch`,
  `PyDotNet.Matplotlib`.
- Precompiled code support, advanced async patterns, and expanded runtime hardening.

## [0.9.0] — 2026-05-22

- First release.

[Unreleased]: https://github.com/zcsizmadia/PyDotNet/compare/v2.0.0...HEAD
[2.0.0]: https://github.com/zcsizmadia/PyDotNet/compare/v1.4.0...v2.0.0
[1.4.0]: https://github.com/zcsizmadia/PyDotNet/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/zcsizmadia/PyDotNet/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/zcsizmadia/PyDotNet/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/zcsizmadia/PyDotNet/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/zcsizmadia/PyDotNet/compare/v0.9.0...v1.0.0
[0.9.0]: https://github.com/zcsizmadia/PyDotNet/releases/tag/v0.9.0
