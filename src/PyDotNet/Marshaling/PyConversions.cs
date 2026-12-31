using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

using PyDotNet.Exceptions;
using PyDotNet.Native;

namespace PyDotNet.Marshaling;

/// <summary>
/// Conversions from Python to .NET types that would otherwise be built at run time by
/// reflection: lists, arrays and tuples over an element type, the default value of a value
/// type, and the adapter that awaits a <c>Task&lt;T&gt;</c>. Generated code registers each one
/// the compilation uses, as a closed generic instantiation, so they work without dynamic code.
/// </summary>
/// <remarks>
/// <para>
/// The PyDotNet source generator emits the registrations into every assembly that references
/// PyDotNet, from the type arguments of calls into PyDotNet and the signatures of the
/// delegates passed to it, and from <see cref="PyConversionAttribute"/>. Nothing else needs
/// to call these.
/// </para>
/// <para>
/// Where a type is not registered, PyDotNet registers it on first use by calling the same
/// methods through reflection, which needs dynamic code. Under NativeAOT there is none, and
/// the conversion fails with a <see cref="NotSupportedException"/> naming the type.
/// </para>
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PyConversions
{
    /// <summary>The runtime configuration switch that turns the reflection fallback on or off.</summary>
    public const string ReflectionSwitch = "PyDotNet.Conversion.IsReflectionEnabled";

    private static readonly ConcurrentDictionary<Type, Func<IntPtr, object?>> _converters = new();
    private static readonly ConcurrentDictionary<Type, object> _defaults = new();
    private static readonly ConcurrentDictionary<Type, Func<object?, Task<object?>>> _awaiters = new();

    // The value types PyDotNet converts itself; generated code registers the rest.
    static PyConversions()
    {
        RegisterValue<bool>();
        RegisterValue<byte>();
        RegisterValue<sbyte>();
        RegisterValue<short>();
        RegisterValue<ushort>();
        RegisterValue<int>();
        RegisterValue<uint>();
        RegisterValue<long>();
        RegisterValue<ulong>();
        RegisterValue<float>();
        RegisterValue<double>();
        RegisterValue<decimal>();
        RegisterValue<char>();
        RegisterValue<nint>();
        RegisterValue<nuint>();
        RegisterValue<Half>();
        RegisterValue<DateTime>();
        RegisterValue<DateTimeOffset>();
        RegisterValue<TimeSpan>();
        RegisterValue<Guid>();
        RegisterValue<DateOnly>();
        RegisterValue<TimeOnly>();
        RegisterValue<System.Numerics.Complex>();
        RegisterValue<System.Numerics.BigInteger>();
    }

    /// <summary>
    /// Whether the <see cref="ReflectionSwitch"/> runtime switch leaves the reflection
    /// fallback on. It also needs dynamic code, which NativeAOT doesn't have; callers check
    /// <see cref="RuntimeFeature.IsDynamicCodeSupported"/> themselves, where the analyzer can
    /// see it. Tests turn the switch off to run as NativeAOT would.
    /// </summary>
    internal static bool ReflectionAllowed =>
        !ReflectionDisabled.Value && (!AppContext.TryGetSwitch(ReflectionSwitch, out var enabled) || enabled);

    /// <summary>
    /// Turns the reflection fallback off for the current async flow only: what tests use to run
    /// as NativeAOT would, without affecting tests running alongside.
    /// </summary>
    internal static readonly AsyncLocal<bool> ReflectionDisabled = new();

    /// <summary>
    /// Registers <c>List&lt;T&gt;</c>, and the interfaces it satisfies that PyDotNet fills
    /// with one: <c>IList&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c>, <c>IEnumerable&lt;T&gt;</c>,
    /// <c>IReadOnlyList&lt;T&gt;</c> and <c>IReadOnlyCollection&lt;T&gt;</c>.
    /// </summary>
    public static void RegisterList<T>()
    {
        Func<IntPtr, object?> convert = static pyObj => ToList<T>(pyObj);
        _converters.TryAdd(typeof(List<T>), convert);
        _converters.TryAdd(typeof(IList<T>), convert);
        _converters.TryAdd(typeof(ICollection<T>), convert);
        _converters.TryAdd(typeof(IEnumerable<T>), convert);
        _converters.TryAdd(typeof(IReadOnlyList<T>), convert);
        _converters.TryAdd(typeof(IReadOnlyCollection<T>), convert);
    }

    /// <summary>Registers <c>T[]</c>.</summary>
    public static void RegisterArray<T>() =>
        _converters.TryAdd(typeof(T[]), static pyObj => ToList<T>(pyObj).ToArray());

    /// <summary>
    /// Registers the default value of the value type <typeparamref name="T"/>, which a missing
    /// value converts to. Does nothing for a reference type, whose default is null anyway.
    /// </summary>
    /// <remarks>Unconstrained, so that the reflection fallback can call it without a constraint check.</remarks>
    public static void RegisterValue<T>()
    {
        if (default(T) is { } value)
        {
            _defaults.TryAdd(typeof(T), value);
        }
    }

    /// <summary>Registers the adapter that awaits a <c>Task&lt;T&gt;</c> a callback returns.</summary>
    public static void RegisterTask<T>() =>
        _awaiters.TryAdd(typeof(Task<T>), TaskAdapters.FromTaskOf<T>);

    /// <summary>Registers the adapter that awaits a <c>ValueTask&lt;T&gt;</c> a callback returns.</summary>
    public static void RegisterValueTask<T>() =>
        _awaiters.TryAdd(typeof(ValueTask<T>), TaskAdapters.FromValueTaskOf<T>);

    /// <summary>Registers <c>ValueTuple&lt;T1&gt;</c>.</summary>
    public static void RegisterTuple<T1>() =>
        _converters.TryAdd(typeof(ValueTuple<T1>), static p =>
        {
            var i = TupleItems(p, 1);
            return new ValueTuple<T1>(Item<T1>(i, 0));
        });

    /// <summary>Registers <c>(T1, T2)</c>.</summary>
    public static void RegisterTuple<T1, T2>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2>), static p =>
        {
            var i = TupleItems(p, 2);
            return (Item<T1>(i, 0), Item<T2>(i, 1));
        });

    /// <summary>Registers <c>(T1, T2, T3)</c>.</summary>
    public static void RegisterTuple<T1, T2, T3>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2, T3>), static p =>
        {
            var i = TupleItems(p, 3);
            return (Item<T1>(i, 0), Item<T2>(i, 1), Item<T3>(i, 2));
        });

    /// <summary>Registers <c>(T1, T2, T3, T4)</c>.</summary>
    public static void RegisterTuple<T1, T2, T3, T4>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2, T3, T4>), static p =>
        {
            var i = TupleItems(p, 4);
            return (Item<T1>(i, 0), Item<T2>(i, 1), Item<T3>(i, 2), Item<T4>(i, 3));
        });

    /// <summary>Registers <c>(T1, T2, T3, T4, T5)</c>.</summary>
    public static void RegisterTuple<T1, T2, T3, T4, T5>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2, T3, T4, T5>), static p =>
        {
            var i = TupleItems(p, 5);
            return (Item<T1>(i, 0), Item<T2>(i, 1), Item<T3>(i, 2), Item<T4>(i, 3), Item<T5>(i, 4));
        });

    /// <summary>Registers <c>(T1, T2, T3, T4, T5, T6)</c>.</summary>
    public static void RegisterTuple<T1, T2, T3, T4, T5, T6>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2, T3, T4, T5, T6>), static p =>
        {
            var i = TupleItems(p, 6);
            return (Item<T1>(i, 0), Item<T2>(i, 1), Item<T3>(i, 2), Item<T4>(i, 3), Item<T5>(i, 4), Item<T6>(i, 5));
        });

    /// <summary>Registers <c>(T1, T2, T3, T4, T5, T6, T7)</c>.</summary>
    public static void RegisterTuple<T1, T2, T3, T4, T5, T6, T7>() =>
        _converters.TryAdd(typeof(ValueTuple<T1, T2, T3, T4, T5, T6, T7>), static p =>
        {
            var i = TupleItems(p, 7);
            return (Item<T1>(i, 0), Item<T2>(i, 1), Item<T3>(i, 2), Item<T4>(i, 3), Item<T5>(i, 4), Item<T6>(i, 5), Item<T7>(i, 6));
        });

    /// <summary>
    /// The conversion to <paramref name="type"/>, if it is a list, array or tuple: registered,
    /// or registered now by reflection where that is possible. False for any other type.
    /// </summary>
    /// <exception cref="NotSupportedException">It is one, but neither is possible.</exception>
    internal static bool TryGetConverter(Type type, [NotNullWhen(true)] out Func<IntPtr, object?>? converter)
    {
        if (_converters.TryGetValue(type, out converter))
        {
            return true;
        }

        var registration = ConverterRegistration(type, out var what);
        if (registration is null)
        {
            return false;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported || !ReflectionAllowed)
        {
            throw NotRegistered(type, what);
        }

        RegisterByReflection(registration, ConverterArguments(type));
        return _converters.TryGetValue(type, out converter);
    }

    /// <summary>The default of the value type <paramref name="type"/>, for a missing value.</summary>
    /// <exception cref="NotSupportedException">It isn't registered, and can't be by reflection.</exception>
    internal static object? GetDefault(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is not null)
        {
            return null;
        }

        if (_defaults.TryGetValue(type, out var value))
        {
            return value;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported || !ReflectionAllowed)
        {
            throw NotRegistered(type, "its default value");
        }

        RegisterByReflection(nameof(RegisterValue), [type]);
        return _defaults[type];
    }

    /// <summary>The adapter that awaits <paramref name="type"/>, a <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c>.</summary>
    /// <exception cref="NotSupportedException">It isn't registered, and can't be by reflection.</exception>
    internal static Func<object?, Task<object?>> GetAwaiter(Type type)
    {
        if (_awaiters.TryGetValue(type, out var awaiter))
        {
            return awaiter;
        }

        if (!RuntimeFeature.IsDynamicCodeSupported || !ReflectionAllowed)
        {
            throw NotRegistered(type, "an adapter that awaits it");
        }

        var registration = type.GetGenericTypeDefinition() == typeof(Task<>) ? nameof(RegisterTask) : nameof(RegisterValueTask);
        RegisterByReflection(registration, type.GetGenericArguments());
        return _awaiters[type];
    }

    /// <summary>Which registration covers <paramref name="type"/>, if any, and what it generates.</summary>
    private static string? ConverterRegistration(Type type, out string what)
    {
        if (type.IsSZArray)
        {
            what = "an array conversion";
            return nameof(RegisterArray);
        }

        what = string.Empty;
        if (!type.IsGenericType)
        {
            return null;
        }

        var definition = type.GetGenericTypeDefinition();
        if (definition == typeof(List<>) || definition == typeof(IList<>) || definition == typeof(ICollection<>) ||
            definition == typeof(IEnumerable<>) || definition == typeof(IReadOnlyList<>) || definition == typeof(IReadOnlyCollection<>))
        {
            what = "a list conversion";
            return nameof(RegisterList);
        }

        what = "a tuple conversion";
        return definition switch
        {
            _ when definition == typeof(ValueTuple<>) => nameof(Tuple1),
            _ when definition == typeof(ValueTuple<,>) => nameof(Tuple2),
            _ when definition == typeof(ValueTuple<,,>) => nameof(Tuple3),
            _ when definition == typeof(ValueTuple<,,,>) => nameof(Tuple4),
            _ when definition == typeof(ValueTuple<,,,,>) => nameof(Tuple5),
            _ when definition == typeof(ValueTuple<,,,,,>) => nameof(Tuple6),
            _ when definition == typeof(ValueTuple<,,,,,,>) => nameof(Tuple7),
            _ => null,
        };
    }

    private static Type[] ConverterArguments(Type type) =>
        type.IsSZArray ? [type.GetElementType()!] : type.GetGenericArguments();

    /// <summary>Calls the registration method <paramref name="name"/> over <paramref name="arguments"/>.</summary>
    /// <remarks>
    /// Each method is named by a constant, so that the trimming analyzer can see which ones
    /// are reached and keep them.
    /// </remarks>
    [RequiresDynamicCode("Instantiates a registration method over runtime types. Generated code registers the types it sees instead (#107).")]
    private static void RegisterByReflection(string name, Type[] arguments)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var method = name switch
        {
            nameof(RegisterList) => typeof(PyConversions).GetMethod(nameof(RegisterList), Flags)!.MakeGenericMethod(arguments),
            nameof(RegisterArray) => typeof(PyConversions).GetMethod(nameof(RegisterArray), Flags)!.MakeGenericMethod(arguments),
            nameof(RegisterValue) => typeof(PyConversions).GetMethod(nameof(RegisterValue), Flags)!.MakeGenericMethod(arguments),
            nameof(RegisterTask) => typeof(PyConversions).GetMethod(nameof(RegisterTask), Flags)!.MakeGenericMethod(arguments),
            nameof(RegisterValueTask) => typeof(PyConversions).GetMethod(nameof(RegisterValueTask), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple1) => typeof(PyConversions).GetMethod(nameof(Tuple1), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple2) => typeof(PyConversions).GetMethod(nameof(Tuple2), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple3) => typeof(PyConversions).GetMethod(nameof(Tuple3), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple4) => typeof(PyConversions).GetMethod(nameof(Tuple4), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple5) => typeof(PyConversions).GetMethod(nameof(Tuple5), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple6) => typeof(PyConversions).GetMethod(nameof(Tuple6), Flags)!.MakeGenericMethod(arguments),
            nameof(Tuple7) => typeof(PyConversions).GetMethod(nameof(Tuple7), Flags)!.MakeGenericMethod(arguments),
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Not a registration method."),
        };

        _ = method.Invoke(null, null);
    }

    // One name per arity, so that reflection can find each without overload resolution.
    private static void Tuple1<T1>() => RegisterTuple<T1>();
    private static void Tuple2<T1, T2>() => RegisterTuple<T1, T2>();
    private static void Tuple3<T1, T2, T3>() => RegisterTuple<T1, T2, T3>();
    private static void Tuple4<T1, T2, T3, T4>() => RegisterTuple<T1, T2, T3, T4>();
    private static void Tuple5<T1, T2, T3, T4, T5>() => RegisterTuple<T1, T2, T3, T4, T5>();
    private static void Tuple6<T1, T2, T3, T4, T5, T6>() => RegisterTuple<T1, T2, T3, T4, T5, T6>();
    private static void Tuple7<T1, T2, T3, T4, T5, T6, T7>() => RegisterTuple<T1, T2, T3, T4, T5, T6, T7>();

    /// <summary>
    /// The error for a conversion that is neither registered nor allowed to be built by
    /// reflection.
    /// </summary>
    internal static NotSupportedException NotRegistered(Type type, string what) =>
        new($"Converting to '{type}' needs {what} generated ahead of time, and none was. PyDotNet generates one " +
            "for each type it sees passed to its methods as a type argument or in a delegate's signature; " +
            $"for a type it can't see, add [assembly: PyDotNet.PyConversion(typeof({type.Name}))].");

    private static List<T> ToList<T>(IntPtr pyObj)
    {
        var len = NativeMethods.PySequence_Length(pyObj);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
            return [];
        }

        var list = new List<T>((int)len);
        for (nint i = 0; i < len; i++)
        {
            var item = NativeMethods.PySequence_GetItem(pyObj, i); // new ref
            try
            {
                list.Add(TypeConverter.FromPython<T>(item));
            }
            finally
            {
                NativeMethods.Py_DecRef(item);
            }
        }

        return list;
    }

    private static IntPtr TupleItems(IntPtr pyTuple, int count)
    {
        var len = NativeMethods.PyTuple_Size(pyTuple);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
            throw new PyInteropException(
                $"Expected a Python tuple but got a '{TypeConverter.GetPythonTypeName(pyTuple)}'.");
        }

        if (len != count)
        {
            throw new PyInteropException(
                $"Python tuple has {len} elements but target ValueTuple has {count}.");
        }

        return pyTuple;
    }

    private static T Item<T>(IntPtr pyTuple, int index) =>
        TypeConverter.FromPython<T>(NativeMethods.PyTuple_GetItem(pyTuple, index));
}
