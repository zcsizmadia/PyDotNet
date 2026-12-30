# PyDotNet.NumPy

A typed NumPy plugin for [PyDotNet](https://github.com/zcsizmadia/PyDotNet) — zero-copy interop between .NET memory and NumPy arrays via DLPack, with async reducers that exploit NumPy's GIL-free computation.

## Installation

```bash
dotnet add package PyDotNet.NumPy
```

NumPy must be installed in the active Python environment:

```bash
pip install numpy
```

## Quick start

```csharp
using PyDotNet.NumPy;
using PyDotNet.Runtime;

PyRuntime.Initialize(new PyRuntimeOptions { ReleaseGilAfterInit = true });

using var interp = PyRuntime.CreateInterpreter();
using var np     = NumpyModule.Import(interp);

// Create arrays
using var zeros = np.Zeros<float>(3, 4);        // 3×4 float32 zeros
using var ones  = np.Ones<double>(100);          // 100-element float64 ones

// Arithmetic operators
using var a = np.Arange<float>(0f, 6f, 1f);
using var b = np.Full<float>(new long[] { 6 }, 2f);
using var c = a * b + 1f;

// Reducers
double mean = ones.Mean();
double std  = ones.Std();

PyRuntime.Shutdown();
```

## Zero-copy interop

`FromMemory<T>` lends a .NET `Memory<T>` to NumPy without copying it. The array is writable and writes go straight to the .NET memory. The memory is lent through a `memoryview` that owns the pin (it's `array.base`), so it stays pinned for as long as NumPy refers to it, including views and Python references taken from the array after the `NdArray` is disposed, and is unpinned when the last of them is released.

```csharp
float[] prices = { 100f, 102f, 98f, 105f, 110f };
using var arr = np.FromMemory<float>(prices.AsMemory());

// Write-through: modifying the span updates the C# array
arr.AsSpan<float>()[0] = 99f;
Console.WriteLine(prices[0]);   // 99

// Changes to the C# array are immediately visible in NumPy
prices[4] = 115f;
Console.WriteLine(arr.Sum());   // 99 + 102 + 98 + 105 + 115 = 519
```

For read-only scenarios where the source is a temporary span, use `FromSpan<T>` (copies once):

```csharp
using var copy = np.FromSpan<double>(stackalloc double[] { 1.0, 2.0, 3.0 });
```

## Async reducers

NumPy releases the GIL inside many of its loops, reductions such as `sum` and `mean` among them. The async reducer methods run each reduction on the .NET thread pool, so reductions over several arrays can overlap. The `CancellationToken` only cancels a reduction that hasn't started yet; once running, it runs to completion.

```csharp
using var a = np.Random.Normal(new long[] { 1_000_000 });
using var b = np.Random.Normal(new long[] { 1_000_000 });
using var c = np.Random.Normal(new long[] { 1_000_000 });

// The three reductions can run at the same time
var means = await Task.WhenAll(a.MeanAsync(), b.MeanAsync(), c.MeanAsync());
```

## API reference

### `NumpyModule`

| Member | Description |
|--------|-------------|
| `static Import(PyInterpreter)` | Import `numpy` and return a new module wrapper. |
| `Zeros<T>(params long[] shape)` | Array of zeros, typed by `T`. |
| `Ones<T>(params long[] shape)` | Array of ones. |
| `Arange<T>(T start, T stop, T step)` | Evenly spaced range. |
| `LinSpace<T>(T start, T stop, long num)` | Linearly spaced values (endpoints inclusive). |
| `Eye<T>(long n)` | Identity matrix of size n×n. |
| `Full<T>(long[] shape, T fill)` | Array filled with a constant. |
| `FromMemory<T>(Memory<T>, long[] shape)` | **Zero-copy** — DLPack export, no allocation. |
| `FromMemory<T>(Memory<T>)` | Zero-copy 1-D shorthand. |

Element types: the .NET primitive numbers and `bool`, plus `Half` (float16) and `System.Numerics.Complex` (complex128), in both directions.
| `FromSpan<T>(ReadOnlySpan<T>, long[]?)` | Copies span then zero-copy wraps. |
| `Add / Subtract / Multiply / Divide` | Element-wise ufuncs. |
| `Abs / Sqrt / Square / Exp / Log` | Unary ufuncs. |
| `MatMul(a, b)` | Matrix multiplication (`numpy.matmul`). |
| `Stack(NdArray[], int axis)` | Stack along a new axis. |
| `Concatenate(NdArray[], int axis)` | Concatenate along an existing axis. |
| `ExpandDims(NdArray, int axis)` | Insert a new axis. |
| `AsContiguousArray(NdArray)` | Return C-contiguous copy if needed. |
| `Where(condition, x, y)` | Element-wise conditional selection (`numpy.where`). |
| `Log2(a)` / `Log10(a)` | Base-2 / base-10 logarithm. |
| `Power(a, exponent)` | Element-wise power (`numpy.power`). |
| `Clip(a, min, max)` | Module-level element-wise clamp. |
| `Sort(a)` | Returns sorted copy (last axis, `numpy.sort`). |
| `ArgSort(a)` | Returns sort-indices array (`numpy.argsort`). |
| `BroadcastTo(a, shape)` | Broadcast to `shape` without copying. The result is read-only: its `Shape` and `DType` can be read, but `AsSpan`/`ToArray` need a copy first (`AsContiguousArray`). |
| `Pad(a, before, after, mode)` | Pad all axes uniformly (`numpy.pad`). |
| `Unique(a)` | Sorted unique elements (`numpy.unique`). |
| `Tile(a, reps)` | Repeat array along each axis (`numpy.tile`). |
| `Random` | `NumpyRandom` sub-object. |
| `Linalg` | `NumpyLinalg` sub-object (below). |
| `Fft` | `NumpyFft` sub-object (below). |
| `Save(path, a)` / `Load(path)` | One array to and from a `.npy` file. `Load` refuses pickled object arrays (`allow_pickle=False`). |
| `Savez(path, arrays, compressed)` / `LoadNpz(path)` | Several named arrays to and from a `.npz` file. |

### `NdArray`

| Member | Description |
|--------|-------------|
| `Shape` | `IReadOnlyList<long>` — dimensions. |
| `Rank` | Number of dimensions. |
| `ElementCount` | Total element count. |
| `DType` | `NumpyDType` enum. |
| `IsOnGpu` | True for GPU arrays (CuPy etc.). |
| `IsContiguous` | True for C-contiguous layout. |
| `AsSpan<T>()` | **Zero-copy** read/write span (CPU, contiguous). |
| `AsReadOnlySpan<T>()` | Zero-copy read-only span. |
| `ToArray<T>()` | Copies to a new managed array, in logical (C) order; a strided view such as a slice or transpose is copied contiguously first. |
| `Reshape(params long[])` | Returns a view with new shape. |
| `Transpose()` | Axes transposed (typically non-contiguous). |
| `Flatten()` | 1-D C-contiguous copy. |
| `Squeeze()` | Remove all size-1 dimensions. |
| `Copy()` | C-contiguous copy. |
| `AsType(NumpyDType)` | Type-cast copy. |
| `Clip(min, max)` | Element-wise clamp. |
| `Dot(NdArray)` | Dot product. |
| `MatMul(NdArray)` | Matrix multiplication (`@`). |
| `SumAxis(int) / MeanAxis(int)` | Reduce along one axis (returns `NdArray`). |
| `VarAxis(int) / StdAxis(int)` | Variance / std deviation along one axis. |
| `SumAxis / MeanAxis / VarAxis / StdAxis(int axis, bool keepDims)` | The same, keeping the reduced axis as length 1 so the result broadcasts back, as in `a - a.MeanAxis(1, keepDims: true)`. |
| `MinAxis / MaxAxis(int axis, bool keepDims = false)` | Minimum / maximum along one axis. |
| `ArgMinAxis / ArgMaxAxis(int axis, bool keepDims = false)` | Positions of the minimum / maximum within that axis, as int64. |
| `Sum / Mean / Std / Var / Min / Max` | Scalar reducers. |
| `Sum<T>()` | The sum as `T` (`a.sum().item()`), exact for an int64 array past 2^53, where `Sum()` rounds through `double`. |
| `ArgMin() / ArgMax()` | Flat index of minimum / maximum element. |
| `ArgSort()` | Indices that would sort the array (last axis). |
| `Sorted()` | Returns a sorted copy (does not mutate). |
| `Cumsum() / Cumprod()` | Cumulative sum / product (flattened). |
| `CumsumAxis(int) / CumprodAxis(int)` | Cumulative sum / product along one axis, keeping the shape. |
| `Round(int decimals)` | Element-wise rounding. |
| `Fill(double value)` | In-place fill with a constant. |
| `SumAsync / MeanAsync / StdAsync / MinAsync / MaxAsync` | Async thread-pool reducers. |
| `+  −  ×  /` | Element-wise operators (NdArray and scalar). |
| `Greater`, `GreaterOrEqual`, `Less`, `LessOrEqual`, `Equal`, `NotEqual` | Element-wise comparison with an array or a scalar; returns a `bool` array (a mask). Named methods, because C# `==` on a class means reference equality. |
| `&  \|  ~` (`BitwiseAnd`, `BitwiseOr`, `OnesComplement`) | Combine masks: logical on `bool`, bitwise on integers. |
| `Any()` / `All()` / `CountNonzero()` | Whether any / every element is true, and how many are. |
| `Select(mask)` | `a[mask]`: the selected elements as a new 1-D array. |
| `Slice(params Range[])` | `a[1:3, :, -2:]` as `a.Slice(1..3, .., ^2..)`: a view sharing memory with `a`, one range per leading axis. Ranges follow .NET rules, so one outside its axis throws rather than being clamped. |
| `Take(indices, axis?)` | `a.take(...)`: elements by position, repeats and negatives allowed, flat or along an axis. |
| `GetItem<T>(params long[])` / `SetItem<T>(value, params long[])` | One element, one position per axis (`a[i, j]`); negatives count from the end. |
| `SetWhere(mask, value)` | `a[mask] = value`, in place. |
| `AsPyObject()` | Access the raw `PyObject` for advanced interop. |
| `static FromPyObject(PyObject)` | Wraps an ndarray returned by raw Python calls, taking its own reference. |
| `ToString()` | NumPy's repr, such as `array([0., 1., 2.])`. |

### `NumpyRandom`

Accessed via `NumpyModule.Random`.

| Member | Description |
|--------|-------------|
| `Seed(int)` | Set the random seed. |
| `Normal(shape, loc, scale)` | Normal distribution. |
| `Uniform(shape, low, high)` | Uniform distribution. |
| `Integers(low, high, shape)` | Random integers. |
| `Standard(shape)` | Standard normal (μ=0, σ=1). |
| `Exponential(shape, scale)` | Exponential distribution. |
| `Poisson(shape, lam)` | Poisson distribution. |
| `Choice(n, shape, replace)` | Random samples from `arange(n)`. |
| `Permutation(n)` | Random permutation of `[0, n)`. |
| `CreateGenerator(seed?)` | An independent `NumpyRandomGenerator` (below). |

These draw from NumPy's legacy global state, shared by everything in the process. For
reproducible results under concurrency, use a generator.

### `NumpyRandomGenerator`

`numpy.random.default_rng(seed)`: NumPy's recommended API. Each generator has its own state,
so a seeded one gives the same draws whatever else is drawing. It isn't safe to share across
threads at once; give each thread its own. Dispose it when done.

```csharp
using var rng = np.Random.CreateGenerator(seed: 42);
using var noise = rng.Normal([1000], loc: 0, scale: 0.1);
using var dice  = rng.Integers(1, 6, [10], NumpyDType.Int32, endpoint: true);
rng.Shuffle(samples);   // in place
```

| Member | Description |
|--------|-------------|
| `Normal(shape, loc, scale)` / `Uniform(shape, low, high)` / `Random(shape)` | Normal, uniform, and [0, 1) floats. |
| `Integers(low, high, shape, dtype, endpoint)` | Integers of an integer dtype; `endpoint` includes `high`. |
| `Choice(n, shape, replace)` / `Permutation(n)` | Samples from, or a shuffle of, `[0, n)`. |
| `Shuffle(NdArray)` | Shuffles along the first axis, in place. |

### `NumpyLinalg`

Accessed via `NumpyModule.Linalg`. A `LinAlgError` (a singular matrix, a decomposition that
doesn't converge) is thrown as `NumpyLinAlgException`, with the Python exception inside.

| Member | `numpy.linalg` | Returns |
|--------|----------------|---------|
| `Inv(a)` | `inv` | The inverse. |
| `Solve(a, b)` | `solve` | `x` with `a @ x = b`. |
| `Det(a)` / `Norm(a)` | `det` / `norm` | `double`. |
| `Eigh(a)` | `eigh` | `(Values, Vectors)` of a symmetric matrix, values ascending. |
| `Eig(a)` | `eig` | `(Values, Vectors)`; complex for a general matrix, read with `ToArray<Complex>()`. |
| `Svd(a)` | `svd(full_matrices=False)` | `(U, S, Vh)`, `S` descending. |
| `Qr(a)` | `qr` | `(Q, R)`. |
| `Lstsq(a, b)` | `lstsq(rcond=None)` | `(Solution, Rank)`. |

### `NumpyFft`

Accessed via `NumpyModule.Fft`. Transforms return complex128 arrays; read them with `ToArray<Complex>()`.

| Member | `numpy.fft` | Returns |
|--------|-------------|---------|
| `Fft(a, n?)` / `Ifft(a, n?)` | `fft` / `ifft` | The transform along the last axis; `n` cuts or zero-pads the input. |
| `Rfft(a, n?)` | `rfft` | The non-negative frequencies of a real input, `n / 2 + 1` values. |
| `Irfft(a, n?)` | `irfft` | Real output; pass the original length as `n`, or an odd length comes back one short. |
| `FftFreq(n, sampleSpacing = 1)` / `RfftFreq(...)` | `fftfreq` / `rfftfreq` | The frequency of each output, in cycles per unit of `sampleSpacing`. |

```csharp
using var signal = np.FromMemory<double>(samples.AsMemory());
using var spectrum = np.Fft.Rfft(signal);
using var freqs = np.Fft.RfftFreq(samples.Length, sampleSpacing: 1.0 / sampleRate);
Complex[] bins = spectrum.ToArray<Complex>();
double[] hz = freqs.ToArray<double>();
```

## Real-world examples

### Portfolio statistics

```csharp
double[] dailyReturns = GetDailyReturns();
using var ret = np.FromMemory<double>(dailyReturns.AsMemory());

var annReturn = ret.Mean() * 252.0;
var annVol    = ret.Std()  * Math.Sqrt(252.0);
var sharpe    = annReturn / annVol;
```

### Matrix chain (A @ B + bias)

```csharp
using var A    = np.Random.Normal(new long[] { 128, 256 });
using var B    = np.Random.Normal(new long[] { 256, 64 });
using var bias = np.Zeros<double>(128, 64);

using var AB = np.MatMul(A, B);
using var C  = AB + bias;
```

### Z-score normalisation

```csharp
using var data = np.Random.Normal(new long[] { 100_000 }, loc: 50.0, scale: 15.0);
using var z    = (data - data.Mean()) / data.Std();
// z is now standardised: mean ≈ 0, std ≈ 1
```

### Masks: filter and clip

```csharp
using var prices = np.FromSpan<double>(new[] { 12.0, -1, 30, 7, 55 });

using var valid = prices.Greater(0);
using var cheap = prices.Less(20);
using var both  = valid & cheap;

int n = (int)both.CountNonzero();          // 2
using var picked = prices.Select(both);     // [12, 7]

using var negative = ~valid;
prices.SetWhere(negative, 0);               // [12, 0, 30, 7, 55], in place
```

### Parallel async reductions

```csharp
var batches = Enumerable.Range(0, 8)
    .Select(_ => np.Random.Normal(new long[] { 500_000 }))
    .ToArray();
try
{
    var means = await Task.WhenAll(batches.Select(b => b.MeanAsync()));
}
finally
{
    foreach (var b in batches) { b.Dispose(); }
}
```

## Lifetime and disposal

All `NdArray` objects returned by `NumpyModule` and arithmetic operators are owned by the caller and must be disposed:

```csharp
using var a = np.Zeros<float>(1000);   // ✅ owned, will be disposed
var b = np.Ones<float>(1000);          // ⚠ must call b.Dispose() manually
```

For zero-copy arrays created with `FromMemory<T>`, the C# backing memory must remain valid until the `NdArray` is disposed AND the Python GC has collected the internal capsule. In practice, this means keep the backing array alive as long as the `NdArray` is in scope.

## Notes

- Requires NumPy ≥ 1.22 (DLPack protocol support).
- GPU arrays (CuPy, JAX) are supported for Python-level operations; `AsSpan<T>` requires CPU arrays.
- `Transpose()` and `Slice(...)` return non-contiguous views. `AsSpan<T>` refuses them; call `Copy()` or `Flatten()` first. `ToArray<T>` copies them correctly as is.
