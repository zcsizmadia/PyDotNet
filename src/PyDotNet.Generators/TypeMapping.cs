using Microsoft.CodeAnalysis;

namespace PyDotNet.Generators;

/// <summary>
/// Which .NET types can cross the boundary, and how each is spelled in a <c>.pyi</c> stub.
/// </summary>
/// <remarks>
/// Mirrors <c>TypeConverter</c> in the core library: what it can convert from Python is the
/// parameter set, and what it can convert to Python is the return set, which is wider. A
/// type accepted here that the converter then refuses would surface as a runtime error
/// instead of a build error, so the two must change together.
/// </remarks>
internal sealed class TypeMapping(string currentModule)
{
    /// <summary>The imports the stub needs, as full lines.</summary>
    internal SortedSet<string> Imports { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Classes this assembly exports with <c>[assembly: PyExport(typeof(T))]</c>, by their
    /// Python names. They carry no attribute of their own to recognize them by.
    /// </summary>
    internal Dictionary<ITypeSymbol, string> ForeignExports { get; } = new(SymbolEqualityComparer.Default);

    /// <summary>The Python name of a class this module exports.</summary>
    internal string ExportedName(INamedTypeSymbol type) =>
        ForeignExports.TryGetValue(type, out var name) ? name : Naming.ExplicitName(type) ?? type.Name;

    /// <summary>
    /// The stub spelling of <paramref name="type"/> as a parameter, or <see langword="null"/>
    /// if a Python value cannot be converted to it.
    /// </summary>
    internal string? Parameter(ITypeSymbol type) => Map(type, toPython: false);

    /// <summary>
    /// The stub spelling of <paramref name="type"/> as a result, or <see langword="null"/>
    /// if it cannot be converted to Python.
    /// </summary>
    internal string? Return(ITypeSymbol type) => Map(type, toPython: true);

    /// <summary>A method's return type, which may also be void or awaitable.</summary>
    internal string? MethodReturn(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Void)
        {
            return "None";
        }

        if (type is INamedTypeSymbol { IsGenericType: false } plain && IsTaskLike(plain))
        {
            Imports.Add("from collections.abc import Awaitable");
            return "Awaitable[None]";
        }

        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic &&
            IsTaskLike(generic.ConstructedFrom))
        {
            var result = Return(generic.TypeArguments[0]);
            if (result is null)
            {
                return null;
            }

            Imports.Add("from collections.abc import Awaitable");
            return $"Awaitable[{result}]";
        }

        return Return(type);
    }

    /// <summary>
    /// Whether the exporting assembly references PyDotNet.Arrow, which exchanges
    /// Apache.Arrow data with Python. Without it, Arrow types cross as handles.
    /// </summary>
    internal bool ArrowAvailable { get; set; }

    /// <summary>The Apache.Arrow type <paramref name="type"/> is, if one PyDotNet.Arrow exchanges.</summary>
    internal static ArrowKind? ArrowType(ITypeSymbol type) =>
        type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) switch
        {
            "global::Apache.Arrow.RecordBatch" => ArrowKind.RecordBatch,
            "global::Apache.Arrow.Ipc.IArrowArrayStream" => ArrowKind.Stream,
            _ => null,
        };

    /// <summary>The Apache.Arrow type of a result: the type itself, or a task's result.</summary>
    internal static ArrowKind? ArrowResultType(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic && IsTaskLike(generic.ConstructedFrom)
            ? ArrowType(generic.TypeArguments[0])
            : ArrowType(type);

    /// <summary>The stub spelling of an Arrow parameter: what Python may pass.</summary>
    internal string ArrowParameterStub(ArrowKind kind)
    {
        Imports.Add("from pydotnet import ArrowStreamExportable");
        if (kind == ArrowKind.Stream)
        {
            return "ArrowStreamExportable";
        }

        Imports.Add("from pydotnet import ArrowArrayExportable");
        return "ArrowArrayExportable | ArrowStreamExportable";
    }

    /// <summary>
    /// The stub spelling of an Arrow result, exported as a <c>pydotnet.ArrowStream</c>:
    /// a <c>RecordBatch</c> or <c>IArrowArrayStream</c>, or a task of one. Null for anything
    /// else, or without PyDotNet.Arrow.
    /// </summary>
    internal string? ArrowReturn(ITypeSymbol type, out HandleKind kind)
    {
        kind = HandleKind.None;
        if (!ArrowAvailable)
        {
            return null;
        }

        var isTask = type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic && IsTaskLike(generic.ConstructedFrom);
        var result = isTask ? ((INamedTypeSymbol)type).TypeArguments[0] : type;
        if (ArrowType(result) is null)
        {
            return null;
        }

        Imports.Add("from pydotnet import ArrowStream");
        var stub = result.NullableAnnotation == NullableAnnotation.Annotated ? "ArrowStream | None" : "ArrowStream";
        if (!isTask)
        {
            kind = HandleKind.Arrow;
            return stub;
        }

        kind = HandleKind.ArrowAsync;
        Imports.Add("from collections.abc import Awaitable");
        return $"Awaitable[{stub}]";
    }

    /// <summary>
    /// The stub spelling of a result lent to Python as a <c>memoryview</c>, without copying:
    /// a <c>Memory&lt;T&gt;</c> or <c>ReadOnlyMemory&lt;T&gt;</c> of a primitive number, or a
    /// <c>Task</c> or <c>ValueTask</c> of one. Null for anything else.
    /// </summary>
    internal string? MemoryReturn(ITypeSymbol type, out HandleKind kind)
    {
        kind = HandleKind.None;

        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic &&
            IsTaskLike(generic.ConstructedFrom))
        {
            if (!IsLendableMemory(generic.TypeArguments[0]))
            {
                return null;
            }

            kind = HandleKind.MemoryAsync;
            Imports.Add("from collections.abc import Awaitable");
            return "Awaitable[memoryview]";
        }

        if (!IsLendableMemory(type))
        {
            return null;
        }

        kind = HandleKind.Memory;
        return "memoryview";
    }

    private static bool IsLendableMemory(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named &&
        named.ConstructedFrom.ToDisplayString() is "System.Memory<T>" or "System.ReadOnlyMemory<T>" &&
        IsBufferElement(named.TypeArguments[0]);

    /// <summary>Whether a buffer's elements can be <paramref name="type"/>: a primitive number.</summary>
    private static bool IsBufferElement(ITypeSymbol type) =>
        type.SpecialType is
            SpecialType.System_Byte or SpecialType.System_SByte or
            SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or
            SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double;

    /// <summary>
    /// For a <c>Span&lt;T&gt;</c> or <c>ReadOnlySpan&lt;T&gt;</c> parameter over a Python
    /// buffer, its element type and whether the method may write to it; otherwise
    /// <see langword="null"/>. <c>T</c> must be a primitive number a buffer format names.
    /// </summary>
    internal static (ITypeSymbol Element, bool Writable)? SpanParameter(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named)
        {
            return null;
        }

        bool writable;
        switch (named.ConstructedFrom.ToDisplayString())
        {
            case "System.Span<T>":
                writable = true;
                break;

            case "System.ReadOnlySpan<T>":
                writable = false;
                break;

            default:
                return null;
        }

        var element = named.TypeArguments[0];
        return IsBufferElement(element) ? (element, writable) : null;
    }

    /// <summary>The stub spelling of a span parameter: any object with a buffer (PEP 688).</summary>
    /// <summary>Whether <paramref name="type"/> is a <c>DLPackTensor</c>, imported from any DLPack producer.</summary>
    internal static bool IsDLPackParameter(ITypeSymbol type) =>
        type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString() == "PyDotNet.Types.DLPackTensor";

    /// <summary>The stub spelling of a DLPack parameter: anything with <c>__dlpack__</c>.</summary>
    internal string DLPackStub()
    {
        Imports.Add("from pydotnet import DLPackExportable");
        return "DLPackExportable";
    }

    internal string SpanStub()
    {
        // collections.abc.Buffer is new in Python 3.12, and the wheel supports 3.11. A stub is
        // never imported, only read by type checkers, which all bundle typing_extensions.
        Imports.Add("from typing_extensions import Buffer");
        return "Buffer";
    }

    /// <summary>
    /// The stub spelling of a method's return type when it crosses as a handle: the type
    /// itself, or the result of a <c>Task&lt;T&gt;</c> or <c>ValueTask&lt;T&gt;</c>. Null if
    /// a handle cannot hold it either.
    /// </summary>
    internal string? MethodReturnHandle(ITypeSymbol type, out HandleKind kind)
    {
        kind = HandleKind.None;

        if (type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } generic &&
            IsTaskLike(generic.ConstructedFrom))
        {
            var result = Handle(generic.TypeArguments[0]);
            if (result is null)
            {
                return null;
            }

            kind = generic.ConstructedFrom.Name == "Task" ? HandleKind.Task : HandleKind.ValueTask;
            Imports.Add("from collections.abc import Awaitable");
            return $"Awaitable[{result}]";
        }

        var handle = Handle(type);
        if (handle is not null)
        {
            kind = HandleKind.Direct;
        }

        return handle;
    }

    /// <summary>
    /// The stub spelling of a handle to <paramref name="type"/>, or <see langword="null"/>
    /// if a handle cannot hold it.
    /// </summary>
    internal string? Handle(ITypeSymbol type)
    {
        var bare = type.WithNullableAnnotation(NullableAnnotation.None);
        if (!CanBeHandle(bare))
        {
            return null;
        }

        Imports.Add("from typing import Literal");
        Imports.Add("from pydotnet import Handle");

        var spelled = $"Handle[Literal['{bare.ToDisplayString()}']]";
        return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated
            ? spelled + " | None"
            : spelled;
    }

    /// <summary>
    /// Whether a handle can hold a <paramref name="type"/>. Not a by-ref-like type, which
    /// cannot be boxed; not a pointer or an open type parameter; and not a shape the
    /// converter recognizes, such as a collection, tuple, nullable or task, whose
    /// unsupported element is the real problem and is reported as such. Nor a primitive or
    /// an enum: Python has a number for those, and a handle it cannot make would turn a
    /// missing conversion into an unusable parameter instead of a build error.
    /// </summary>
    internal static bool CanBeHandle(ITypeSymbol type)
    {
        if (type.IsRefLikeType || type is not INamedTypeSymbol named)
        {
            return false;
        }

        if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct or TypeKind.Interface or TypeKind.Delegate))
        {
            return false;
        }

        // Value types with a special type are the primitives (and IntPtr); reference ones
        // such as IDisposable are ordinary interfaces a handle holds well.
        if ((named.IsValueType && named.SpecialType != SpecialType.None) || named.SpecialType == SpecialType.System_Void ||
            named.IsTupleType || ContainsTypeParameter(named))
        {
            return false;
        }

        return !_shapes.Contains(named.ConstructedFrom.ToDisplayString()) && !IsTaskLike(named.ConstructedFrom);
    }

    private static readonly HashSet<string> _shapes = new(StringComparer.Ordinal)
    {
        "System.Nullable<T>",
        "System.ReadOnlyMemory<T>",
        "System.Collections.Generic.List<T>",
        "System.Collections.Generic.IList<T>",
        "System.Collections.Generic.ICollection<T>",
        "System.Collections.Generic.IEnumerable<T>",
        "System.Collections.Generic.IReadOnlyList<T>",
        "System.Collections.Generic.IReadOnlyCollection<T>",
        "System.Collections.Generic.Dictionary<TKey, TValue>",
        "System.Collections.Generic.IDictionary<TKey, TValue>",
    };

    private static bool ContainsTypeParameter(INamedTypeSymbol type) =>
        type.TypeArguments.Any(argument =>
            argument is ITypeParameterSymbol ||
            (argument is INamedTypeSymbol nested && ContainsTypeParameter(nested)));

    private static bool IsTaskLike(INamedTypeSymbol type)
    {
        var name = type.ToDisplayString();
        return name is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask"
            or "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>";
    }

    internal static bool IsCancellationToken(ITypeSymbol type) =>
        type.ToDisplayString() == "System.Threading.CancellationToken";

    private string? Map(ITypeSymbol type, bool toPython)
    {
        // Matched by name below, and a display name would carry the "?" of an annotation.
        var mapped = MapCore(type.WithNullableAnnotation(NullableAnnotation.None), toPython);

        // A nullable reference type admits None, which both directions convert.
        if (mapped is not null && type.IsReferenceType &&
            type.NullableAnnotation == NullableAnnotation.Annotated && mapped != "Any")
        {
            return mapped + " | None";
        }

        return mapped;
    }

    private string? MapCore(ITypeSymbol type, bool toPython)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_String:
                return "str";
            case SpecialType.System_Boolean:
                return "bool";
            case SpecialType.System_Int32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
                return "int";
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_UInt32:
                return toPython ? "int" : null;
            case SpecialType.System_Char:
                return toPython ? "str" : null;
            case SpecialType.System_Double:
            case SpecialType.System_Single:
                return "float";
            case SpecialType.System_Decimal:
                Imports.Add("import decimal");
                return "decimal.Decimal";
            case SpecialType.System_DateTime:
                Imports.Add("import datetime");
                return "datetime.datetime";
            case SpecialType.System_Object:
                Imports.Add("from typing import Any");
                return "Any";
        }

        // .NET memory lent to a DLPack consumer: a result only. A parameter takes a
        // DLPackTensor instead, which the wrapper imports itself (DLPackParameter).
        if (toPython && type.ToDisplayString() == "PyDotNet.Types.DLPackArray")
        {
            Imports.Add("from pydotnet import DLPackArray");
            return "DLPackArray";
        }

        if (type is IArrayTypeSymbol array)
        {
            if (array.Rank != 1)
            {
                return null;
            }

            if (array.ElementType.SpecialType == SpecialType.System_Byte)
            {
                return "bytes";
            }

            var element = Map(array.ElementType, toPython);
            return element is null ? null : Sequence(element, toPython);
        }

        if (type is not INamedTypeSymbol named)
        {
            return null;
        }

        if (ForeignExports.TryGetValue(named, out var foreignName))
        {
            return foreignName;
        }

        if (Naming.HasAttribute(named, "PyDotNet.Exports.PyExportAttribute"))
        {
            var name = Naming.ExplicitName(named) ?? named.Name;
            var module = Naming.ModuleName(named.ContainingAssembly);
            if (module == currentModule)
            {
                return name;
            }

            Imports.Add($"import {module}");
            return $"{module}.{name}";
        }

        // Any PyObject subclass converts to Python; from Python the converter produces a
        // plain PyObject, so only that type is accepted as a parameter.
        if (toPython ? InheritsFrom(named, "PyDotNet.Types.PyObject") : named.ToDisplayString() == "PyDotNet.Types.PyObject")
        {
            Imports.Add("from typing import Any");
            return "Any";
        }

        var display = named.ConstructedFrom.ToDisplayString();
        switch (display)
        {
            case "System.Numerics.BigInteger":
                return "int";
            case "System.Numerics.Complex":
                return "complex";
            case "System.Guid":
                Imports.Add("import uuid");
                return toPython ? "uuid.UUID" : "uuid.UUID | str";
            case "System.DateTimeOffset":
                Imports.Add("import datetime");
                return "datetime.datetime";
            case "System.TimeSpan":
                Imports.Add("import datetime");
                return "datetime.timedelta";
            case "System.DateOnly":
                Imports.Add("import datetime");
                return "datetime.date";
            case "System.TimeOnly":
                Imports.Add("import datetime");
                return "datetime.time";
            case "System.ReadOnlyMemory<T>" when toPython && named.TypeArguments[0].SpecialType == SpecialType.System_Byte:
                return "bytes";
            case "System.Nullable<T>":
                var underlying = Map(named.TypeArguments[0], toPython);
                return underlying is null ? null : underlying + " | None";
            case "System.Collections.Generic.List<T>":
            case "System.Collections.Generic.IList<T>":
            case "System.Collections.Generic.ICollection<T>":
            case "System.Collections.Generic.IEnumerable<T>":
            case "System.Collections.Generic.IReadOnlyList<T>":
            case "System.Collections.Generic.IReadOnlyCollection<T>":
                var item = Map(named.TypeArguments[0], toPython);
                return item is null ? null : Sequence(item, toPython);
            case "System.Collections.Generic.Dictionary<TKey, TValue>":
            case "System.Collections.Generic.IDictionary<TKey, TValue>":
                if (!toPython)
                {
                    return null;
                }

                var key = Map(named.TypeArguments[0], toPython);
                var value = Map(named.TypeArguments[1], toPython);
                return key is null || value is null ? null : $"dict[{key}, {value}]";
        }

        if (named.IsTupleType && named.TupleElements.Length <= 7)
        {
            var elements = named.TupleElements.Select(element => Map(element.Type, toPython)).ToList();

            return elements.Contains(null) ? null : $"tuple[{string.Join(", ", elements)}]";
        }

        return null;
    }

    private string Sequence(string element, bool toPython)
    {
        if (toPython)
        {
            return $"list[{element}]";
        }

        Imports.Add("from collections.abc import Sequence");
        return $"Sequence[{element}]";
    }

    private static bool InheritsFrom(INamedTypeSymbol type, string fullName)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == fullName)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>How a value crossing as a handle is wrapped on its way to Python.</summary>
internal enum HandleKind
{
    /// <summary>Not a handle.</summary>
    None,

    /// <summary>The value itself.</summary>
    Direct,

    /// <summary>Not a handle: memory lent to Python as a <c>memoryview</c>.</summary>
    Memory,

    /// <summary>Not a handle: a task's memory result, lent to Python as a <c>memoryview</c>.</summary>
    MemoryAsync,

    /// <summary>Not a handle: Arrow data handed to Python as a <c>pydotnet.ArrowStream</c>.</summary>
    Arrow,

    /// <summary>Not a handle: a task's Arrow result, handed to Python as a <c>pydotnet.ArrowStream</c>.</summary>
    ArrowAsync,

    /// <summary>The result of a <c>Task&lt;T&gt;</c>.</summary>
    Task,

    /// <summary>The result of a <c>ValueTask&lt;T&gt;</c>.</summary>
    ValueTask,
}

/// <summary>An Apache.Arrow type PyDotNet.Arrow exchanges with Python.</summary>
internal enum ArrowKind
{
    /// <summary><c>Apache.Arrow.RecordBatch</c>.</summary>
    RecordBatch,

    /// <summary><c>Apache.Arrow.Ipc.IArrowArrayStream</c>.</summary>
    Stream,
}
