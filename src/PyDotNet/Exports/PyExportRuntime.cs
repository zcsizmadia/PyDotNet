using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using PyDotNet.Exceptions;
using PyDotNet.Marshaling;
using PyDotNet.Native;
using PyDotNet.Types;

namespace PyDotNet.Exports;

/// <summary>
/// Turns the classes registered by generated code into Python classes, and converts their
/// instances in both directions.
/// </summary>
/// <remarks>
/// <para>
/// Registration and installation are separate on purpose. A module initializer registers
/// an assembly's exports when the assembly is first used, which may be before PyDotNet is
/// attached to an interpreter; installing builds the Python classes and needs the GIL, so
/// it happens only when the module is loaded.
/// </para>
/// <para>
/// An instance crosses into Python as an object of its exported class whose
/// <c>_pydotnet_handle</c> slot holds a capsule over a <see cref="GCHandle"/>. Python's
/// reference counting decides how long the .NET object lives: the capsule's destructor
/// frees the handle. Each crossing makes a new wrapper, so two wrappers can share one .NET
/// object; equality and hashing therefore go to <see cref="object.Equals(object)"/> and
/// <see cref="object.GetHashCode"/> rather than to Python identity.
/// </para>
/// </remarks>
internal static unsafe class PyExportRuntime
{
    private const string HelperModuleName = "_pydotnet_exports";

    private const string HelperSource = """
        import sys as _sys
        import types as _types

        class ClrObject:
            '''Base of every .NET class exported to Python.'''

            __slots__ = ('_pydotnet_handle', '__weakref__')

            def __init_subclass__(cls, /, _pydotnet_export=False, **kwargs):
                if not _pydotnet_export:
                    raise TypeError(
                        f"cannot subclass '{cls.__mro__[1].__qualname__}': "
                        ".NET classes exported to Python cannot be subclassed")
                super().__init_subclass__(**kwargs)

            def __new__(cls, *args, **kwargs):
                raise TypeError(
                    f"cannot create '{cls.__module__}.{cls.__qualname__}' instances: "
                    "the .NET class has no public constructor")

            def __eq__(self, other):
                if not isinstance(other, ClrObject):
                    return NotImplemented
                return _equals(self, other)

            def __hash__(self):
                return _hash(self)

            def __repr__(self):
                return f"<{type(self).__module__}.{type(self).__qualname__} object>"

        class Handle(ClrObject, _pydotnet_export=True):
            '''A .NET object passed to Python without a Python projection.

            Hold it, and pass it back to the .NET method that expects it; it is the same
            object again. Its contents are not visible from Python. In a stub, a handle to a
            given .NET type is written Handle[Literal['Namespace.Type']].
            '''

            __slots__ = ()

            def __class_getitem__(cls, item):
                return _types.GenericAlias(cls, item)

            def __repr__(self):
                return f"<pydotnet.Handle {_type_name(self)}>"

        Handle.__module__ = 'pydotnet'

        class _Memory(_MemoryBase):
            '''Owns .NET memory lent to Python; a memoryview over it keeps it pinned.'''

            __slots__ = ('_pydotnet_memory',)

        def _memoryview(capsule, fmt):
            owner = object.__new__(_Memory)
            owner._pydotnet_memory = capsule
            view = memoryview(owner)
            return view if fmt == 'B' else view.cast(fmt)

        class ArrowStream:
            '''Arrow data from .NET, read through the Arrow PyCapsule interface.

            Pass it to any Arrow consumer: pyarrow.table(s), polars.from_arrow(s) or
            pyarrow.RecordBatchReader.from_stream(s). Nothing is copied. It can be read
            once: the consumer takes the data over.
            '''

            __slots__ = ('_capsule',)

            def __new__(cls, *args, **kwargs):
                raise TypeError("cannot create 'pydotnet.ArrowStream' instances: .NET returns them")

            def __arrow_c_stream__(self, requested_schema=None):
                # The spec allows ignoring requested_schema: the consumer casts if it must.
                capsule = self._capsule
                if capsule is None:
                    raise RuntimeError(
                        "this Arrow stream has already been read; call the .NET method again "
                        "to read the data a second time")
                self._capsule = None
                return capsule

            def __repr__(self):
                state = 'read' if self._capsule is None else 'unread'
                return f"<pydotnet.ArrowStream {state}>"

        ArrowStream.__module__ = 'pydotnet'

        def _arrow_stream(capsule):
            stream = object.__new__(ArrowStream)
            stream._capsule = capsule
            return stream

        class DLPackArray:
            '''An array of .NET memory, read through the DLPack protocol.

            Pass it to any DLPack consumer: numpy.from_dlpack(a), torch.from_dlpack(a) or
            jax.numpy.from_dlpack(a). Nothing is copied: the consumer's array views the .NET
            memory, which stays pinned until that array is freed. It can be read once.
            '''

            __slots__ = ('_capsule', 'shape')

            def __new__(cls, *args, **kwargs):
                raise TypeError("cannot create 'pydotnet.DLPackArray' instances: .NET returns them")

            def __dlpack__(self, *, stream=None, max_version=None, dl_device=None, copy=None):
                if copy:
                    raise BufferError("pydotnet.DLPackArray can only be shared, not copied")
                if dl_device is not None and tuple(dl_device) != (1, 0):
                    raise BufferError("pydotnet.DLPackArray is in CPU memory")
                capsule = self._capsule
                if capsule is None:
                    raise RuntimeError(
                        "this array has already been read; call the .NET method again to read "
                        "the data a second time")
                self._capsule = None
                return capsule

            def __dlpack_device__(self):
                return (1, 0)  # kDLCPU, device 0

            def __repr__(self):
                state = 'read' if self._capsule is None else 'unread'
                return f"<pydotnet.DLPackArray shape={self.shape} {state}>"

        DLPackArray.__module__ = 'pydotnet'

        def _dlpack_array(capsule, shape):
            array = object.__new__(DLPackArray)
            array._capsule = capsule
            array.shape = shape
            return array

        def _wrap(cls, handle):
            obj = object.__new__(cls)
            obj._pydotnet_handle = handle
            return obj

        def _constructor(ctor):
            def __new__(cls, *args, **kwargs):
                return ctor(*args, **kwargs)
            return __new__

        def _method(fn, name, qualname, doc):
            def method(self, *args, **kwargs):
                return fn(self, *args, **kwargs)
            method.__name__ = name
            method.__qualname__ = qualname
            method.__doc__ = doc
            return method

        def _static(fn, name, qualname, doc):
            def function(*args, **kwargs):
                return fn(*args, **kwargs)
            function.__name__ = name
            function.__qualname__ = qualname
            function.__doc__ = doc
            return staticmethod(function)

        def _combine(name, module_name, bases):
            # An object whose own class is not exported but implements exported interfaces:
            # its nearest exported class together with those interfaces.
            ns = {'__module__': module_name, '__qualname__': name, '__slots__': (), '__new__': ClrObject.__new__}
            try:
                return type(name, tuple(bases), ns, _pydotnet_export=True)
            except TypeError:
                return bases[0]  # no consistent method resolution order; keep the first

        def _install(module_name, types):
            module = _sys.modules.get(module_name)
            if module is None:
                module = _types.ModuleType(module_name)
            elif getattr(module, '__pydotnet_exports__', False) is not True:
                raise ImportError(
                    f"cannot load .NET module '{module_name}': a Python module of that "
                    "name is already imported")
            module.__pydotnet_exports__ = True
            classes = []
            for name, doc, ctor, members, base_indices in types:
                ns = {'__module__': module_name, '__qualname__': name, '__doc__': doc, '__slots__': ()}
                # A class without a public constructor must not inherit its base's.
                ns['__new__'] = _constructor(ctor) if ctor is not None else ClrObject.__new__
                for kind, member, first, second, member_doc in members:
                    qualname = f'{name}.{member}'
                    if kind == 'method':
                        ns[member] = _method(first, member, qualname, member_doc)
                    elif kind == 'static':
                        ns[member] = _static(first, member, qualname, member_doc)
                    elif kind == 'property':
                        ns[member] = property(first, second, None, member_doc)
                    elif kind == 'constant':
                        ns[member] = first
                    elif kind == 'str':
                        ns['__str__'] = _method(first, '__str__', qualname, None)
                bases = tuple(classes[i] for i in base_indices) or (ClrObject,)
                cls = type(name, bases, ns, _pydotnet_export=True)
                setattr(module, name, cls)
                classes.append(cls)
            module.__all__ = sorted(set(getattr(module, '__all__', ())) | {c.__name__ for c in classes})
            _sys.modules[module_name] = module
            return classes
        """;

    private sealed class ExportedModule(Assembly assembly, string name, string stub, IReadOnlyList<PyExportedType> types)
    {
        internal Assembly Assembly { get; } = assembly;

        internal string Name { get; } = name;

        internal string Stub { get; } = stub;

        internal IReadOnlyList<PyExportedType> Types { get; } = types;
    }

    // "pydotnet_object\0", pinned: CPython keeps the pointer and compares it on every access.
    private static readonly byte[] _capsuleNameBytes = "pydotnet_object\0"u8.ToArray();
    private static readonly GCHandle _capsuleNamePin = GCHandle.Alloc(_capsuleNameBytes, GCHandleType.Pinned);

    /// <summary>Every registered module, by Python name. Lives as long as the process.</summary>
    private static readonly ConcurrentDictionary<string, ExportedModule> _modules = new(StringComparer.Ordinal);

    /// <summary>Every registered type, and the module that exports it.</summary>
    private static readonly ConcurrentDictionary<Type, ExportedModule> _types = new();

    private static volatile bool _hasExports;

    /// <summary>Every registered interface; replaced, never changed, so readers need no lock.</summary>
    private static volatile Type[] _interfaces = [];
    private static readonly object _interfaceSync = new();

    /// <summary>
    /// Serializes installation. The GIL is not enough: a free-threaded interpreter does not
    /// have one, and a GIL-enabled one hands it to other threads while installation runs
    /// Python code. Taken only through <see cref="EnterHoldingGil"/>.
    /// </summary>
    private static readonly object _sync = new();

    // Per runtime: Python objects owned here, released by ReleaseCache at shutdown.
    private static readonly ConcurrentDictionary<Type, IntPtr> _classes = new();

    // Python classes made for types that are not exported but implement exported interfaces.
    private static readonly ConcurrentDictionary<Type, IntPtr> _combined = new();
    private static readonly HashSet<string> _installed = new(StringComparer.Ordinal);
    private static IntPtr _baseClass;
    private static IntPtr _handleClass;
    private static IntPtr _wrap;
    private static IntPtr _memoryview;
    private static IntPtr _arrowStream;
    private static IntPtr _dlpackArray;

    // The helper's equality, hashing and installation entry points, kept alive with it.
    private static readonly List<PyObject> _helpers = [];

    internal static void Register(Assembly assembly, string module, string stub, IReadOnlyList<PyExportedType> types)
    {
        var exported = new ExportedModule(assembly, module, stub, types);

        if (!_modules.TryAdd(module, exported) && _modules[module].Assembly != assembly)
        {
            throw new InvalidOperationException(
                $"Python module '{module}' is exported by both '{_modules[module].Assembly.GetName().Name}' " +
                $"and '{assembly.GetName().Name}'. Give one of them another name with [assembly: PyModule].");
        }

        foreach (var type in types)
        {
            _types[type.Type] = _modules[module];
            if (type.Type.IsInterface)
            {
                lock (_interfaceSync)
                {
                    _interfaces = [.. _interfaces, type.Type];
                }
            }
        }

        _hasExports = true;
    }

    /// <summary>
    /// Runs <paramref name="assembly"/>'s generated registration, installs the Python
    /// module it exports, and returns the module's name.
    /// </summary>
    internal static string Install(Assembly assembly)
    {
        var module = FindModule(assembly);

        using var gil = new GilScope();
        EnterHoldingGil();
        try
        {
            if (!_installed.Contains(module.Name))
            {
                InstallModule(module);
                _installed.Add(module.Name);
            }
        }
        finally
        {
            Monitor.Exit(_sync);
        }

        return module.Name;
    }

    /// <summary>
    /// Defines the helper module, and with it <c>pydotnet.Handle</c>, before any module is
    /// loaded. Called when a Python host attaches, so that the package can import it.
    /// </summary>
    internal static void Prepare()
    {
        using var gil = new GilScope();
        EnterHoldingGil();
        try
        {
            EnsureHelper();
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>The <c>.pyi</c> stub of the module <paramref name="assembly"/> exports.</summary>
    internal static (string Module, string Stub) GetStub(Assembly assembly)
    {
        var module = FindModule(assembly);
        return (module.Name, module.Stub);
    }

    private static ExportedModule FindModule(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        // Module initializers run on first use of the module, not when the assembly is
        // loaded, and a loaded-but-unused assembly has not run its registration yet.
        RuntimeHelpers.RunModuleConstructor(assembly.ManifestModule.ModuleHandle);

        foreach (var module in _modules.Values)
        {
            if (module.Assembly == assembly)
            {
                return module;
            }
        }

        throw new PyInteropException(
            $"Assembly '{assembly.GetName().Name}' exports nothing to Python. Mark a class with " +
            "[PyExport], and check that the assembly was built with the PyDotNet source generator.");
    }

    private static void InstallModule(ExportedModule module)
    {
        EnsureHelper();

        // Python callables made here are owned by the Python objects they end up in; these
        // wrappers only hold them until the classes are built.
        using var owned = new OwnedObjects();

        var types = new List<object?>(module.Types.Count);
        foreach (var type in module.Types)
        {
            var members = type.Members.Select(member => (object?)Describe(type, member, owned)).ToList();

            var constructor = type.Constructor is null
                ? null
                : Callable(type.Constructor, type.Name, owned);

            // The generator lists base classes and interfaces before the types deriving from
            // them, so each is found among the types already described.
            var bases = new List<object?>();
            foreach (var baseType in type.Interfaces.Prepend(type.BaseType))
            {
                for (var i = 0; baseType is not null && i < types.Count; i++)
                {
                    if (module.Types[i].Type == baseType)
                    {
                        bases.Add(i);
                        break;
                    }
                }
            }

            types.Add((type.Name, type.Doc, constructor, members, bases));
        }

        var classes = CallHelper("_install", [module.Name, types]);
        try
        {
            for (var i = 0; i < module.Types.Count; i++)
            {
                var cls = NativeMethods.PyList_GetItem(classes, i); // borrowed
                if (cls == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                }

                NativeMethods.Py_IncRef(cls);
                if (_classes.TryGetValue(module.Types[i].Type, out var previous))
                {
                    NativeMethods.Py_DecRef(previous);
                }

                _classes[module.Types[i].Type] = cls;
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(classes);
        }
    }

    /// <summary>Python objects held only for the duration of an installation.</summary>
    private sealed class OwnedObjects : IDisposable
    {
        private readonly List<PyObject> _items = [];

        internal PyObject Add(PyObject item)
        {
            _items.Add(item);
            return item;
        }

        public void Dispose()
        {
            foreach (var item in _items)
            {
                item.Dispose();
            }

            _items.Clear();
        }
    }

    private static (string, string, object?, object?, string?) Describe(
        PyExportedType type, PyExportedMember member, OwnedObjects owned)
    {
        var qualified = $"{type.Name}.{member.Name}";

        return member.Kind switch
        {
            PyExportedMemberKind.Method => ("method", member.Name, Callable(member.Invoke!, qualified, owned), null, member.Doc),
            PyExportedMemberKind.StaticMethod => ("static", member.Name, Callable(member.Invoke!, qualified, owned), null, member.Doc),
            PyExportedMemberKind.Property => (
                "property",
                member.Name,
                Callable(member.Invoke!, qualified, owned),
                member.Setter is null ? null : Callable(member.Setter, qualified, owned),
                member.Doc),
            PyExportedMemberKind.Constant => ("constant", member.Name, member.Value, null, member.Doc),
            PyExportedMemberKind.Str => ("str", member.Name, Callable(member.Invoke!, qualified, owned), null, null),
            _ => throw new PyInteropException($"Unknown export member kind '{member.Kind}' on '{qualified}'."),
        };
    }

    private static PyObject Callable(Delegate target, string name, OwnedObjects owned) =>
        owned.Add(PyObject.FromNewReference(DelegateBridge.Create(target, name)));

    /// <summary>
    /// Defines the helper module on first use, and caches what conversion needs from it.
    /// The caller holds the GIL and <see cref="_sync"/>.
    /// </summary>
    private static void EnsureHelper()
    {
        if (_baseClass != IntPtr.Zero)
        {
            return;
        }

        var module = NativeMethods.PyImport_AddModule(HelperModuleName); // borrowed
        if (module == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException($"Could not create the '{HelperModuleName}' module.");
        }

        var globals = NativeMethods.PyModule_GetDict(module); // borrowed

        // Defined once per interpreter. A runtime restarted in the same process finds the
        // module still there, and redefining it would leave classes from before the restart
        // deriving from a different ClrObject than the one conversions check against.
        if (NativeMethods.PyObject_HasAttrString(module, "ClrObject") == 0)
        {
            NativeMethods.PyErr_Clear();

            // The helper's _Memory derives from it.
            var memoryBase = PyMemoryExport.CreateBaseType();
            try
            {
                PyApi.Status(NativeMethods.PyDict_SetItemString(globals, PyMemoryExport.BaseName, memoryBase), PyMemoryExport.BaseName);
            }
            finally
            {
                NativeMethods.Py_DecRef(memoryBase);
            }

            var result = NativeMethods.PyRun_String(HelperSource, PyConstants.FileInput, globals, globals);
            if (result == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            NativeMethods.Py_DecRef(result);
        }

        SetHelper(module, "_equals", new Func<object?, object?, bool>(static (a, b) => Equals(a, b)));
        SetHelper(module, "_hash", new Func<object?, int>(static a => a?.GetHashCode() ?? 0));
        SetHelper(module, "_type_name", new Func<object?, string>(static a => a?.GetType().FullName ?? "None"));

        _wrap = GetAttribute(module, "_wrap");
        _memoryview = GetAttribute(module, "_memoryview");
        _arrowStream = GetAttribute(module, "_arrow_stream");
        _dlpackArray = GetAttribute(module, "_dlpack_array");
        _handleClass = GetAttribute(module, "Handle");
        _baseClass = GetAttribute(module, "ClrObject");
    }

    private static void SetHelper(IntPtr module, string name, Delegate target)
    {
        var callable = PyObject.FromNewReference(DelegateBridge.Create(target, name));
        _helpers.Add(callable);
        PyApi.Status(NativeMethods.PyObject_SetAttrString(module, name, callable.Handle), name);
    }

    private static IntPtr GetAttribute(IntPtr module, string name)
    {
        var value = NativeMethods.PyObject_GetAttrString(module, name);
        if (value == IntPtr.Zero)
        {
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException($"'{HelperModuleName}.{name}' is unavailable.");
        }

        return value;
    }

    private static IntPtr CallHelper(string name, IReadOnlyList<object?> arguments)
    {
        var module = NativeMethods.PyImport_AddModule(HelperModuleName); // borrowed
        var function = GetAttribute(module, name);
        try
        {
            var args = TypeConverter.ToTuple(arguments);
            try
            {
                var result = NativeMethods.PyObject_CallObject(function, args);
                if (result == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                    throw new PyInteropException($"'{HelperModuleName}.{name}' failed.");
                }

                return result;
            }
            finally
            {
                NativeMethods.Py_DecRef(args);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(function);
        }
    }

    // ── Conversion ─────────────────────────────────────────────────────────

    /// <summary>
    /// Whether any assembly has registered an export. Read on every conversion to Python,
    /// so a plain field rather than a dictionary query.
    /// </summary>
    internal static bool HasExports => _hasExports;

    /// <summary>
    /// Whether <paramref name="type"/>, or a base class of it, is exported. Cheap when
    /// nothing is: conversion asks this of every value it does not otherwise recognize.
    /// </summary>
    internal static bool IsExported(Type type)
    {
        if (_types.IsEmpty)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (_types.ContainsKey(current))
            {
                return true;
            }
        }

        foreach (var exported in _interfaces)
        {
            if (exported.IsAssignableFrom(type))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Wraps <paramref name="value"/> in its exported Python class, or the class of its
    /// nearest exported base. Returns a new reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr ToPython(object value)
    {
        var type = value.GetType();
        if (_combined.TryGetValue(type, out var combined))
        {
            return Wrap(combined, value);
        }

        IntPtr cls = IntPtr.Zero;
        Type? exportedClass = null;

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (_classes.TryGetValue(current, out cls))
            {
                exportedClass = current;
                break;
            }

            if (_types.TryGetValue(current, out var module))
            {
                throw new PyInteropException(
                    $"'{current.FullName}' is exported by Python module '{module.Name}', which has " +
                    "not been loaded into this interpreter.");
            }
        }

        // Exported interfaces the object implements that its exported class, if any, does
        // not: then it needs a class deriving from both.
        List<Type>? extra = null;
        foreach (var exported in _interfaces)
        {
            if (_classes.ContainsKey(exported) && exported.IsAssignableFrom(type) &&
                (exportedClass is null || !exported.IsAssignableFrom(exportedClass)))
            {
                (extra ??= []).Add(exported);
            }
        }

        if (extra is not null)
        {
            extra.RemoveAll(i => extra.Exists(j => j != i && i.IsAssignableFrom(j)));
            cls = exportedClass is null && extra.Count == 1 ? _classes[extra[0]] : Combine(type, cls, extra);
        }

        if (cls == IntPtr.Zero)
        {
            throw new PyInteropException($"Cannot convert .NET type '{type.FullName}' to Python.");
        }

        return Wrap(cls, value);
    }

    /// <summary>
    /// The Python class for <paramref name="type"/>, which is not exported: one deriving
    /// from its nearest exported class, if any, and the exported interfaces it adds. Made
    /// once per type. The caller holds the GIL.
    /// </summary>
    private static IntPtr Combine(Type type, IntPtr exportedClass, List<Type> interfaces)
    {
        var owned = new List<PyObject>();
        try
        {
            var bases = new List<object?>();
            if (exportedClass != IntPtr.Zero)
            {
                bases.Add(Track(exportedClass));
            }

            foreach (var exported in interfaces)
            {
                bases.Add(Track(_classes[exported]));
            }

            var module = _types.TryGetValue(interfaces[0], out var exportingModule) ? exportingModule.Name : "pydotnet";
            var cls = CallHelper("_combine", [type.Name, module, bases]);
            if (!_combined.TryAdd(type, cls))
            {
                NativeMethods.Py_DecRef(cls);
                cls = _combined[type];
            }

            return cls;
        }
        finally
        {
            foreach (var item in owned)
            {
                item.Dispose();
            }
        }

        PyObject Track(IntPtr borrowed)
        {
            var item = PyObject.FromBorrowedReference(borrowed);
            owned.Add(item);
            return item;
        }
    }

    /// <summary>
    /// Wraps <paramref name="value"/> as an opaque <c>pydotnet.Handle</c>. Returns a new
    /// reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr ToHandle(object value)
    {
        var cls = _handleClass;
        if (cls == IntPtr.Zero)
        {
            throw new PyInteropException(
                "pydotnet.Handle is not defined in this interpreter: no exported module has been loaded.");
        }

        return Wrap(cls, value);
    }

    /// <summary>
    /// Lends <paramref name="memory"/> to Python as a <c>memoryview</c>. Returns a new
    /// reference. The caller holds the GIL.
    /// </summary>
    internal static IntPtr ToMemoryView(PyMemoryResult memory)
    {
        // Memory also crosses outside exported methods (NumpyModule.FromMemory, for one),
        // where no module has been loaded yet to define the helper.
        if (_memoryview == IntPtr.Zero)
        {
            EnterHoldingGil();
            try
            {
                EnsureHelper();
            }
            finally
            {
                Monitor.Exit(_sync);
            }
        }

        return PyMemoryExport.ToMemoryView(memory, _memoryview);
    }

    /// <summary>
    /// Wraps an <c>arrow_array_stream</c> capsule as a <c>pydotnet.ArrowStream</c>, which
    /// takes over the reference. Returns a new reference. The caller holds the GIL.
    /// </summary>
    /// <param name="capsule">A new reference to the capsule; stolen, even on failure.</param>
    internal static IntPtr ToArrowStream(IntPtr capsule)
    {
        try
        {
            // Arrow data also crosses outside exported methods (ArrowExchange.Export), where
            // no module has been loaded yet to define the helper.
            if (_arrowStream == IntPtr.Zero)
            {
                EnterHoldingGil();
                try
                {
                    EnsureHelper();
                }
                finally
                {
                    Monitor.Exit(_sync);
                }
            }

            var args = NativeMethods.PyTuple_New(1);
            if (args == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            try
            {
                NativeMethods.Py_IncRef(capsule);
                _ = NativeMethods.PyTuple_SetItem(args, 0, capsule); // steals
                var stream = NativeMethods.PyObject_CallObject(_arrowStream, args);
                if (stream == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                    throw new PyInteropException("Could not wrap an Arrow stream for Python.");
                }

                return stream;
            }
            finally
            {
                NativeMethods.Py_DecRef(args);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(capsule);
        }
    }

    /// <summary>
    /// Wraps a <c>dltensor</c> capsule as a <c>pydotnet.DLPackArray</c> of the given shape,
    /// which takes over the reference. Returns a new reference. The caller holds the GIL.
    /// </summary>
    /// <param name="capsule">A new reference to the capsule; stolen, even on failure.</param>
    /// <param name="shape">The array's shape, shown to Python as a tuple.</param>
    internal static IntPtr ToDLPackArray(IntPtr capsule, IReadOnlyList<long> shape)
    {
        try
        {
            if (_dlpackArray == IntPtr.Zero)
            {
                EnterHoldingGil();
                try
                {
                    EnsureHelper();
                }
                finally
                {
                    Monitor.Exit(_sync);
                }
            }

            var dims = NativeMethods.PyTuple_New(shape.Count);
            if (dims == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            for (var i = 0; i < shape.Count; i++)
            {
                _ = NativeMethods.PyTuple_SetItem(dims, i, NativeMethods.PyLong_FromLongLong(shape[i])); // steals
            }

            var args = NativeMethods.PyTuple_New(2);
            if (args == IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(dims);
                PythonException.ThrowIfPythonErrorOccurred();
            }

            try
            {
                NativeMethods.Py_IncRef(capsule);
                _ = NativeMethods.PyTuple_SetItem(args, 0, capsule); // steals
                _ = NativeMethods.PyTuple_SetItem(args, 1, dims); // steals
                var array = NativeMethods.PyObject_CallObject(_dlpackArray, args);
                if (array == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                    throw new PyInteropException("Could not wrap a DLPack tensor for Python.");
                }

                return array;
            }
            finally
            {
                NativeMethods.Py_DecRef(args);
            }
        }
        finally
        {
            NativeMethods.Py_DecRef(capsule);
        }
    }

    private static IntPtr Wrap(IntPtr cls, object value)
    {
        var type = value.GetType();
        var handle = GCHandle.Alloc(value);
        var capsule = NativeMethods.PyCapsule_NewRaw(
            GCHandle.ToIntPtr(handle),
            _capsuleNamePin.AddrOfPinnedObject(),
            (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, void>)&CapsuleDestructor);

        if (capsule == IntPtr.Zero)
        {
            handle.Free();
            PythonException.ThrowIfPythonErrorOccurred();
            throw new PyInteropException("PyCapsule_New returned null while wrapping an exported object.");
        }

        try
        {
            var args = NativeMethods.PyTuple_New(2);
            if (args == IntPtr.Zero)
            {
                PythonException.ThrowIfPythonErrorOccurred();
            }

            try
            {
                NativeMethods.Py_IncRef(cls);
                _ = NativeMethods.PyTuple_SetItem(args, 0, cls); // steals
                NativeMethods.Py_IncRef(capsule);
                _ = NativeMethods.PyTuple_SetItem(args, 1, capsule); // steals

                var wrapped = NativeMethods.PyObject_CallObject(_wrap, args);
                if (wrapped == IntPtr.Zero)
                {
                    PythonException.ThrowIfPythonErrorOccurred();
                    throw new PyInteropException($"Could not wrap '{type.FullName}' for Python.");
                }

                return wrapped;
            }
            finally
            {
                NativeMethods.Py_DecRef(args);
            }
        }
        finally
        {
            // The wrapper holds its own reference; this one was only for the call.
            NativeMethods.Py_DecRef(capsule);
        }
    }

    /// <summary>
    /// Recovers the .NET object behind an exported class's instance. The caller holds the
    /// GIL. Returns <see langword="false"/> for anything else, with no Python error set.
    /// </summary>
    internal static bool TryUnwrap(IntPtr pyObj, out object? value)
    {
        value = null;

        var baseClass = _baseClass;
        if (baseClass == IntPtr.Zero || pyObj == IntPtr.Zero)
        {
            return false;
        }

        var isInstance = NativeMethods.PyObject_IsInstance(pyObj, baseClass);
        if (isInstance != 1)
        {
            if (isInstance < 0)
            {
                NativeMethods.PyErr_Clear();
            }

            return false;
        }

        var capsule = NativeMethods.PyObject_GetAttrString(pyObj, "_pydotnet_handle");
        if (capsule == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return false;
        }

        try
        {
            var pointer = NativeMethods.PyCapsule_GetPointerRaw(capsule, _capsuleNamePin.AddrOfPinnedObject());
            if (pointer == IntPtr.Zero)
            {
                NativeMethods.PyErr_Clear();
                return false;
            }

            value = GCHandle.FromIntPtr(pointer).Target;
            return value is not null;
        }
        finally
        {
            NativeMethods.Py_DecRef(capsule);
        }
    }

    /// <summary>
    /// Converts a Python argument to the exported <paramref name="targetType"/>. The caller
    /// holds the GIL.
    /// </summary>
    internal static object? FromPython(IntPtr pyObj, Type targetType)
    {
        if (TryUnwrap(pyObj, out var value) && targetType.IsInstanceOfType(value))
        {
            return value;
        }

        if (TypeConverter.IsNone(pyObj))
        {
            return null;
        }

        throw new PyInteropException(
            $"expected an instance of '{targetType.Name}', got '{TypeConverter.GetPythonTypeName(pyObj)}'");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void CapsuleDestructor(IntPtr capsule)
    {
        // Nothing here throws for a capsule this class made: GetPointer reports a mismatch
        // as a null return, and Free is called only on a handle that is allocated.
        var pointer = NativeMethods.PyCapsule_GetPointerRaw(capsule, _capsuleNamePin.AddrOfPinnedObject());
        if (pointer == IntPtr.Zero)
        {
            NativeMethods.PyErr_Clear();
            return;
        }

        var handle = GCHandle.FromIntPtr(pointer);
        if (handle.IsAllocated)
        {
            handle.Free();
        }
    }

    /// <summary>
    /// Releases the Python objects cached for this runtime. Called at shutdown with the GIL
    /// held. Registrations survive: they describe assemblies, not an interpreter.
    /// </summary>
    internal static void ReleaseCache()
    {
        EnterHoldingGil();
        try
        {
            foreach (var cls in _classes.Values)
            {
                NativeMethods.Py_DecRef(cls);
            }

            _classes.Clear();

            foreach (var cls in _combined.Values)
            {
                NativeMethods.Py_DecRef(cls);
            }

            _combined.Clear();
            _installed.Clear();

            foreach (var helper in _helpers)
            {
                helper.Dispose();
            }

            _helpers.Clear();

            if (_wrap != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_wrap);
                _wrap = IntPtr.Zero;
            }

            if (_memoryview != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_memoryview);
                _memoryview = IntPtr.Zero;
            }

            if (_arrowStream != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_arrowStream);
                _arrowStream = IntPtr.Zero;
            }

            if (_dlpackArray != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_dlpackArray);
                _dlpackArray = IntPtr.Zero;
            }

            if (_handleClass != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_handleClass);
                _handleClass = IntPtr.Zero;
            }

            if (_baseClass != IntPtr.Zero)
            {
                NativeMethods.Py_DecRef(_baseClass);
                _baseClass = IntPtr.Zero;
            }
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>
    /// Takes <see cref="_sync"/> from a thread that holds the GIL, releasing the GIL while
    /// it waits.
    /// </summary>
    /// <remarks>
    /// Installation runs Python code, and the interpreter hands the GIL to other threads
    /// while it does. A thread that then blocked on the lock with the GIL held would keep
    /// the installing thread from ever getting it back. Waiting without the GIL breaks
    /// that cycle: whoever holds the lock can always reacquire it.
    /// </remarks>
    private static void EnterHoldingGil()
    {
        if (Monitor.TryEnter(_sync))
        {
            return;
        }

        var threadState = NativeMethods.PyEval_SaveThread();
        try
        {
            Monitor.Enter(_sync);
        }
        finally
        {
            NativeMethods.PyEval_RestoreThread(threadState);
        }
    }
}
