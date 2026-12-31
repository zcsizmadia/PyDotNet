# PyDotNet.Torch

A typed PyTorch plugin for [PyDotNet](https://github.com/zcsizmadia/PyDotNet) — autograd, device movement, and zero-copy DLPack interop for `torch.Tensor` from .NET.

## Installation

```bash
dotnet add package PyDotNet.Torch
```

PyTorch must be installed in the active Python environment:

```bash
pip install torch
```

## Quick start

```csharp
using PyDotNet.Torch;
using PyDotNet.Runtime;
using PyDotNet.Types;

PyRuntime.Initialize(new PyRuntimeOptions { ReleaseGilAfterInit = true });

using var interp = PyRuntime.CreateInterpreter();

// Create tensors
using var a = PyTorchTensor.Ones(interp,  new[] { 3, 4 });
using var b = PyTorchTensor.Zeros(interp, new[] { 3, 4 });

// Arithmetic
using var c = a + b;
using var d = a * 2f + b;

// Shape ops
using var flat = a.Reshape(12);      // 1-D view
using var col  = flat.Unsqueeze(1);  // (12, 1)

// Reductions
using var mean = a.Mean();
using var sum  = a.Sum(dim: 1);

PyRuntime.Shutdown();
```

## Zero-copy interop

### `FromArray<T>` — .NET array → torch tensor

`FromArray<T>` pins the source array and hands a DLPack capsule to `torch.from_dlpack`. No data is copied — the tensor shares the same memory as the .NET array. The pin is released when torch frees the tensor's storage: when this tensor and every view of it are gone.

```csharp
float[] weights = new float[3 * 4];
Random.Shared.NextBytes(MemoryMarshal.AsBytes(weights.AsSpan()));

using var tensor = PyTorchTensor.FromArray(interp, weights, new[] { 3, 4 });
// tensor.Shape → [3, 4], tensor.Device → Cpu, tensor.DataType → Float32
```

### `FromMemory<T>` — any .NET memory → torch tensor

`FromMemory<T>(interp, Memory<T>, params long[] shape)` does the same for any `Memory<T>`, such as a slice of a larger buffer, a pooled array or memory from a `MemoryManager<T>`. Torch reads and writes it in place. An empty shape gives a 0-d tensor of one element.

```csharp
float[] frame = ArrayPool<float>.Shared.Rent(3 * 224 * 224);
using (var input = PyTorchTensor.FromMemory(interp, frame.AsMemory(0, 3 * 224 * 224), 1, 3, 224, 224))
using (var output = model.Forward(input))
{
    // ...
}
// Only now: no tensor or view refers to the buffer any more.
ArrayPool<float>.Shared.Return(frame);
```

> **Warning:** the memory stays pinned and in use until torch frees the last tensor or view over it, which can outlive the `PyTorchTensor` you disposed: a view kept by a model or a Python variable keeps it alive. Don't return a pooled buffer, or reuse the memory, while anything may still alias it. `Clone()` gives a tensor with its own storage.

### `ToDLPack()` — tensor → `DLPackTensor`

Export a CPU tensor back to a `DLPackTensor` (zero-copy). The tensor must not have `requires_grad = true`; call `Detach()` first if needed.

```csharp
using var dlpack = tensor.ToDLPack();
ReadOnlySpan<float> span = dlpack.AsReadOnlySpan<float>();
```

### `AsTensorBuffer()` — buffer protocol

`AsTensorBuffer()` acquires a `PyBuffer` from the tensor via `detach().numpy()` (zero-copy for contiguous CPU tensors). Use this when you need `Span<T>` access to tensor data in-place.

```csharp
using var buf = tensor.AsTensorBuffer(writable: true);
Span<float> span = buf.AsSpan<float>();
span.Fill(0f);  // writes directly into the tensor's storage
```

### `ToArray<T>` — managed copy

When you just need a snapshot of the data:

```csharp
float[] data = tensor.ToArray<float>();
```

If `RequiresGrad` is `true`, the tensor is detached automatically before copying.

### `CopyTo<T>(Span<T>)` — copy into memory you own

`CopyTo` writes the elements into an existing span, in row-major order, so a hot loop can reuse one buffer instead of allocating an array per call. A GPU tensor is copied to the CPU first, a strided view (such as a transpose) is made contiguous first, and a grad-tracking tensor is detached. The span must hold at least `ElementCount` elements, and `T` must match the dtype's element size.

```csharp
var scores = new float[1000];
logits.CopyTo<float>(scores);
```

## Autograd

```csharp
using var x = PyTorchTensor.Ones(interp, new[] { 3 }, requiresGrad: true);
using var y = x * x;           // y = x²
using var z = y.Sum();         // scalar
z.Backward();                  // ∂z/∂x = 2x

using var grad = x.Grad!;      // grad.Shape == [3]
float[] g = grad.ToArray<float>();
// g == [2, 2, 2]
```

`Backward()` propagates gradients from a scalar tensor. `Grad` returns `null` until `Backward()` has been called on a downstream scalar. `HasGrad` is a cheaper check that avoids constructing the gradient tensor object.

## Running a model

`TorchModel` loads a trained model and runs it.

```csharp
using var model = TorchModel.LoadExported(interp, "model.pt2", device: TorchDevice.GetDefaultDevice(interp));
using var input  = PyTorchTensor.FromArray(interp, pixels, [1, 3, 224, 224]);
using var logits = model.Forward(input);
```

Ways to get one:

| Member | What it loads |
|---|---|
| `TorchModel.LoadExported(interp, path, device?)` | A `torch.export` program saved with `torch.export.save` (`.pt2`), PyTorch's deployment format. Its train/eval behaviour is fixed at export time, so export from a model in eval mode; `Eval()` isn't supported on it. |
| `TorchModel.LoadTorchScript(interp, path, device?)` | A TorchScript file, on torch versions that still have `torch.jit.load`. TorchScript has been removed from current torch (2.16 has no `torch.jit.load`); there this throws `NotSupportedException`. Re-export the model with `torch.export`. |
| `TorchModel.FromPyObject(module)` | A `torch.nn.Module` built in Python, such as one from a model library. Follow it with `LoadStateDict(path)` or `LoadSafetensors(path)` to load weights, and `Eval()` to switch dropout and batch norm to inference behaviour. |

Loading weights into a module:

- **`LoadStateDict(path, strict)`** uses `torch.load(path, weights_only=True)`, which refuses
  pickled code.
- **`LoadSafetensors(path, strict)`** reads a `.safetensors` file through
  `safetensors.torch.load_model`, which also restores weights that `save_model` stored only once
  because they were tied. It needs the `safetensors` package (`pip install safetensors`), and
  throws `PyModuleNotFoundError` without it.

Neither format can run code, so an untrusted weights file is safe to load with either. With
`strict: false`, keys the module doesn't have, and parameters the file lacks, are ignored.

`TorchSafetensors` reads and writes the format's named tensors directly:

```csharp
var tensors = TorchSafetensors.Load(interp, "embeddings.safetensors", device: "cuda");
using var table = tensors["embeddings"];

TorchSafetensors.Save(interp, "out.safetensors",
    new Dictionary<string, PyTorchTensor> { ["embeddings"] = table },
    metadata: new Dictionary<string, string> { ["format"] = "pt" });
```

Dispose every loaded tensor. `Save` needs contiguous tensors that don't share memory, as
`safetensors` itself does.

Running it:

| Member | Returns |
|---|---|
| `Forward(params PyTorchTensor[])` | The single tensor output; throws `InvalidOperationException` if the model returns something else. |
| `ForwardMany(...)` | The tensors of a tuple or list output, in order. |
| `ForwardDict(...)` | The tensors of a dict output, by key. |
| `Call(params object?[])` | The raw result, for any other output or non-tensor arguments. |
| `To(device)` / `Eval()` | Move the model; switch to inference behaviour. Both return the model. |

Each forward pass runs inside `torch.inference_mode()` by default, entered and exited within
the call, so no autograd graph is recorded. Tensors from it can't be used in autograd later;
set `UseInferenceMode = false` if you need that. Dispose the model and every tensor it
returns: GPU memory is released only when they are disposed or collected.

### Batching requests

A server that runs one forward pass per request leaves most of the model's throughput unused: a pass over 32 examples costs little more than over one. `TorchBatcher` collects single-example requests from concurrent callers and runs them together:

```csharp
await using var batcher = new TorchBatcher(interp, model, new TorchBatcherOptions
{
    MaxBatchSize = 64,                          // default 32
    MaxDelay = TimeSpan.FromMilliseconds(5),    // default 5 ms
});

// In each request:
using var input = PyTorchTensor.FromArray(interp, pixels, [3, 224, 224]);
using var logits = await batcher.InferAsync(input, cancellationToken);
```

- **Shapes.** Each request is one example, without the batch dimension. A batch stacks requests of the same shape along a new first dimension. The model must return a tensor whose first dimension is the batch, and each caller gets its row. A request of a different shape waits for the next batch rather than failing the current one.
- **When a batch runs.** When it is full, or `MaxDelay` after its first request arrived: `MaxDelay` is the most latency batching adds. Batches run one at a time, in `torch.inference_mode()`. If the forward pass throws, every request in that batch fails with the exception.
- **Back-pressure.** At most `Capacity` requests (default 1024) wait to be batched; beyond that, `InferAsync` waits for room.
- **Ownership.** The batcher holds its own reference to each input until its batch has run, so the caller may dispose the input as soon as its task completes or is cancelled. The returned row is the caller's to dispose. Cancelling a request that hasn't run yet drops it; one already running is computed and its result discarded.
- **Shutdown.** Disposing the batcher runs what's queued, then refuses new requests. The model stays the caller's.

### Scopes

`TorchScope` holds a torch mode for a block of your own tensor code:

```csharp
using (TorchScope.NoGrad(interp)) { /* no autograd graph */ }
using (TorchScope.InferenceMode(interp)) { /* no_grad, with less bookkeeping */ }
using (TorchScope.Autocast(interp, "cuda", TensorDataType.Float16)) { /* mixed precision */ }
```

Torch keeps these modes per thread. A scope affects only the thread that created it and must
be disposed on that thread, so don't `await` inside its `using` block; disposing on another
thread throws `InvalidOperationException`.

### Devices

| `TorchDevice` member | Description |
|---|---|
| `IsCudaAvailable(interp)` / `CudaDeviceCount(interp)` | CUDA GPUs. |
| `IsMpsAvailable(interp)` | Apple's Metal backend. |
| `GetDefaultDevice(interp)` | `cuda`, then `mps`, then `cpu`. |
| `Synchronize(interp)` | Wait for queued CUDA work, for timing. |
| `EmptyCache(interp)` | Return cached, unused GPU memory to the driver; dispose tensors first. |
| `CudaMemoryAllocated(interp, device)` / `CudaMemoryReserved(...)` | Bytes in live tensors / held by the caching allocator. |

Without CUDA, the CUDA members report `false` or zero and the housekeeping calls do nothing,
so the same code runs on CPU-only machines.

The factories take a device, so a tensor can start out where it's used:

```csharp
var device = TorchDevice.GetDefaultDevice(interp);              // "cuda", "mps" or "cpu"
using var noise = PyTorchTensor.Zeros(interp, [64, 128], device);
using var input = PyTorchTensor.FromArray(interp, pixels, [1, 3, 224, 224], device);
```

`FromArray` with `"cpu"` is the zero-copy tensor over the array. With any other device, the
data is copied there, and the array is free to reuse as soon as the call returns.

## API reference

### `PyTorchTensor`

All methods return a **new** `PyTorchTensor` (owned reference, `IDisposable`) unless stated otherwise.

#### Metadata

| Member | Type | Description |
|--------|------|-------------|
| `Shape` | `IReadOnlyList<long>` | Tensor dimensions. |
| `Rank` | `int` | Number of dimensions. |
| `ElementCount` | `long` | Total number of elements. |
| `DataType` | `TensorDataType` | Element type (`Float32`, `Float64`, `Int32`, `Int64`, …). |
| `Device` | `TensorDevice` | Compute device (`Cpu`, `Cuda`). |

#### Autograd

| Member | Description |
|--------|-------------|
| `RequiresGrad` | Gets or sets gradient tracking. |
| `HasGrad` | `true` after `Backward()` has been called on a downstream scalar. |
| `Grad` | Returns the accumulated gradient tensor, or `null`. |
| `Backward()` | Runs back-propagation (scalar tensors only). |
| `Detach()` | New tensor detached from the autograd graph (shared storage). |

#### Device movement

| Member | Description |
|--------|-------------|
| `To(string device)` | Copy to named device (`"cpu"`, `"cuda"`, `"cuda:0"`). |
| `Cpu()` | Copy to CPU. |
| `Cuda(int deviceIndex = 0)` | Copy to CUDA device. |

#### Arithmetic

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `Add(other)` / `+` | `a + b` | Element-wise addition. |
| `Subtract(other)` / `-` | `a - b` | Element-wise subtraction. |
| `Multiply(other)` / `*` | `a * b` | Element-wise multiplication. |
| `Divide(other)` / `/` | `a / b` | Element-wise true division. |
| `Add(double)`, `Subtract(double)`, `Multiply(double)`, `Divide(double)` | `a + 2` … | With a scalar; the operators also take a scalar on either side (`2 * a`, `1 - a`). |
| `MatMul(other)` | `a @ b` | Matrix multiplication (C# has no `@` operator). |
| `Negate()` / unary `-` | `-a` | Negates all elements. |

Every operator returns a new tensor the caller owns. In an expression such as `a * 2f + b`
the intermediate `a * 2f` is released by its finalizer; in a hot loop, assign and dispose
intermediates yourself.

#### Shape

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `Reshape(params int[])` | `reshape(...)` | New shape (may copy if non-contiguous). |
| `View(params int[])` | `view(...)` | New shape; tensor must be contiguous. |
| `Transpose(int, int)` | `transpose(d0, d1)` | Swap two dimensions. |
| `Transposed` | `.T` | 2-D transpose (rank-2 only). |
| `Squeeze()` | `squeeze()` | Remove all size-1 dimensions. |
| `Squeeze(int)` | `squeeze(dim)` | Remove specified size-1 dimension. |
| `Unsqueeze(int)` | `unsqueeze(dim)` | Insert a size-1 dimension. |
| `Permute(params int[] dims)` | `permute(dims)` | Permute tensor dimensions in the specified order. |
| `Flatten()` | `flatten()` | Flatten to a 1-D tensor. |
| `Clone()` | `clone()` | Deep copy with its own storage. |
| `Contiguous()` | `contiguous()` | Return a C-contiguous tensor (copies if needed). |

#### Reductions

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `Mean()` | `mean()` | Mean of all elements. |
| `Mean(int dim)` | `mean(dim)` | Mean along one dimension. |
| `Sum()` | `sum()` | Sum of all elements. |
| `Sum(int dim)` | `sum(dim)` | Sum along one dimension. |
| `Min()` | `min()` | Minimum of all elements (0-D tensor). |
| `Min(int dim)` | `min(dim).values` | Minimum values along `dim`, which is removed from the shape. |
| `MinWithIndices(int dim)` | `min(dim)` | `(Values, Indices)` along `dim`; dispose both. |
| `Max()` | `max()` | Maximum of all elements (0-D tensor). |
| `Max(int dim)` | `max(dim).values` | Maximum values along `dim`, which is removed from the shape. |
| `MaxWithIndices(int dim)` | `max(dim)` | `(Values, Indices)` along `dim`; dispose both. |
| `ArgMin(int dim)` | `argmin(dim)` | Indices of the minimums along `dim`, which is removed from the shape. |
| `ArgMax(int dim)` | `argmax(dim)` | Indices of the maximums along `dim`, which is removed from the shape. |
| `Var()` | `var()` | Variance of all elements (Bessel-corrected, ddof=1). |
| `Std()` | `std()` | Standard deviation of all elements. |
| `Norm(float p = 2f)` | `norm(p)` | Lp norm of all elements. |

#### Element-wise math

| Member | Python equivalent |
|--------|-------------------|
| `Abs()` | `abs()` |
| `Exp()` | `exp()` |
| `Log()` | `log()` |
| `Log2()` | `log2()` |
| `Log10()` | `log10()` |
| `Sqrt()` | `sqrt()` |
| `Pow(double exponent)` | `pow(exp)` |
| `Clamp(double min, double max)` | `clamp(min, max)` |

#### Activations

| Member | Python equivalent |
|--------|-------------------|
| `Relu()` | `relu()` |
| `Sigmoid()` | `sigmoid()` |
| `Tanh()` | `tanh()` |
| `Softmax(int dim)` | `softmax(dim)` |

#### dtype conversion

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `ToDtype(TensorDataType)` | `to(dtype)` | Converts to any `TensorDataType`. |
| `Half()` | `half()` | Converts to `float16`. |

#### Comparisons

Named methods rather than operators, because C# `==` on a class means reference equality.
Each takes a `double` or another tensor and returns a `bool` tensor.

| Member | Python equivalent |
|--------|-------------------|
| `Greater` / `GreaterOrEqual` | `gt` / `ge` |
| `Less` / `LessOrEqual` | `lt` / `le` |
| `Equal` / `NotEqual` | `eq` / `ne` |

#### Indexing

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `this[params Range[]]` / `Slice(params Range[])` | `t[1:3, :, -2:]` | `t[1..3, .., ^2..]`: one range per leading dimension; a view. Ranges outside a dimension throw instead of clamping. |
| `Narrow(dim, start, length)` | `narrow(...)`, `t[:, a:b]` | A slice along one dimension; a view. |
| `Select(dim, index)` | `select(...)`, `t[i]` | One entry along `dim`, which is removed; a view. |
| `IndexSelect(dim, indices)` | `index_select(...)` | The entries at a 1-D integer tensor of indices; a copy. |
| `Gather(dim, index)` | `gather(...)` | Values along `dim` at an integer tensor of the same rank. |
| `MaskedSelect(mask)` | `masked_select(...)`, `t[mask]` | The elements where a `bool` mask is true, as 1-D. |
| `TopK(k, dim = -1, largest = true)` | `topk(...)` | `(Values, Indices)` of the `k` largest or smallest, sorted; dispose both. |
| `PyTorchTensor.Where(condition, x, y)` | `torch.where(...)` | `x` where the condition holds, else `y`. |

#### Data access

| Member | Description |
|--------|-------------|
| `Item<T>()` | Extracts the scalar value from a 0-D tensor. Use after `Min()`, `Max()`, `Var()`, `Std()`, `Norm()`, `ArgMin()`, `ArgMax()`. |
| `ToArray<T>()` | Copies all elements to a managed array. |
| `ToDLPack()` | Zero-copy `DLPackTensor` (CPU, no grad). |
| `AsTensorBuffer(bool writable)` | Zero-copy `PyBuffer` via `detach().numpy()` (CPU only). |

#### Factory methods

All factory methods are `static` and return a new owned tensor.

| Member | Python equivalent | Description |
|--------|-------------------|-------------|
| `Zeros(interp, shape, dtype, requiresGrad)` | `torch.zeros(...)` | Tensor of zeros. |
| `Ones(interp, shape, dtype, requiresGrad)` | `torch.ones(...)` | Tensor of ones. |
| `Empty(interp, shape, dtype, requiresGrad)` | `torch.empty(...)` | Uninitialized tensor. |
| `Full(interp, shape, fillValue, dtype)` | `torch.full(...)` | Constant-filled tensor. |
| `Arange(interp, start, end, step)` | `torch.arange(...)` | Range tensor with given step (`float`). |
| `Arange(interp, end)` | `torch.arange(end)` | `int64` tensor `[0, end)`. |
| `Arange(interp, start, end, step, dtype)` | `torch.arange(..., dtype=)` | Integer range with an explicit dtype; required so `Arange(interp, 0, 10)` stays `float32`. |
| `Linspace(interp, start, end, steps)` | `torch.linspace(...)` | Linearly spaced tensor with `steps` elements. |
| `Cat(interp, tensors[], dim)` | `torch.cat(...)` | Concatenate tensors along an existing dimension. |
| `Stack(interp, tensors[], dim)` | `torch.stack(...)` | Stack tensors along a new dimension. |
| `FromArray<T>(interp, data, shape)` | `torch.from_dlpack(...)` | Zero-copy from .NET array via DLPack. |
| `FromMemory<T>(interp, memory, params shape)` | `torch.from_dlpack(...)` | Zero-copy from any `Memory<T>`; see the pooled-buffer warning above. |
| `From(PyObject)` | — | Wraps an existing Python `torch.Tensor` object. |

`Zeros`, `Ones`, `Empty`, `Full`, `Arange`, `Linspace` and `FromArray` each have an overload
taking a `string device` (`"cpu"`, `"cuda"`, `"cuda:1"`, `"mps"`) after the shape or range,
such as `Zeros(interp, shape, "cuda", dtype)` or `Arange(interp, 0, 10, 1, dtype, "cuda")`. The
factories allocate directly on the device rather than on the CPU and then copying. See
[Devices](#devices).

### `TensorDataType`

| Value | `torch` dtype |
|-------|---------------|
| `Float16` | `torch.float16`; read and write it as `System.Half` in `FromArray`, `ToArray` and `Item`. |
| `BFloat16` | `torch.bfloat16`. .NET has no bfloat16 type, so convert with `ToDtype(TensorDataType.Float32)` to read the values. |
| `Float32` | `torch.float32` |
| `Float64` | `torch.float64` |
| `Int8` | `torch.int8` |
| `Int16` | `torch.int16` |
| `Int32` | `torch.int32` |
| `Int64` | `torch.int64` |
| `UInt8` | `torch.uint8` |
| `UInt16` | `torch.uint16` |
| `UInt32` | `torch.uint32` |
| `UInt64` | `torch.uint64` |
| `Bool` | `torch.bool` |
| `Complex64` | `torch.complex64` |
| `Complex128` | `torch.complex128` |
| `Unknown` | anything else |

`ToArray<T>` and span access check that `T` is as wide as the tensor's elements, and throw
`InvalidOperationException` otherwise: read a float32 tensor as `float`, not `double`.

### `TensorDevice`

| Value | Description |
|-------|-------------|
| `Cpu` | Host memory. |
| `Cuda` | NVIDIA GPU memory. |
| `Metal` | Apple GPU memory (`mps`). |
| `Unknown` | Any other device. |

## Python API coverage

~70 of the ~700 methods on `torch.Tensor` are wrapped.

**Notable gaps:** a `tensor[i, j]` indexer and strided slices, in-place (`_`-suffixed) variants, `scatter`, model loading and inference, bfloat16, and sparse tensor operations.

## Supported frameworks

`net10.0` · `net11.0`
