# NativeAOT and trimming

PyDotNet works in apps published with `PublishAot` or `PublishTrimmed`. The packages are
marked AOT-compatible, and publishing one of them produces no trim or AOT warnings.

```xml
<PropertyGroup>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

CPython itself is still a native library loaded at run time. An AOT-published app needs a
Python installation, found the same way as without AOT.

## What changes under AOT

Most conversions are the same in both modes. Primitives, strings, dates, `PyObject`, exported
classes and anything going *to* Python need no code generated at run time.

A few conversions from Python are generic over a type you choose:

- lists: `List<T>`, and the `IList<T>`, `ICollection<T>`, `IEnumerable<T>`,
  `IReadOnlyList<T>` and `IReadOnlyCollection<T>` interfaces it satisfies;
- arrays: `T[]`;
- tuples: `ValueTuple` of up to seven elements;
- a `Task<T>` or `ValueTask<T>` returned by a callback Python awaits;
- the default of a value type, when there is no value.

The JIT builds these on first use. NativeAOT can't, so PyDotNet's source generator, which
comes with the PyDotNet package, writes them at build time instead. It looks at:

- the type arguments of every call into PyDotNet, such as `As<List<int>>()` or
  `Call<(string, double)>(...)`;
- the parameter types of every delegate passed to PyDotNet, such as the `List<int>` in
  `PyObject.FromDelegate(new Func<List<int>, int>(...))`, and the `Task<T>` it returns;
- the parameter, property and field types of `[PyExport]` classes, and the `Task<T>` their
  methods return. (Python calling exported classes runs on the JIT today; these keep the
  exported assembly ready for an AOT host, and are checked with the reflection fallback off.)

It follows each type into its parts, so `List<(string, long[])>` also covers the tuple and
the array. Nothing needs to be written by hand for code like this:

```csharp
var rows = result.As<List<(string Name, double[] Values)>>();

using var callback = PyObject.FromDelegate(new Func<int[], Task<int>>(async values =>
{
    await Task.Yield();
    return values.Sum();
}));
```

## Types the generator can't see

The generator sees the types written in your code. It can't see:

- a type parameter, such as `As<List<T>>()` inside a generic method of your own;
- a type that's only known at run time;
- a private type nested in another class, which generated code can't name.

Name those with `[assembly: PyConversion]`, once per type:

```csharp
[assembly: PyConversion(typeof(List<Point>))]
[assembly: PyConversion(typeof((string, Point)[]))]
```

When a conversion is missing, an AOT app throws `NotSupportedException` naming the type and
this attribute. The same code under the JIT just builds the conversion, so test the published
app, not only the JIT build.

## Checking it

The repository's
[NativeAOT sample](https://github.com/zcsizmadia/PyDotNet/tree/main/samples/PyDotNet.Sample.NativeAot)
publishes with `PublishAot` and runs each of these conversions against a real Python. CI
publishes and runs it on Linux, Windows and macOS.
