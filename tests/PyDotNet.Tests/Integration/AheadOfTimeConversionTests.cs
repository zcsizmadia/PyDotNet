using PyDotNet.Marshaling;
using PyDotNet.Native;
using PyDotNet.Runtime;
using PyDotNet.Tests.Infrastructure;

namespace PyDotNet.Tests.Integration;

/// <summary>
/// Conversions as they run under NativeAOT, where nothing can be built by reflection: what
/// was registered ahead of time works, and what wasn't fails clearly (#107).
/// </summary>
/// <remarks>
/// Registrations are process-wide and the reflection fallback registers what it builds, so
/// each test converts to composite types no other test uses. The fallback is turned off only
/// for the test's own async flow.
/// </remarks>
public sealed class AheadOfTimeConversionTests
{
    private enum Shade
    {
        Light,
        Dark,
    }

    private readonly record struct Marker(int Value);

    [Test]
    public async Task Unregistered_List_FailsNamingTheFix()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        using var value = interp.Evaluate("[('8d0f1b4e-2f53-4a3e-9d4a-0c6f2e7b1a10', '12:30')]");

        // Built at run time, where the generator can't see it.
        var type = typeof(IReadOnlyCollection<>).MakeGenericType(typeof(ValueTuple<,>).MakeGenericType(typeof(Guid), typeof(TimeOnly)));

        PyConversions.ReflectionDisabled.Value = true;
        var error = Assert.Throws<NotSupportedException>(() =>
        {
            using var gil = new GilScope();
            _ = TypeConverter.FromPython(value.Handle, type);
        });

        await Assert.That(error!.Message).Contains("needs a list conversion generated ahead of time");
        await Assert.That(error.Message).Contains("[assembly: PyDotNet.PyConversion(typeof(");
    }

    [Test]
    public async Task Generated_Registrations_CoverThisAssemblysOwnCalls()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        using var value = interp.Evaluate("[[('a', 1)], [], [('b', 2), ('c', 3)]]");

        // Nothing registers these by hand: the conversion generator, which this project runs,
        // saw the call below at build time.
        PyConversions.ReflectionDisabled.Value = true;
        var nested = value.As<List<(string, long)[]>>();

        await Assert.That(nested.Count).IsEqualTo(3);
        await Assert.That(nested[2]).IsEquivalentTo([("b", 2L), ("c", 3L)]);
    }

    [Test]
    public async Task Registered_ListOfTuples_ConvertsWithoutReflection()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        using var value = interp.Evaluate("[('8d0f1b4e-2f53-4a3e-9d4a-0c6f2e7b1a10', 3.5), ('00000000-0000-0000-0000-000000000001', -1.0)]");

        PyConversions.ReflectionDisabled.Value = true;
        PyConversions.RegisterList<(Guid, double)>();
        PyConversions.RegisterTuple<Guid, double>();

        var list = value.As<List<(Guid, double)>>();

        await Assert.That(list).IsEquivalentTo(new List<(Guid, double)>
        {
            (Guid.Parse("8d0f1b4e-2f53-4a3e-9d4a-0c6f2e7b1a10"), 3.5),
            (Guid.Parse("00000000-0000-0000-0000-000000000001"), -1.0),
        });
    }

    [Test]
    public async Task Registered_Array_ConvertsWithoutReflection()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        using var value = interp.Evaluate("[[1.5, 2.5], [], [3.0]]");

        PyConversions.ReflectionDisabled.Value = true;
        PyConversions.RegisterArray<float[]>();
        PyConversions.RegisterArray<float>();

        var arrays = value.As<float[][]>();

        await Assert.That(arrays.Length).IsEqualTo(3);
        await Assert.That(arrays[0]).IsEquivalentTo([1.5f, 2.5f]);
        await Assert.That(arrays[1]).IsEmpty();
        await Assert.That(arrays[2]).IsEquivalentTo([3.0f]);
    }

    [Test]
    public async Task ValueDefaults_ComeFromRegistrations()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        PyConversions.ReflectionDisabled.Value = true;

        // Core registers the value types it converts itself.
        await Assert.That(PyConversions.GetDefault(typeof(int))).IsEqualTo(0);
        await Assert.That(PyConversions.GetDefault(typeof(DateTime))).IsEqualTo(default(DateTime));
        await Assert.That(PyConversions.GetDefault(typeof(int?))).IsNull();

        Assert.Throws<NotSupportedException>(() => PyConversions.GetDefault(typeof(Shade)));

        PyConversions.RegisterValue<Marker>();
        await Assert.That(PyConversions.GetDefault(typeof(Marker))).IsEqualTo(default(Marker));
    }

    [Test]
    public async Task TaskAwaiters_ComeFromRegistrations()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        PyConversions.ReflectionDisabled.Value = true;
        Assert.Throws<NotSupportedException>(() => PyConversions.GetAwaiter(typeof(Task<(Guid, byte)>)));

        PyConversions.RegisterValueTask<(Shade, Guid)>();
        var awaiter = PyConversions.GetAwaiter(typeof(ValueTask<(Shade, Guid)>));
        var result = await awaiter(new ValueTask<(Shade, Guid)>((Shade.Dark, Guid.Empty)));

        await Assert.That(result).IsEqualTo((Shade.Dark, Guid.Empty));
    }

    [Test]
    public async Task WithReflection_UnregisteredTypes_AreRegisteredOnFirstUse()
    {
        await PythonEnvironment.SkipIfUnavailableAsync();

        using var interp = PyRuntime.CreateInterpreter();
        using var value = interp.Evaluate("[(1, 'a', True)]");

        var list = value.As<IList<(long, string, bool)>>();
        await Assert.That(list).IsEquivalentTo(new List<(long, string, bool)> { (1, "a", true) });

        // Registered now, so it also converts with the fallback off.
        PyConversions.ReflectionDisabled.Value = true;
        var again = value.As<IList<(long, string, bool)>>();
        await Assert.That(again).IsEquivalentTo(list);
    }
}
