# Exporting C# classes to Python

The rest of PyDotNet calls Python from .NET. This page covers the other direction: a
Python process loading .NET and calling C# classes you have marked for it (reverse hosting,
[#105](https://github.com/zcsizmadia/PyDotNet/issues/105)). The Python side is the
`pydotnet-host` package, imported as `pydotnet`:

```bash
pip install pydotnet-host
```

It is a `py3-none-any` wheel, published to PyPI and attached to each GitHub release, and
needs .NET 10 or later installed. See
[python/README.md](https://github.com/zcsizmadia/PyDotNet/blob/main/python/README.md) for how
it finds .NET and binds to the interpreter.

## What this is not

Reverse hosting exports the C# you name at build time, and nothing else. "Use any .NET from
Python" is three different problems, and this is only the first:

| | What it means | Supported |
|---|---|---|
| **L1: explicit export** | Types named at build time, yours (`[PyExport]`) or a dependency's (`[assembly: PyExport(typeof(T))]`) | Yes: this page |
| **L2: assembly load** | `clr.AddReference` on an assembly found at run time, with reflection over whatever it holds | No |
| **L3: full parity** | L2 plus namespace imports, open generics, and subclassing .NET types from Python | No |

Because the set of types is closed at build time, the generator can give them a designed
Python API (snake_case, keyword arguments, docstrings, `.pyi` stubs) and the path stays
NativeAOT-compatible. If you need L2 or L3, use
[`pythonnet`](https://github.com/pythonnet/pythonnet), which has done them well for years.

The runtime a Python process loads is `PyDotNet` alone. That includes the core
`PyDotNet.DataFrames` *namespace* (`ArrowExport`, `ArrowInterface`, `PyArrowBridge`), which
ships inside the `PyDotNet` package, but not the `PyDotNet.DataFrames` *package* (the pandas
and Polars wrappers), nor PyDotNet.Extensions.Hosting or the other plugins; a build check
keeps it that way. Packages an exported library references itself load from its own folder
(see [Libraries with NuGet dependencies](#libraries-with-nuget-dependencies)); for Arrow data
in exported methods, that is PyDotNet.Arrow (see [Arrow tables](#arrow-tables)).

## Marking a class

```csharp
using PyDotNet.Exports;

[assembly: PyModule("calc")]

/// <summary>A running total.</summary>
[PyExport]
public sealed class Calculator(double start = 0)
{
    public const int MaxDigits = 15;

    /// <summary>The current total.</summary>
    public double Total { get; set; } = start;

    /// <summary>Adds <paramref name="value"/> to the total.</summary>
    public double Add(double value) => Total += value;

    public async Task<double> AddLaterAsync(double value, CancellationToken cancellationToken = default)
    {
        await Task.Delay(100, cancellationToken);
        return Add(value);
    }

    public static Calculator Zero() => new();

    public override string ToString() => $"Calculator({Total})";
}
```

Referencing the PyDotNet package is all the setup there is. The package carries a source
generator, which projects the class when the assembly builds. It decides each member's
Python name, signature and types at build time, and nothing reflects over the class at
run time.

From Python:

```python
import asyncio
import pydotnet

calc = pydotnet.load("bin/Release/net11.0/Calc.dll")   # the module the assembly exports
from calc import Calculator                              # also importable by name now

c = Calculator(10)
c.add(5)                    # 15.0
c.add(value=1)              # keyword arguments use the parameter names
c.total = 2                 # properties are Python properties
Calculator.MAX_DIGITS       # 15
str(c)                      # 'Calculator(2)'
asyncio.run(c.add_later_async(1))   # async methods are awaitable
```

## What is projected

| C# | Python |
|---|---|
| The class | A class of the same name in the assembly's module, or the `[PyName]` |
| Its public constructor | `Class(...)`. Without one, Python cannot construct the class |
| Instance and static methods | Methods and static methods, in `snake_case` |
| Instance properties and fields | Properties. Read-only when there is no public setter, or it is `init` |
| `const` fields | Class attributes in `UPPER_SNAKE_CASE` |
| A `ToString()` override | `__str__` |
| `Equals` / `GetHashCode` | `==` and `hash()`, which is why records compare by value |
| XML doc comment `<summary>` | The docstring |
| Default parameter values | Python defaults |
| A trailing `CancellationToken` | Not a Python parameter. Cancelled when the awaiting Python task is |

Parameter and return types are the ones PyDotNet already converts:

- numbers, `string`, `bool`, `decimal`, `BigInteger` and `Complex`;
- dates and times, and `Guid`;
- `byte[]` and arrays;
- `List<T>` and its interfaces;
- string-keyed and other dictionaries (as return values);
- value tuples;
- `Nullable<T>`;
- `PyObject` and `object`;
- `Task` and `ValueTask`;
- other exported classes;
- anything else, as an opaque handle (below).

An exported instance returned to Python is wrapped in its Python class. Passed back, it
is the same .NET object again.

The module's name comes from `[assembly: PyModule("...")]`. Without the attribute, it is
the assembly name in lower case, with `.` and `-` replaced by `_`.

## What is refused, at build time

Each of these is a build error that names the member. Nothing is skipped silently:

| | |
|---|---|
| PYX001 | Ref structs, nested types, and generic types whose type parameters aren't constrained to exported types |
| PYX002 | More than one public constructor |
| PYX003 | Events, indexers, operators, static properties and fields, write-only properties, required members |
| PYX004 | A parameter type that neither converts nor fits in a handle |
| PYX005 | A return or property type that neither converts nor fits in a handle |
| PYX006 | `ref`, `out` and `in` parameters |
| PYX007 | Generic methods |
| PYX008 | Two members with the same Python name, such as overloads |
| PYX009 | A `[PyName]` or module name that is not a Python identifier |
| PYX010 | More parameters than a delegate can carry |
| PYX011 | (Information) A member of a class you do not own, left out |
| PYX012 | (Information) Which of a class you do not own's overloads was exported |
| PYX014 | (Information) Which classes an `IncludeDerived` or namespace pattern exported |
| PYX015 | (Information) A class a pattern left out, and why |

Resolve each one with `[PyIgnore]` to leave the member out, or `[PyName("...")]` to give
it another Python name.

These rules are for classes you own. A class you do not own is exported differently, and
its unsupported members are left out instead (see below).

Not covered yet: subclassing an exported class from Python.

## Class hierarchies

Exported classes keep their .NET inheritance in Python. A class's Python base is the
nearest base class the same assembly also exports:

```csharp
[PyExport]
public abstract class Shape
{
    public abstract double Area();
    public double DoubleArea() => 2 * Area();
}

public abstract class NamedShape(string name) : Shape   // not exported
{
    public string Name { get; } = name;
}

[PyExport]
public sealed class Circle(double radius) : NamedShape("circle")
{
    public override double Area() => 3.14159 * radius * radius;
}

[PyExport]
public static class Shapes
{
    public static Shape Make() => new Circle(1);
}
```

```python
issubclass(Circle, Shape)          # True
circle = Circle(2.0)
circle.double_area()               # declared on Shape, calls Circle's Area
circle.name                        # from NamedShape, which isn't exported
type(Shapes.make())                # Circle, though the method returns Shape
Shape()                            # TypeError: an abstract class has no constructor
```

- **Members come from the class and its bases.** The Python class inherits the members of
  its exported base. Members of bases that aren't exported, between the class and that
  base, are projected on the class itself. Overridden and hidden members appear once.
- **Only bases in the same assembly contribute members.** A base from another assembly,
  such as `Exception`, adds nothing. To reach its members, export it too with
  `[assembly: PyExport(typeof(...))]`, and it becomes the Python base class.
- **Objects arrive as their own class.** A method typed to return `Shape` gives Python a
  `Circle` when it returns one. An instance of a class that isn't exported arrives as its
  nearest exported base, and its overrides still run.
- **Abstract classes** can be exported, without a constructor.
- **The stub** declares the same hierarchy, such as `class Circle(Shape):`.

### Interfaces

An interface is exported like a class, and becomes a Python class whose methods call
through the interface:

```csharp
[PyExport]
public interface IAccount
{
    double Balance { get; }
    void Deposit(double amount);
}

internal sealed class Account : IAccount           // never exported
{
    private double _balance;
    double IAccount.Balance => _balance;            // explicit implementations
    void IAccount.Deposit(double amount) => _balance += amount;
}

[PyExport]
public static class Bank
{
    public static IAccount Open() => new Account();
}
```

```python
account = Bank.open()
account.deposit(5.0)               # no cast: the call goes through IAccount
isinstance(account, IAccount)      # True
```

- **Explicit implementations work**, because the generated code calls the interface, not
  the class. The implementing class doesn't need to be exported, or even public.
- **`isinstance` follows .NET.** An exported class's Python class also derives from the
  exported interfaces it implements, and an exported interface from its exported base
  interfaces. An object whose class isn't exported arrives as a class made for it once,
  deriving from its nearest exported base class and every exported interface it implements.
- **Members of base interfaces that aren't exported** are on the interface's Python class,
  when they are declared in the same assembly.
- **Not supported:** static abstract and static virtual members, which can only be called
  through a type parameter (PYX003). An interface has no constructor.
- With **`IncludeDerived`** on an interface, the pattern exports the classes and interfaces
  that implement it.

### Structs

A struct is exported like a class, and crosses as a copy:

```csharp
[PyExport]
public readonly record struct Money(double Amount, string Currency)
{
    public Money Add(Money other) => new(Amount + other.Amount, Currency);
}
```

```python
total = Money(5.0, "EUR").add(Money(2.5, "EUR"))
total == Money(7.5, "EUR")         # True: equality is the struct's own
total.amount = 1.0                 # AttributeError: read-only
```

- **Read-only in Python.** Python holds its own copy, so a setter would change that copy
  and nothing else. Properties and fields have no setters, and a method that mutates the
  struct changes a copy. Return a new value instead, as `Add` does.
- **Constructors.** A struct that declares a constructor is built with it. One that
  doesn't is built with no arguments, as `default`.
- **Equality** and hashing are the struct's own, so equal values compare equal and work
  as dictionary keys.
- **Not supported:** `ref struct` types, which can't leave the stack (PYX001).

### Constrained generics

Python can't name a type argument, so a generic type is exported as one Python class per
construction. When its type parameters are constrained, the generator makes the
constructions itself, from the exported types each constraint admits:

```csharp
[PyExport]
public sealed class ShapeBag<T> where T : Shape
{
    public void Add(T item) { /* ... */ }
    public T First() => throw new NotImplementedException();
}
```

```python
bag = ShapeBagOfCircle()           # also ShapeBagOfShape and ShapeBagOfSquare
bag.add(Circle(1.0))
bag.add(Square(1.0))               # TypeError: this construction takes Circle
```

- **Type arguments** are the exported types that aren't generic themselves and satisfy
  every constraint, including `class`, `struct` and `new()`. Constructions are never
  nested, so `ShapeBag<ShapeBag<Circle>>` isn't made.
- **Names** follow the type arguments: `ShapeBagOfCircle`, or `PairOfCircleAndSquare` for
  two parameters.
- **The same works on the assembly** for a generic in another assembly:
  `[assembly: PyExport(typeof(Repository<>))]`.
- **Errors (PYX001):** a type parameter with no base class or interface constraint, since
  any type would do; a constraint that mentions a type parameter, such as
  `where T : IComparable<T>`; and more than 64 constructions. In each case, export the
  constructions Python needs with `typeof`, such as `typeof(ShapeBag<Circle>)`.
- **What each generic exported** is reported as information (PYX014).

### Exporting a hierarchy or a namespace at once

Rather than marking each class, name the root of a hierarchy, or a namespace:

```csharp
[PyExport(IncludeDerived = true)]                          // this class and all derived from it
public abstract class Expression { /* ... */ }

[assembly: PyExport(typeof(Contoso.Node), IncludeDerived = true)]   // a root in another assembly
[assembly: PyExport("Contoso.Geometry.*")]                         // every class in a namespace
```

- **`IncludeDerived`** finds derived classes in this assembly and in every referenced
  assembly that references the root's. A root in the framework, such as `Exception`,
  searches every reference, so prefer a root of your own.
- **A namespace pattern** takes the public classes, interfaces and structs declared in
  that namespace. Nested
  namespaces are not included: name each one.
- **Rules by origin.** A class declared in this assembly follows the rules for `[PyExport]`
  classes: `[PyName]` and `[PyIgnore]` apply, and an unsupported member is an error. A class
  from another assembly follows those for classes you do not own (below).
- **What is left out.** Classes that can't be exported are skipped, each reported as
  information (PYX015): generic classes, nested classes of this assembly, and classes this
  assembly can't access, such as another assembly's `internal` classes. An instance of a
  skipped class still reaches Python, as its nearest exported base.
- **Size.** How many classes each pattern exported, and which, is reported as information
  (PYX014), so a pattern that pulls in more than intended shows up in the build output.
- **Precedence.** A class also marked `[PyExport]`, or exported with `typeof`, keeps that
  export, and the pattern skips it. To rename a class a pattern exports, export it with
  `typeof` and `Name`.

## Classes you do not own

A BCL or third-party class is exported from your assembly, by naming it:

```csharp
[assembly: PyExport(typeof(StringBuilder))]
[assembly: PyExport(typeof(Queue<string>))]
[assembly: PyExport(typeof(Math), Name = "DotNetMath")]
[assembly: PyExport(typeof(Stream))]
```

```python
from mylib import StringBuilder, QueueOfString, DotNetMath

sb = StringBuilder()
sb.append("a").append("b")
str(sb)                    # 'ab'
DotNetMath.max(2, 3.5)     # 3.5
```

The same projection applies as for your own classes. Because you can't change the class
or mark its members, three things differ.

**Unsupported members are left out, not errors.** Members with `Span<T>` parameters,
`out` parameters, static fields and the like are skipped and reported as information
(PYX011), naming the member and the reason. As warnings, they would fail any build that
treats warnings as errors, over members you can't fix. The `.pyi` stub shows exactly what
was exported. Members the library marks `[Obsolete]`, `[Experimental]` or
`[EditorBrowsable(Never)]` are left out without a report.

**One overload per name.** Python has no overloading, so of the overloads sharing a name
the generator exports the one Python reaches most naturally, and reports the choice
(PYX012):

1. fewest parameters;
2. then, position by position, `string`, then `double`, then `long`, then `int`, then
   `bool`, then anything else;
3. then declaration order.

`double` ranks above the integer types because both Python `int` and `float` convert to
it: `DotNetMath.max(2, 3.5)` works, where `Max(long, long)` would reject `3.5`. The same
rule chooses among constructors. For example, `StringBuilder.append` is `Append(string)`
and `StringBuilder()` is the parameterless constructor.

**`Ignore` and `Name` take the place of `[PyIgnore]` and `[PyName]`:**

```csharp
[assembly: PyExport(typeof(StringBuilder), Name = "Builder",
    Ignore = ["Clear", "Append(string)", ".ctor()"])]
```

- **`Name`:** the Python class name. It defaults to the class name, and for a closed
  generic to the name followed by its type arguments, such as `QueueOfString`.
- **`Ignore`:** C# member names or signatures.
  - A name, such as `"Clear"`, leaves out every overload.
  - A signature, such as `"Append(string)"`, leaves out one overload, so the next by
    preference is chosen. Parameter types are written as in C#, without namespaces.
  - `.ctor(...)` names a constructor.

**What can be exported:**
- **Allowed:** public classes, including static, abstract, nested and closed generic
  ones.
- **Abstract classes** have no `__init__`. Their value is in the instances .NET returns:
  a `MemoryStream` returned from a method typed `Stream` arrives as the exported `Stream`.
- **Build errors (PYX001):**
  - ref structs, enums, arrays and open generics;
  - classes PyDotNet already converts, such as `string` or `List<T>`, since exporting
    one would replace its conversion everywhere;
  - a class exported twice, or also marked `[PyExport]` where it is declared.

**Exporting changes the class's conversion process-wide.** Once an assembly exporting
`StringBuilder` is loaded, every `StringBuilder` crossing to Python, from any code, is an
instance of the exported class.

## Opaque handles

A parameter, return value or property whose type is neither exported nor converted
crosses as a `pydotnet.Handle`. This covers an `HttpClient`, a `Stream`, or one of your
own classes that you have not exported. Python can hold the handle and pass it back,
but cannot look inside it:

```csharp
public sealed record Snapshot(double Total, int Operations);   // not exported

[PyExport]
public sealed class Calculator
{
    public Snapshot Save() => new(Total, Operations);
    public void Restore(Snapshot snapshot) => (Total, Operations) = (snapshot.Total, snapshot.Operations);
    // ...
}
```

```python
saved = calc.save()        # <pydotnet.Handle Calc.Snapshot>
calc.add(10)
calc.restore(saved)        # the same .NET object again
```

- **Equality:** `==` and `hash()` follow the object's `Equals` and `GetHashCode`, so a
  record compares by value. `repr()` names the .NET type.
- **Errors:** passing the wrong kind of value raises `TypeError`, naming the argument and
  the .NET type it expects.
- **`None`:** accepted only where the parameter is nullable (`Snapshot?`) or defaults to
  `null`.
- **Tasks:** `Task<T>` and `ValueTask<T>` results become handles when awaited.
- **Construction:** Python cannot create a handle, or subclass `Handle`.

**What a handle cannot hold.** These stay build errors:

- primitives and enums, for which Python has a number;
- by-ref-like types such as `Span<T>`, and pointers;
- an unconvertible type inside a collection, array, tuple or `Nullable<T>`, such as
  `List<Snapshot>`.

**In the stub,** a handle is written with its .NET type, so a type checker tells handles
of different types apart:

```python
def save(self) -> Handle[Literal['Calc.Snapshot']]: ...
```

## Buffers as spans

A `ReadOnlySpan<T>` or `Span<T>` parameter takes any Python object with a buffer (a NumPy
array, `bytes`, `bytearray`, `array.array`, `memoryview`) and reads or writes its memory in
place, without copying:

```csharp
[PyExport]
public static class Stats
{
    public static double Sum(ReadOnlySpan<double> values) { ... }
    public static void Scale(Span<float> values, float factor) { ... }
}
```

```python
Stats.sum(np.arange(1_000_000, dtype=np.float64))    # no copy
a = np.ones(4, dtype=np.float32)
Stats.scale(a, 2.0)                                  # a is now [2, 2, 2, 2]
```

- **Element types:** `T` is `byte`, `sbyte`, `short`, `ushort`, `int`, `uint`, `long`,
  `ulong`, `float` or `double`.
- **Lifetime:** the span is valid only for the call. The buffer is released when the
  method returns, which is all a span parameter can be used for anyway.
- **Element check:** the buffer's elements must be the same kind of number (signed,
  unsigned or floating point) and the same size as `T`. A `float32` array is not read as
  `double`.
- **Contiguity:** the buffer must be contiguous. A strided view such as `a[::2]`, or a
  transposed array, is refused. Pass `np.ascontiguousarray(a)`.
- **Writable:** `Span<T>` writes, so a read-only buffer, such as `bytes`, is refused.
- **Errors:** each of these raises `TypeError` naming the argument, as does `None` or an
  object without a buffer.
- **Stub:** the parameter is typed `collections.abc.Buffer`.

A `byte[]` parameter is still copied: declare it `ReadOnlySpan<byte>` to avoid that.

## Returning memory

A method or property returning `Memory<T>` or `ReadOnlyMemory<T>`, with `T` one of the
element types above, gives Python a `memoryview` over the .NET memory itself, without
copying. So does a `Task` or `ValueTask` of one.

```csharp
[PyExport]
public sealed class Sensor
{
    private readonly double[] _samples = new double[1024];

    public ReadOnlyMemory<double> Samples => _samples;   // read-only view
    public Memory<double> Buffer() => _samples;          // writable view
}
```

```python
a = np.asarray(sensor.samples)    # float64 array over .NET's array, no copy
sensor.buffer()[0] = 1.0          # .NET sees the write
```

- **Element type:** the view's format is `T`'s: `'d'` for `double`, `'i'` for `int`, `'B'`
  for `byte`, and so on.
- **Read-only:** a `ReadOnlyMemory<T>` view refuses writes; a `Memory<T>` view accepts
  them.
- **Lifetime:** the memory is pinned while Python holds any view of it: the
  `memoryview`, a slice or cast of it, or a NumPy array over it. When Python releases the
  last one, it is unpinned. Pinning keeps the memory where it is, but .NET may still write
  to it while Python reads it. Don't change memory you have lent until Python is done
  with it.
- **Stub:** the result is typed `memoryview`.
- **`ReadOnlyMemory<byte>`:** also a `memoryview` now. Call `bytes(result)` for a copy.
- **Arrays:** a `T[]` result is converted to a `list`, as everywhere in PyDotNet. Return
  `array.AsMemory()` to lend it instead.

## DLPack tensors

A `DLPackTensor` parameter takes any array with `__dlpack__`: a NumPy array, a PyTorch or
JAX tensor, or a `pydotnet.DLPackArray`. A `DLPackArray` result goes the other way: Python
gets a `pydotnet.DLPackArray`, which `numpy.from_dlpack`, `torch.from_dlpack` or any other
DLPack consumer reads. Neither direction copies.

```csharp
[PyExport]
public static class Images
{
    public static DLPackArray Load(string path)
    {
        float[] pixels = Decode(path, out var height, out var width);
        return DLPackArray.Create<float>(pixels, height, width, 3);
    }

    public static double Brightness(DLPackTensor image) => image.AsSpan<float>().ToArray().Average();
}
```

```python
image = np.from_dlpack(Images.load("cat.png"))   # shape (h, w, 3), the .NET memory itself
Images.brightness(torch.rand(4, 4, 3))           # read in place
```

- **Parameters:** the tensor is imported when the call starts and handed back when it
  returns, so don't keep it, or a span over it, past the call. It may be on any device;
  `DeviceType` says which, and `AsSpan<T>()` works on the CPU only. A `DLPackTensor?`
  parameter also takes `None`.
- **Results:** `DLPackArray.Create<T>(memory, shape)` describes row-major memory of a
  primitive number type. The memory is pinned when the result crosses to Python and stays
  pinned until the consumer's array is freed, so returning memory the class keeps using is
  safe; changes either side makes are visible to the other.
- **Read once:** a `pydotnet.DLPackArray` hands its memory to the first consumer. Reading it
  again raises an error; call the method again instead.
- **Not supported:** `DLPackTensor` parameters on `async` methods, since they would be
  released before the task finishes. `Task<DLPackArray>` results are fine.
- **Stubs:** parameters are typed `pydotnet.DLPackExportable`, and results
  `pydotnet.DLPackArray`.

## Arrow tables

With the [PyDotNet.Arrow](arrow.md) package referenced, `RecordBatch` and
`IArrowArrayStream` from [Apache.Arrow](https://www.nuget.org/packages/Apache.Arrow)
cross to and from Python as Arrow data, through the
[Arrow PyCapsule interface](https://arrow.apache.org/docs/format/CDataInterface/PyCapsuleInterface.html).
Nothing is copied in either direction.

```csharp
[PyExport]
public static class Features
{
    public static RecordBatch Normalize(RecordBatch batch) { ... }
    public static long CountRows(IArrowArrayStream stream) { ... }
}
```

```python
out = Features.normalize(pa.record_batch(...))   # a pyarrow batch in
table = pa.table(out)                            # a pydotnet.ArrowStream out
Features.count_rows(polars_frame)                # anything with __arrow_c_stream__
```

- **What Python may pass:**
  - `IArrowArrayStream` takes anything with `__arrow_c_stream__`: a pyarrow `Table` or
    `RecordBatchReader`, a Polars `DataFrame`, or a pandas `DataFrame` (2.2 and later).
  - `RecordBatch` also takes anything with `__arrow_c_array__`, such as a
    `pyarrow.RecordBatch`, and refuses a stream of more or fewer than one batch.
  - Anything else raises `TypeError` naming the argument.
- **Parameters are lent for the call.** The data is released when the method returns, as
  a span's is. To keep it, copy it.
- **Batches you read are yours.** Dispose the batches you read from a stream parameter, as
  with any Apache.Arrow stream.
- **Results are handed over.** A returned batch or stream belongs to the result from then
  on. PyDotNet disposes it once Python has read it, and Python's arrays stay valid after
  that. Don't return a batch you keep using, or dispose yourself. A method may return the
  batch or stream it was given.
- **What Python gets:** a `pydotnet.ArrowStream`. `pa.table()`, `pl.from_arrow()` and
  `pa.RecordBatchReader.from_stream()` all read it. It can be read once.
- **Refused at build time:**
  - Arrow parameters on `async` methods, since they would be released before the task
    finishes. `Task<RecordBatch>` and `Task<IArrowArrayStream>` results are fine.
  - Arrow properties, since reading a property should not hand its data over.
- **Stubs:** parameters are typed `pydotnet.ArrowStreamExportable` (with
  `ArrowArrayExportable` for a `RecordBatch`), and results `pydotnet.ArrowStream`.

Without PyDotNet.Arrow, warning PYX013 says to add it, and the values cross as handles.

## Libraries with NuGet dependencies

`pydotnet.load()` resolves an assembly's dependencies from the folder it is in, using its
`.deps.json`. A library's `dotnet build` output does not contain its NuGet packages, such as
Apache.Arrow when it uses PyDotNet.Arrow. Either load the `dotnet publish` output, or add
this to the library's project file:

```xml
<CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
```

## Type stubs

The generator also writes a `.pyi` stub of the module and embeds it in the assembly.
Write it out for IDEs and type checkers with:

```bash
python -m pydotnet stubgen bin/Release/net11.0/Calc.dll -o typings/
```

which writes `typings/calc.pyi`:

```python
class Calculator:
    """A running total."""

    def __init__(self, start: float = ...) -> None: ...

    MAX_DIGITS: Final[int]

    @property
    def total(self) -> float:
        """The current total."""
        ...
    @total.setter
    def total(self, value: float) -> None: ...

    def add(self, value: float) -> float:
        """Adds value to the total."""
        ...

    def add_later_async(self, value: float) -> Awaitable[float]: ...
    ...
```
