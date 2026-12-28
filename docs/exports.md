# Exporting C# classes to Python (preview)

The rest of PyDotNet calls Python from .NET. This page covers the other direction: a
Python process loading .NET and calling C# classes you have marked for it. It is part of
reverse hosting ([#105](https://github.com/zcsizmadia/PyDotNet/issues/105)), and this
step is [#175](https://github.com/zcsizmadia/PyDotNet/issues/175). The Python package is
not on PyPI yet. See [python/README.md](https://github.com/zcsizmadia/PyDotNet/blob/main/python/README.md) for running it from the
repository.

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
| PYX001 | Structs, interfaces, abstract, generic or nested classes |
| PYX002 | More than one public constructor |
| PYX003 | Events, indexers, operators, static properties and fields, write-only properties, required members |
| PYX004 | A parameter type that neither converts nor fits in a handle |
| PYX005 | A return or property type that neither converts nor fits in a handle |
| PYX006 | `ref`, `out` and `in` parameters |
| PYX007 | Generic methods |
| PYX008 | Two members with the same Python name, such as overloads |
| PYX009 | A `[PyName]` or module name that is not a Python identifier |
| PYX010 | More parameters than a delegate can carry |

Resolve each one with `[PyIgnore]` to leave the member out, or `[PyName("...")]` to give
it another Python name.

Not covered yet:

- inherited members (only members the class declares are projected);
- subclassing an exported class from Python;
- types you do not own (Phase 2c).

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
