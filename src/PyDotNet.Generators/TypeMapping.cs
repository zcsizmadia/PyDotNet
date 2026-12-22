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
            var elements = new List<string>();
            foreach (var element in named.TupleElements)
            {
                var mapped = Map(element.Type, toPython);
                if (mapped is null)
                {
                    return null;
                }

                elements.Add(mapped);
            }

            return $"tuple[{string.Join(", ", elements)}]";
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
