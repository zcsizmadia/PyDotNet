using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using PyDotNet.Exceptions;
using PyDotNet.Exports;
using PyDotNet.Native;
using PyDotNet.Types;


namespace PyDotNet.Marshaling;

/// <summary>
/// Converts values between .NET and Python representations.
/// All methods require the GIL to be held by the caller.
/// </summary>
internal static class TypeConverter
{
    // ── .NET → Python ─────────────────────────────────────────────────────

    /// <summary>
    /// Converts a .NET value to a new Python reference.
    /// Caller is responsible for <c>Py_DecRef</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    internal static IntPtr ToPython(object? value)
    {
        // An instance of a class exported with [PyExport] becomes an object of its Python
        // class. Checked first, because an exported class that happens to be enumerable
        // would otherwise fall into the collection cases below; the flag keeps the check
        // free for a process that exports nothing.
        if (PyExportRuntime.HasExports && value is not null && PyExportRuntime.IsExported(value.GetType()))
        {
            return PyApi.NewReference(PyExportRuntime.ToPython(value), $"conversion of {value.GetType().FullName}");
        }

        var result = value switch
        {
            null => GetNone(),
            bool b => NativeMethods.PyBool_FromLong(b ? 1L : 0L),
            int i => NativeMethods.PyLong_FromLongLong(i),
            long l => NativeMethods.PyLong_FromLongLong(l),
            uint ui => NativeMethods.PyLong_FromUnsignedLongLong(ui),
            ulong ul => NativeMethods.PyLong_FromUnsignedLongLong(ul),
            short s => NativeMethods.PyLong_FromLongLong(s),
            ushort us => NativeMethods.PyLong_FromLongLong(us),
            byte b => NativeMethods.PyLong_FromLongLong(b),
            sbyte sb => NativeMethods.PyLong_FromLongLong(sb),
            float f => NativeMethods.PyFloat_FromDouble(f),
            double d => NativeMethods.PyFloat_FromDouble(d),
            decimal dec => DecimalToPython(dec),
            BigInteger big => BigIntegerToPython(big),
            Guid guid => GuidToPython(guid),
            DateOnly date => DateOnlyToPython(date),
            TimeOnly time => TimeOnlyToPython(time),
            string str => NativeMethods.PyUnicode_FromString(str),
            char c => NativeMethods.PyUnicode_FromOrdinal(c),
            byte[] bytes => BytesToPython(bytes),
            ReadOnlyMemory<byte> rom => BytesToPython(rom.Span),
            DateTime dt => DateTimeToPython(dt),
            DateTimeOffset dto => DateTimeToPython(dto.UtcDateTime),
            TimeSpan ts => TimeSpanToPython(ts),
            Complex c => NativeMethods.PyComplex_FromDoubles(c.Real, c.Imaginary),
            PyObject py => BorrowedToPython(py),
            PyHandle handle => PyExportRuntime.ToHandle(handle.Value),
            PyMemoryResult memory => PyExportRuntime.ToMemoryView(memory),
            PyDeferredResult deferred => deferred.Create(),
            DLPackArray dlpack => dlpack.ToPython(),

            // Before the collection cases: a delegate is not a sequence, but MulticastDelegate
            // would otherwise fall through to the failure below.
            Delegate del => DelegateBridge.Create(del),
            ITuple tpl => TupleToPython(tpl),
            Array arr => ArrayToPython(arr),
            IEnumerable<object?> list => ListToPython(list),
            IDictionary<string, object?> dict => ToDict(dict),

            // Strongly typed collections — List<int>, Dictionary<string, double>, a LINQ
            // result — which satisfy only the non-generic interfaces here because their
            // element type is not object. Untyped last, so every case above still wins.
            // A delegate returning one of these is ordinary .NET; before callbacks existed
            // the conversion was only ever asked for on values the caller had already
            // shaped, so the gap did not show.
            System.Collections.IDictionary map => ToDict(map),
            System.Collections.IEnumerable sequence => ListToPython(sequence),
            _ => throw new PyInteropException($"Cannot convert .NET type '{value.GetType().FullName}' to Python."),
        };

        return PyApi.NewReference(result, $"conversion of {value?.GetType().FullName ?? "null"}");
    }

    /// <summary>
    /// Builds a Python tuple from an array of .NET values.
    /// Returns a new reference. Caller must <c>Py_DecRef</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static IntPtr ToTuple(IReadOnlyList<object?> args)
    {
        var tuple = PyApi.NewReference(NativeMethods.PyTuple_New(args.Count), "PyTuple_New");
        try
        {
            for (var i = 0; i < args.Count; i++)
            {
                var item = PyApi.NewReference(ToPython(args[i]), "argument conversion");
                PyApi.Status(NativeMethods.PyTuple_SetItem(tuple, i, item), "PyTuple_SetItem");
            }

            return tuple;
        }
        catch
        {
            NativeMethods.Py_DecRef(tuple);
            throw;
        }
    }

    /// <summary>
    /// Builds a Python dict from a string-keyed .NET dictionary.
    /// Returns a new reference. Caller must <c>Py_DecRef</c>.
    /// </summary>
    internal static IntPtr ToDict(IDictionary<string, object?> source)
    {
        var dict = PyApi.NewReference(NativeMethods.PyDict_New(), "PyDict_New");
        try
        {
            foreach (var (key, val) in source)
            {
                var pyVal = PyApi.NewReference(ToPython(val), $"conversion for key '{key}'");
                try
                {
                    PyApi.Status(NativeMethods.PyDict_SetItemString(dict, key, pyVal), "PyDict_SetItemString");
                }
                finally
                {
                    NativeMethods.Py_DecRef(pyVal);
                }
            }

            return dict;
        }
        catch
        {
            NativeMethods.Py_DecRef(dict);
            throw;
        }
    }

    // ── Python → .NET ─────────────────────────────────────────────────────

    /// <summary>
    /// Converts a Python object (borrowed or owned reference) to a .NET value of type <typeparamref name="T"/>.
    /// Does not take ownership of <paramref name="pyObj"/>; caller keeps its reference.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    internal static T FromPython<T>(IntPtr pyObj)
    {
        // Fast paths for the most common types.
        // The JIT eliminates dead branches when T is resolved statically at the call site,
        // avoiding the boxing/unboxing round-trip through the non-generic overload.
        if (pyObj == IntPtr.Zero)
        {
            return default!;
        }

        if (typeof(T) == typeof(bool))
        {
            return (T)(object)PyApi.IsTrue(pyObj);
        }

        if (typeof(T) == typeof(int))
        {
            return (T)(object)checked((int)PyApi.Int64(pyObj));
        }

        if (typeof(T) == typeof(long))
        {
            return (T)(object)PyApi.Int64(pyObj);
        }

        if (typeof(T) == typeof(double))
        {
            return (T)(object)PyApi.Double(pyObj);
        }

        if (typeof(T) == typeof(float))
        {
            return (T)(object)checked((float)PyApi.Double(pyObj));
        }

        if (typeof(T) == typeof(Half))
        {
            object half = (Half)PyApi.Double(pyObj);
            return (T)half;
        }

        if (typeof(T) == typeof(string))
        {
            return (T)(object)PythonToString(pyObj);
        }

        // ValueTuple fast path — checked at JIT time when T is resolved statically.
        if (typeof(T).IsValueType && typeof(T).IsGenericType)
        {
            var gtd = typeof(T).GetGenericTypeDefinition();
            if (gtd == typeof(ValueTuple<>)
                || gtd == typeof(ValueTuple<,>)
                || gtd == typeof(ValueTuple<,,>)
                || gtd == typeof(ValueTuple<,,,>)
                || gtd == typeof(ValueTuple<,,,,>)
                || gtd == typeof(ValueTuple<,,,,,>)
                || gtd == typeof(ValueTuple<,,,,,,>))
            {
                var boxed = TupleFromPython(pyObj, typeof(T));
                return (T)boxed!;
            }
        }

        // General path — handles remaining types and PyObject subclasses.
        var result = FromPython(pyObj, typeof(T));
        if (result is T typed)
        {
            return typed;
        }

        // Attempt a widening conversion (e.g., Python int → C# short).
        try
        {
            return (T)Convert.ChangeType(result!, typeof(T), CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            throw new PyInteropException(
                $"Cannot convert Python value to .NET type '{typeof(T).FullName}'.", ex);
        }
    }

    internal static object? FromPython(IntPtr pyObj, Type targetType)
    {
        if (pyObj == IntPtr.Zero)
        {
            // Annotating targetType would satisfy the analyzer, but the requirement
            // then propagates out through every public conversion entry point and on
            // to callers. Tracked in #107; not a claim that trimming is safe here.
#pragma warning disable IL2067
            return targetType.IsValueType ? Activator.CreateInstance(targetType) : null;
#pragma warning restore IL2067
        }

        // Detect Python type and try to satisfy the requested .NET type
        if (targetType == typeof(string))
        {
            return PythonToString(pyObj);
        }

        if (targetType == typeof(bool))
        {
            return PyApi.IsTrue(pyObj);
        }

        if (targetType == typeof(int))
        {
            return checked((int)PyApi.Int64(pyObj));
        }

        if (targetType == typeof(long))
        {
            return PyApi.Int64(pyObj);
        }

        if (targetType == typeof(ulong))
        {
            return PyApi.UInt64(pyObj);
        }

        if (targetType == typeof(double))
        {
            return PyApi.Double(pyObj);
        }

        if (targetType == typeof(float))
        {
            return checked((float)PyApi.Double(pyObj));
        }

        if (targetType == typeof(byte[]))
        {
            return PythonToBytes(pyObj);
        }

        if (targetType == typeof(DateTime))
        {
            return PythonToDateTime(pyObj);
        }

        if (targetType == typeof(DateTimeOffset))
        {
            return new DateTimeOffset(PythonToDateTime(pyObj));
        }

        if (targetType == typeof(TimeSpan))
        {
            return PythonToTimeSpan(pyObj);
        }

        if (targetType == typeof(Complex))
        {
            return new Complex(
                NativeMethods.PyComplex_RealAsDouble(pyObj),
                NativeMethods.PyComplex_ImagAsDouble(pyObj));
        }

        // decimal, BigInteger and Guid all come back through their string forms, which is
        // what keeps them lossless: str(Decimal) and str(int) are exact, and a double or an
        // Int64 hop would not be.
        if (targetType == typeof(decimal))
        {
            return decimal.Parse(PythonToString(pyObj), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        if (targetType == typeof(BigInteger))
        {
            return BigInteger.Parse(PythonToString(pyObj), NumberStyles.Integer, CultureInfo.InvariantCulture);
        }

        if (targetType == typeof(Guid))
        {
            return Guid.Parse(PythonToString(pyObj), CultureInfo.InvariantCulture);
        }

        // Read through PythonToDate rather than PythonToDateTime: a datetime.date has no
        // hour attribute, so the datetime reader would fail on exactly the type this is for.
        if (targetType == typeof(DateOnly))
        {
            return DateOnly.FromDateTime(PythonToDate(pyObj));
        }

        if (targetType == typeof(TimeOnly))
        {
            return PythonToTimeOnly(pyObj);
        }

        if (targetType == typeof(PyObject) || targetType.IsAssignableTo(typeof(PyObject)))
        {
            NativeMethods.Py_IncRef(pyObj);
            return PyObject.FromNewReference(pyObj);
        }

        if (targetType == typeof(object))
        {
            // An exported object passed back keeps its identity rather than arriving as a
            // PyObject wrapping its Python projection.
            return PyExportRuntime.TryUnwrap(pyObj, out var unwrapped) ? unwrapped : FromPythonDynamic(pyObj);
        }

        if (PyExportRuntime.IsExported(targetType))
        {
            return PyExportRuntime.FromPython(pyObj, targetType);
        }

        // None for an absent value; anything else converts as the underlying type.
        if (Nullable.GetUnderlyingType(targetType) is { } underlying)
        {
            return IsNone(pyObj) ? null : FromPython(pyObj, underlying);
        }

        // ValueTuple<T1…T7>
        if (targetType.IsValueType && targetType.IsGenericType)
        {
            var gtd = targetType.GetGenericTypeDefinition();
            if (gtd == typeof(ValueTuple<>)
                || gtd == typeof(ValueTuple<,>)
                || gtd == typeof(ValueTuple<,,>)
                || gtd == typeof(ValueTuple<,,,>)
                || gtd == typeof(ValueTuple<,,,,>)
                || gtd == typeof(ValueTuple<,,,,,>)
                || gtd == typeof(ValueTuple<,,,,,,>))
            {
                return TupleFromPython(pyObj, targetType);
            }
        }

        // Generic list / array
        if (targetType.IsArray)
        {
            var elementType = targetType.GetElementType()!;
            return PythonToArray(pyObj, elementType);
        }

        // A Python sequence into List<T> and the interfaces it satisfies. Arrays alone
        // were enough while conversions were only requested for declared return types;
        // a delegate exposed as a callable is handed whatever Python passes, and a list
        // parameter is the ordinary way to write that.
        if (TryGetListElementType(targetType, out var listElementType))
        {
            return PythonToList(pyObj, listElementType);
        }

        throw new PyInteropException(
            $"Unsupported target type '{targetType.FullName}' for Python → .NET conversion.");
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static volatile IntPtr _none;

    // Returns a new reference to Python None; PyRun_String runs only on the first call.
    internal static IntPtr GetNone()
    {
        var h = _none;
        if (h != IntPtr.Zero)
        {
            NativeMethods.Py_IncRef(h);
            return h;
        }

        var main = NativeMethods.PyImport_AddModule("__main__");
        var globals = NativeMethods.PyModule_GetDict(main);
        h = NativeMethods.PyRun_String("None", PyConstants.EvalInput, globals, globals);
        if (h != IntPtr.Zero)
        {
            NativeMethods.Py_IncRef(h); // +1 for the cache
            _none = h;                  // volatile write — visible to subsequent GIL holders
        }

        return h; // caller owns this reference
    }

    // Called from PyRuntime.Shutdown() so the cache is reset if the interpreter is re-initialized.
    internal static void ResetNoneCache() => _none = IntPtr.Zero;

    private static IntPtr BorrowedToPython(PyObject py)
    {
        NativeMethods.Py_IncRef(py.Handle);
        return py.Handle;
    }

    private static IntPtr BytesToPython(ReadOnlySpan<byte> bytes)
    {
        unsafe
        {
            fixed (byte* ptr = bytes)
            {
                return NativeMethods.PyBytes_FromStringAndSize((IntPtr)ptr, bytes.Length);
            }
        }
    }

    private static IntPtr BytesToPython(byte[] bytes) => BytesToPython((ReadOnlySpan<byte>)bytes);

    private static IntPtr ArrayToPython(Array arr)
    {
        var list = NativeMethods.PyList_New(arr.Length);

        // Typed fast paths avoid per-element boxing via Array.GetValue().
        //
        // Dispatched on the element type, not with type patterns. The CLR treats the signed
        // and unsigned array types of a given width as assignment compatible, so
        // `arr is int[]` is true for a uint[] — which sent uint.MaxValue to Python as -1,
        // and ulong.MaxValue likewise, silently. The unsigned cases therefore have to be
        // tested before, and separately from, their signed twins.
        var element = arr.GetType().GetElementType();

        if (element == typeof(uint))
        {
            var u32 = (uint[])arr;
            for (var i = 0; i < u32.Length; i++)
            {
                _ = NativeMethods.PyList_SetItem(
                    list, i, NativeMethods.PyLong_FromUnsignedLongLong(u32[i]));
            }

            return list;
        }

        if (element == typeof(ulong))
        {
            var u64 = (ulong[])arr;
            for (var i = 0; i < u64.Length; i++)
            {
                _ = NativeMethods.PyList_SetItem(
                    list, i, NativeMethods.PyLong_FromUnsignedLongLong(u64[i]));
            }

            return list;
        }

        if (element == typeof(nuint) || element == typeof(nint))
        {
            // Same hazard, and no fast path below to fall into: let the boxing fallback
            // convert each element by its own type rather than by a mistaken match.
            return FinishArrayToPython(list, arr);
        }

        switch (arr)
        {
            case double[] d:
                for (var i = 0; i < d.Length; i++)
                {
                    _ = NativeMethods.PyList_SetItem(list, i, NativeMethods.PyFloat_FromDouble(d[i]));
                }

                return list;
            case float[] f:
                for (var i = 0; i < f.Length; i++)
                {
                    _ = NativeMethods.PyList_SetItem(list, i, NativeMethods.PyFloat_FromDouble(f[i]));
                }

                return list;
            case int[] n:
                for (var i = 0; i < n.Length; i++)
                {
                    _ = NativeMethods.PyList_SetItem(list, i, NativeMethods.PyLong_FromLong(n[i]));
                }

                return list;
            case long[] l:
                for (var i = 0; i < l.Length; i++)
                {
                    _ = NativeMethods.PyList_SetItem(list, i, NativeMethods.PyLong_FromLongLong(l[i]));
                }

                return list;
            case bool[] b:
                for (var i = 0; i < b.Length; i++)
                {
                    _ = NativeMethods.PyList_SetItem(list, i, NativeMethods.PyBool_FromLong(b[i] ? 1L : 0L));
                }

                return list;
            case string[] s:
                for (var i = 0; i < s.Length; i++)
                {
                    var elem = s[i] != null
                        ? NativeMethods.PyUnicode_FromString(s[i]!)
                        : GetNone();
                    _ = NativeMethods.PyList_SetItem(list, i, elem);
                }
                return list;
        }

        return FinishArrayToPython(list, arr);
    }

    /// <summary>
    /// Converts each element through <see cref="ToPython"/>, boxing via
    /// <see cref="Array.GetValue(int)"/>. Used for element types with no fast path.
    /// </summary>
    private static IntPtr FinishArrayToPython(IntPtr list, Array arr)
    {
        for (var i = 0; i < arr.Length; i++)
        {
            var item = ToPython(arr.GetValue(i));
            _ = NativeMethods.PyList_SetItem(list, i, item); // steals reference
        }

        return list;
    }

    /// <summary>
    /// Builds a Python dict from a dictionary whose key and value types are not
    /// <c>object</c>. Keys are converted with the same rules as values, so a
    /// <c>Dictionary&lt;int, string&gt;</c> keeps integer keys rather than being
    /// stringified.
    /// </summary>
    private static IntPtr ToDict(System.Collections.IDictionary source)
    {
        var dict = PyApi.NewReference(NativeMethods.PyDict_New(), "PyDict_New");
        try
        {
            var entries = source.GetEnumerator();
            while (entries.MoveNext())
            {
                var pyKey = PyApi.NewReference(ToPython(entries.Key), "dictionary key conversion");
                try
                {
                    var pyValue = PyApi.NewReference(
                        ToPython(entries.Value), "dictionary value conversion");
                    try
                    {
                        PyApi.Status(
                            NativeMethods.PyDict_SetItem(dict, pyKey, pyValue), "PyDict_SetItem");
                    }
                    finally
                    {
                        NativeMethods.Py_DecRef(pyValue);
                    }
                }
                finally
                {
                    NativeMethods.Py_DecRef(pyKey);
                }
            }

            return dict;
        }
        catch
        {
            NativeMethods.Py_DecRef(dict);
            throw;
        }
    }

    /// <summary>
    /// Builds a Python list from a sequence whose element type is not <c>object</c>. The
    /// length is not known up front, so items are appended rather than pre-sized.
    /// </summary>
    private static IntPtr ListToPython(System.Collections.IEnumerable source)
    {
        var list = PyApi.NewReference(NativeMethods.PyList_New(0), "PyList_New");
        try
        {
            foreach (var item in source)
            {
                var pyItem = PyApi.NewReference(ToPython(item), "list item conversion");
                try
                {
                    PyApi.Status(NativeMethods.PyList_Append(list, pyItem), "PyList_Append");
                }
                finally
                {
                    NativeMethods.Py_DecRef(pyItem);
                }
            }

            return list;
        }
        catch
        {
            NativeMethods.Py_DecRef(list);
            throw;
        }
    }

    private static IntPtr ListToPython(IEnumerable<object?> source)
    {
        // Avoid the ToList() allocation when the source is already an indexed collection.
        if (source is IList<object?> ilist)
        {
            var list = NativeMethods.PyList_New(ilist.Count);
            for (var i = 0; i < ilist.Count; i++)
            {
                var item = ToPython(ilist[i]);
                _ = NativeMethods.PyList_SetItem(list, i, item); // steals reference
            }

            return list;
        }

        var items = source.ToList();
        var pyList = NativeMethods.PyList_New(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = ToPython(items[i]);
            _ = NativeMethods.PyList_SetItem(pyList, i, item); // steals reference
        }

        return pyList;
    }

    private static string PythonToString(IntPtr pyObj)
    {
        // If it's already a unicode object, use PyUnicode_AsUTF8 directly
        var ptr = NativeMethods.PyUnicode_AsUTF8(pyObj);
        if (ptr != IntPtr.Zero)
        {
            return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
        }

        NativeMethods.PyErr_Clear();

        // Fall back to str(obj)
        var strObj = NativeMethods.PyObject_Str(pyObj);
        if (strObj == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return string.Empty;
        }

        try
        {
            var strPtr = NativeMethods.PyUnicode_AsUTF8(strObj);
            return strPtr == IntPtr.Zero
                ? string.Empty
                : Marshal.PtrToStringUTF8(strPtr) ?? string.Empty;
        }
        finally
        {
            NativeMethods.Py_DecRef(strObj);
        }
    }

    private static byte[] PythonToBytes(IntPtr pyObj)
    {
        var rc = NativeMethods.PyBytes_AsStringAndSize(pyObj, out var buf, out var len);
        if (rc != 0)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            return Array.Empty<byte>();
        }

        var result = new byte[(int)len];
        Marshal.Copy(buf, result, 0, (int)len);
        return result;
    }

    /// <summary>
    /// Recognizes <c>List&lt;T&gt;</c> and the read-only or mutable list interfaces it
    /// implements, all of which a <c>List&lt;T&gt;</c> can satisfy.
    /// </summary>
    private static bool TryGetListElementType(Type targetType, out Type elementType)
    {
        elementType = typeof(object);

        if (!targetType.IsGenericType)
        {
            return false;
        }

        var definition = targetType.GetGenericTypeDefinition();
        if (definition != typeof(List<>)
            && definition != typeof(IList<>)
            && definition != typeof(ICollection<>)
            && definition != typeof(IEnumerable<>)
            && definition != typeof(IReadOnlyList<>)
            && definition != typeof(IReadOnlyCollection<>))
        {
            return false;
        }

        elementType = targetType.GetGenericArguments()[0];
        return true;
    }

    private static object PythonToList(IntPtr pyObj, Type elementType)
    {
        // The List<T> instantiation for this element type may not have been
        // generated ahead of time. Generating the conversions per element type is
        // the real fix; tracked in #107.
#pragma warning disable IL3050
        var list = (System.Collections.IList)Activator.CreateInstance(
            typeof(List<>).MakeGenericType(elementType))!;
#pragma warning restore IL3050

        var len = NativeMethods.PySequence_Length(pyObj);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
            return list;
        }

        for (nint i = 0; i < len; i++)
        {
            var item = NativeMethods.PySequence_GetItem(pyObj, i); // new ref
            try
            {
                _ = list.Add(FromPython(item, elementType));
            }
            finally
            {
                NativeMethods.Py_DecRef(item);
            }
        }

        return list;
    }

    private static Array PythonToArray(IntPtr pyObj, Type elementType)
    {
        // Array.CreateInstance over a runtime element type has no
        // ahead-of-time-safe equivalent: the array code for that element type may
        // never have been generated. Tracked in #107.
        var len = NativeMethods.PySequence_Length(pyObj);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
#pragma warning disable IL3050
            return Array.CreateInstance(elementType, 0);
#pragma warning restore IL3050
        }

#pragma warning disable IL3050
        var result = Array.CreateInstance(elementType, (int)len);
#pragma warning restore IL3050
        for (nint i = 0; i < len; i++)
        {
            var item = NativeMethods.PySequence_GetItem(pyObj, i); // new ref
            try
            {
                result.SetValue(FromPython(item, elementType), (int)i);
            }
            finally
            {
                NativeMethods.Py_DecRef(item);
            }
        }

        return result;
    }

    private static object? FromPythonDynamic(IntPtr pyObj)
    {
        // Check type name for special scalar types before falling back to numeric heuristics
        var typeName = GetPythonTypeName(pyObj);
        switch (typeName)
        {
            case "tuple":
                return TupleFromPythonDynamic(pyObj);
            case "complex":
                return new Complex(
                    NativeMethods.PyComplex_RealAsDouble(pyObj),
                    NativeMethods.PyComplex_ImagAsDouble(pyObj));
            case "datetime":
                return PythonToDateTime(pyObj);
            case "date":
                return PythonToDate(pyObj);
            case "timedelta":
                return PythonToTimeSpan(pyObj);
        }

        // Heuristic: check common types
        var strPtr = NativeMethods.PyUnicode_AsUTF8(pyObj);
        if (strPtr != IntPtr.Zero)
        {
            return Marshal.PtrToStringUTF8(strPtr);
        }

        NativeMethods.PyErr_Clear();

        // Try integer
        var longVal = NativeMethods.PyLong_AsLongLong(pyObj);
        if (NativeMethods.PyErr_Occurred() == IntPtr.Zero)
        {
            return longVal;
        }

        NativeMethods.PyErr_Clear();

        // Try float
        var doubleVal = NativeMethods.PyFloat_AsDouble(pyObj);
        if (NativeMethods.PyErr_Occurred() == IntPtr.Zero)
        {
            return doubleVal;
        }

        NativeMethods.PyErr_Clear();

        // Return as PyObject (new reference)
        NativeMethods.Py_IncRef(pyObj);
        return PyObject.FromNewReference(pyObj);
    }

    // ── DateTime / TimeSpan / Complex helpers ─────────────────────────────

    /// <summary>Whether <paramref name="obj"/> is <c>None</c>. The caller holds the GIL.</summary>
    internal static bool IsNone(IntPtr obj)
    {
        var none = GetNone();
        NativeMethods.Py_DecRef(none); // the cache keeps it alive; only its identity is wanted
        return obj == none;
    }

    internal static string GetPythonTypeName(IntPtr obj)
    {
        var typeObj = NativeMethods.PyObject_Type(obj);
        if (typeObj == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return string.Empty;
        }

        try
        {
            var nameAttr = NativeMethods.PyObject_GetAttrString(typeObj, "__name__");
            if (nameAttr == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return string.Empty;
            }

            try
            {
                var ptr = NativeMethods.PyUnicode_AsUTF8(nameAttr);
                if (ptr == IntPtr.Zero)
                {
                    NativeMethods.PyErr_Clear();
                    return string.Empty;
                }
                return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
            }
            finally
            {
                NativeMethods.Py_DecRef(nameAttr);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(typeObj);
        }
    }

    private static int GetIntAttr(IntPtr obj, string attr)
    {
        var attrObj = NativeMethods.PyObject_GetAttrString(obj, attr);
        if (attrObj == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return 0;
        }
        try
        {
            return checked((int)PyApi.Int64(attrObj));
        }
        finally { NativeMethods.Py_DecRef(attrObj); }
    }

    private static DateTime PythonToDateTime(IntPtr pyObj)
    {
        var year = GetIntAttr(pyObj, "year");
        var month = GetIntAttr(pyObj, "month");
        var day = GetIntAttr(pyObj, "day");
        var hour = GetIntAttr(pyObj, "hour");
        var minute = GetIntAttr(pyObj, "minute");
        var second = GetIntAttr(pyObj, "second");
        var microsecond = GetIntAttr(pyObj, "microsecond");
        return new DateTime(year, month, day, hour, minute, second,
            microsecond / 1000, microsecond % 1000, DateTimeKind.Unspecified);
    }

    private static DateTime PythonToDate(IntPtr pyObj)
    {
        var year = GetIntAttr(pyObj, "year");
        var month = GetIntAttr(pyObj, "month");
        var day = GetIntAttr(pyObj, "day");
        return new DateTime(year, month, day);
    }

    /// <summary>
    /// Reads a <c>datetime.time</c>.
    /// <para>
    /// Distinct from <see cref="PythonToTimeSpan"/>, which reads a <c>timedelta</c> — that
    /// carries <c>days</c>/<c>seconds</c>/<c>microseconds</c>, a duration, where this is a
    /// time of day.
    /// </para>
    /// </summary>
    private static TimeOnly PythonToTimeOnly(IntPtr pyObj)
    {
        var hour = GetIntAttr(pyObj, "hour");
        var minute = GetIntAttr(pyObj, "minute");
        var second = GetIntAttr(pyObj, "second");
        var microsecond = GetIntAttr(pyObj, "microsecond");

        return new TimeOnly(hour, minute, second, microsecond / 1000, microsecond % 1000);
    }

    private static TimeSpan PythonToTimeSpan(IntPtr pyObj)
    {
        var days = GetIntAttr(pyObj, "days");
        var seconds = GetIntAttr(pyObj, "seconds");
        var microseconds = GetIntAttr(pyObj, "microseconds");
        return new TimeSpan(days, 0, 0, seconds, 0, microseconds);
    }

    /// <summary>
    /// Calls <c>module.typeName(*args)</c> and returns the new reference.
    /// <para>
    /// The types below all construct the same way — import a module, fetch a type, call it
    /// with a tuple — and doing that by hand costs about thirty lines each with three
    /// separate reference-counting paths to get right.
    /// </para>
    /// </summary>
    private static IntPtr ConstructFrom(string module, string typeName, params IntPtr[] args)
    {
        var pyModule = NativeMethods.PyImport_ImportModule(module);
        if (pyModule == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException($"Failed to import '{module}' module.");
        }

        IntPtr pyType;
        try
        {
            pyType = NativeMethods.PyObject_GetAttrString(pyModule, typeName);
        }
        finally
        {
            NativeMethods.Py_DecRef(pyModule);
        }

        if (pyType == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException($"'{module}' has no attribute '{typeName}'.");
        }

        try
        {
            // PyTuple_SetItem steals a reference, so the caller's arguments are owned by
            // the tuple from here and must not be released separately.
            var tuple = NativeMethods.PyTuple_New(args.Length);
            for (var i = 0; i < args.Length; i++)
            {
                _ = NativeMethods.PyTuple_SetItem(tuple, i, args[i]);
            }

            try
            {
                var result = NativeMethods.PyObject_CallObject(pyType, tuple);
                if (result == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                }

                return result;
            }
            finally
            {
                NativeMethods.Py_DecRef(tuple);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(pyType);
        }
    }

    /// <summary>
    /// Converts to <c>decimal.Decimal</c> via the invariant string form.
    /// <para>
    /// Not via <c>double</c>. Going through a binary float loses precision for the one .NET
    /// type people choose specifically because it does not — <c>0.1m</c> and
    /// <c>79228162514264337593543950335m</c> both come back changed. The string round-trip
    /// is exact in both directions.
    /// </para>
    /// </summary>
    private static IntPtr DecimalToPython(decimal value) =>
        ConstructFrom(
            "decimal",
            "Decimal",
            NativeMethods.PyUnicode_FromString(value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// Converts to a Python <c>int</c>, which is arbitrary-precision and so the natural
    /// partner for <see cref="BigInteger"/>.
    /// <para>
    /// Built from the decimal string rather than an integer overload, since the value is by
    /// definition not required to fit in 64 bits.
    /// </para>
    /// </summary>
    private static IntPtr BigIntegerToPython(BigInteger value) =>
        ConstructFrom(
            "builtins",
            "int",
            NativeMethods.PyUnicode_FromString(value.ToString(CultureInfo.InvariantCulture)));

    /// <summary>Converts to <c>uuid.UUID</c>.</summary>
    private static IntPtr GuidToPython(Guid value) =>
        ConstructFrom("uuid", "UUID", NativeMethods.PyUnicode_FromString(value.ToString("D", CultureInfo.InvariantCulture)));

    /// <summary>Converts to <c>datetime.date</c>, completing the family beside DateTime.</summary>
    private static IntPtr DateOnlyToPython(DateOnly value) =>
        ConstructFrom(
            "datetime",
            "date",
            NativeMethods.PyLong_FromLong(value.Year),
            NativeMethods.PyLong_FromLong(value.Month),
            NativeMethods.PyLong_FromLong(value.Day));

    /// <summary>Converts to <c>datetime.time</c>, preserving microsecond resolution.</summary>
    private static IntPtr TimeOnlyToPython(TimeOnly value) =>
        ConstructFrom(
            "datetime",
            "time",
            NativeMethods.PyLong_FromLong(value.Hour),
            NativeMethods.PyLong_FromLong(value.Minute),
            NativeMethods.PyLong_FromLong(value.Second),
            NativeMethods.PyLong_FromLong(value.Millisecond * 1000 + value.Microsecond));

    private static IntPtr DateTimeToPython(DateTime dt)
    {
        var microsecond = dt.Millisecond * 1000 + dt.Microsecond;
        var dtModule = NativeMethods.PyImport_ImportModule("datetime");
        if (dtModule == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Failed to import 'datetime' module.");
        }

        IntPtr dtClass;
        try
        {
            dtClass = NativeMethods.PyObject_GetAttrString(dtModule, "datetime");
        }
        finally
        {
            NativeMethods.Py_DecRef(dtModule);
        }

        if (dtClass == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("'datetime' module has no attribute 'datetime'.");
        }

        try
        {
            var tuple = NativeMethods.PyTuple_New(7);
            _ = NativeMethods.PyTuple_SetItem(tuple, 0, NativeMethods.PyLong_FromLong(dt.Year));
            _ = NativeMethods.PyTuple_SetItem(tuple, 1, NativeMethods.PyLong_FromLong(dt.Month));
            _ = NativeMethods.PyTuple_SetItem(tuple, 2, NativeMethods.PyLong_FromLong(dt.Day));
            _ = NativeMethods.PyTuple_SetItem(tuple, 3, NativeMethods.PyLong_FromLong(dt.Hour));
            _ = NativeMethods.PyTuple_SetItem(tuple, 4, NativeMethods.PyLong_FromLong(dt.Minute));
            _ = NativeMethods.PyTuple_SetItem(tuple, 5, NativeMethods.PyLong_FromLong(dt.Second));
            _ = NativeMethods.PyTuple_SetItem(tuple, 6, NativeMethods.PyLong_FromLong(microsecond));
            try
            {
                var result = NativeMethods.PyObject_CallObject(dtClass, tuple);
                if (result == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                }

                return result;
            }
            finally
            {
                NativeMethods.Py_DecRef(tuple);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(dtClass);
        }
    }

    private static IntPtr TimeSpanToPython(TimeSpan ts)
    {
        var totalUs = (long)Math.Round(ts.TotalMicroseconds);
        var days = (int)(totalUs / (86400L * 1_000_000L));
        var rem = totalUs % (86400L * 1_000_000L);
        var secs = (int)(rem / 1_000_000L);
        var us = (int)(rem % 1_000_000L);

        var dtModule = NativeMethods.PyImport_ImportModule("datetime");
        if (dtModule == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Failed to import 'datetime' module.");
        }

        IntPtr tdClass;
        try
        {
            tdClass = NativeMethods.PyObject_GetAttrString(dtModule, "timedelta");
        }
        finally
        {
            NativeMethods.Py_DecRef(dtModule);
        }

        if (tdClass == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("'datetime' module has no attribute 'timedelta'.");
        }

        try
        {
            var tuple = NativeMethods.PyTuple_New(3);
            _ = NativeMethods.PyTuple_SetItem(tuple, 0, NativeMethods.PyLong_FromLong(days));
            _ = NativeMethods.PyTuple_SetItem(tuple, 1, NativeMethods.PyLong_FromLong(secs));
            _ = NativeMethods.PyTuple_SetItem(tuple, 2, NativeMethods.PyLong_FromLong(us));
            try
            {
                var result = NativeMethods.PyObject_CallObject(tdClass, tuple);
                if (result == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                }

                return result;
            }
            finally
            {
                NativeMethods.Py_DecRef(tuple);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(tdClass);
        }
    }

    // ── Span<T> overload ──────────────────────────────────────────────────

    /// <summary>
    /// Converts a <see cref="ReadOnlySpan{T}"/> to a Python <c>bytes</c> object.
    /// The Python object holds its own copy; no .NET memory is pinned after the call.
    /// </summary>
    internal static unsafe IntPtr ToPythonSpan<T>(ReadOnlySpan<T> span)
        where T : unmanaged
    {
        fixed (T* ptr = span)
        {
            return NativeMethods.PyBytes_FromStringAndSize(
                (IntPtr)ptr, span.Length * sizeof(T));
        }
    }

    // ── Tuple marshaling ──────────────────────────────────────────────────

    /// <summary>
    /// Converts an <see cref="ITuple"/> (any System.ValueTuple or Tuple) to a Python tuple.
    /// Returns a new reference. GIL must be held by caller.
    /// </summary>
    private static IntPtr TupleToPython(ITuple tpl)
    {
        var len = tpl.Length;
        var pyTuple = NativeMethods.PyTuple_New(len);
        if (pyTuple == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("Failed to allocate Python tuple.");
        }

        for (var i = 0; i < len; i++)
        {
            var item = ToPython(tpl[i]);
            // PyTuple_SetItem steals the reference — no Py_DecRef needed on success.
            if (NativeMethods.PyTuple_SetItem(pyTuple, i, item) != 0)
            {
                NativeMethods.Py_DecRef(item); // release on failure
                NativeMethods.Py_DecRef(pyTuple);
                PythonException.ThrowIfPythonErrorOccurred();
                throw new PyInteropException($"Failed to set item {i} in Python tuple.");
            }
        }

        return pyTuple;
    }

    /// <summary>
    /// Converts a Python tuple to a typed .NET ValueTuple via reflection.
    /// GIL must be held by caller.
    /// </summary>
    private static object TupleFromPython(IntPtr pyTuple, Type valueTupleType)
    {
        var len = NativeMethods.PyTuple_Size(pyTuple);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
            throw new PyInteropException(
                $"Expected a Python tuple but got a '{GetPythonTypeName(pyTuple)}'.");
        }

        var typeArgs = valueTupleType.GetGenericArguments();
        if (len != typeArgs.Length)
        {
            throw new PyInteropException(
                $"Python tuple has {len} elements but target ValueTuple has {typeArgs.Length}.");
        }

        var items = new object?[len];
        for (var i = 0; i < len; i++)
        {
            var borrowed = NativeMethods.PyTuple_GetItem(pyTuple, i);
            items[i] = FromPython(borrowed, typeArgs[i]);
        }

        // ValueTuple.Create only supports up to 8 items — use Activator for generic construction.
        // Tracked in #107, along with the other runtime-constructed generics here.
#pragma warning disable IL2067
        return Activator.CreateInstance(valueTupleType, items)!;
#pragma warning restore IL2067
    }

    /// <summary>
    /// Converts a Python tuple to an array of dynamic elements.
    /// Used by <see cref="FromPythonDynamic"/> when the type is not known at compile time.
    /// GIL must be held by caller.
    /// </summary>
    private static object?[] TupleFromPythonDynamic(IntPtr pyTuple)
    {
        var len = NativeMethods.PyTuple_Size(pyTuple);
        if (len < 0)
        {
            NativeMethods.PyErr_Clear();
            return [];
        }

        var items = new object?[len];
        for (var i = 0; i < len; i++)
        {
            var borrowed = NativeMethods.PyTuple_GetItem(pyTuple, i);
            items[i] = FromPythonDynamic(borrowed);
        }

        return items;
    }

    // ── UTF-8 zero-copy span ──────────────────────────────────────────────

    /// <summary>
    /// Returns a <see cref="ReadOnlySpan{T}"/> pointing directly into the Python string's
    /// internal UTF-8 buffer. <b>Zero allocation</b> — no copy is made.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The span is only valid while the GIL is held <em>and</em> the Python string object
    /// is alive (i.e., its reference count is &gt; 0). Do not store the span; extract
    /// what you need before releasing the GIL or before the <see cref="PyObject"/> might
    /// be collected.
    /// </para>
    /// <para>GIL must be held by the caller.</para>
    /// </remarks>
    /// <exception cref="PyInteropException">
    /// Thrown when <paramref name="pyStr"/> is not a Python <c>str</c> object.
    /// </exception>
    internal static unsafe ReadOnlySpan<byte> BorrowUtf8Span(IntPtr pyStr)
    {
        var ptr = NativeMethods.PyUnicode_AsUTF8AndSize(pyStr, out var size);
        if (ptr == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            throw new PyInteropException(
                "BorrowUtf8Span: argument is not a Python str object.");
        }

        return new ReadOnlySpan<byte>((void*)ptr, (int)size);
    }
}
