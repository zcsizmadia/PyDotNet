using System.Runtime.CompilerServices;

using PyDotNet.Runtime;
using PyDotNet.Types;

// PyDotNet in a NativeAOT app.
//
// Every conversion below used to be built by reflection at run time, which NativeAOT can't
// do. PyDotNet's source generator now sees each call and registers the conversion ahead of
// time, so the same code works published with PublishAot.
//
//     dotnet publish samples/PyDotNet.Sample.NativeAot -c Release
//     samples/PyDotNet.Sample.NativeAot/bin/Release/net11.0/<rid>/publish/PyDotNet.Sample.NativeAot

Console.WriteLine($"=== PyDotNet NativeAOT Sample (dynamic code: {RuntimeFeature.IsDynamicCodeSupported}) ===");

PyRuntime.Initialize();
using var interp = PyRuntime.CreateInterpreter();
var failures = 0;

void Check<T>(string what, T actual, T expected, Func<T, T, bool>? equal = null)
{
    var ok = equal?.Invoke(actual, expected) ?? EqualityComparer<T>.Default.Equals(actual, expected);
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    if (!ok)
    {
        Console.WriteLine($"       expected {expected}, got {actual}");
        failures++;
    }
}

// ── Lists, arrays and tuples from Python ──────────────────────────────────────

Console.WriteLine("Conversions from Python");

using (var value = interp.Evaluate("[1, 2, 3]"))
{
    Check("List<int>", string.Join(",", value.As<List<int>>()), "1,2,3");
    Check("int[]", string.Join(",", value.As<int[]>()), "1,2,3");
    Check("IReadOnlyList<double>", value.As<IReadOnlyList<double>>().Sum(), 6.0);
}

using (var value = interp.Evaluate("('pi', 3, 3.14)"))
{
    Check("(string, int, double)", value.As<(string, int, double)>(), ("pi", 3, 3.14));
}

using (var value = interp.Evaluate("[('a', [1, 2]), ('b', [])]"))
{
    var nested = value.As<List<(string Name, long[] Values)>>();
    Check("List<(string, long[])>", $"{nested[0].Name}{nested[0].Values.Length}{nested[1].Name}{nested[1].Values.Length}", "a2b0");
}

// ── Delegates Python calls with its own values ────────────────────────────────

Console.WriteLine("Callbacks");

interp.Execute("""
    import asyncio

    def aot_call(fn, *args):
        return fn(*args)

    def aot_await(fn, value):
        async def run():
            return await fn(value)
        return asyncio.run(run())
    """);

using var module = interp.ImportModule("__main__");

using (var summarize = PyObject.FromDelegate(new Func<List<int>, int[], (string, long), string>(
           (list, array, pair) => $"{list.Sum()}/{array.Length}/{pair.Item1}{pair.Item2}")))
using (var result = module.Call("aot_call", summarize, new List<object?> { 1, 2 }, new List<object?> { 7 }, ("x", 9L)))
{
    Check("Func<List<int>, int[], (string, long), string>", result.As<string>(), "3/1/x9");
}

using (var doubled = PyObject.FromDelegate(new Func<int, Task<int>>(async x =>
       {
           await Task.Yield();
           return x * 2;
       })))
using (var result = module.Call("aot_await", doubled, 21))
{
    Check("Func<int, Task<int>> awaited by asyncio", result.As<int>(), 42);
}

Console.WriteLine();
Console.WriteLine(failures == 0 ? "All conversions worked." : $"{failures} conversion(s) failed.");
return failures == 0 ? 0 : 1;
