using System.Collections.Immutable;

using Microsoft.CodeAnalysis;

namespace PyDotNet.Generators;

/// <summary>
/// A class exported with <c>[assembly: PyExport(typeof(T))]</c>: one the author does not
/// own, so cannot mark with <c>[PyIgnore]</c> or <c>[PyName]</c>. Its settings come from the
/// attribute instead, and diagnostics point at the attribute.
/// </summary>
internal sealed class ForeignExport(Location location, string? name, ImmutableArray<string> ignore)
{
    private static readonly SymbolDisplayFormat _parameterType = SymbolDisplayFormat.MinimallyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private readonly ImmutableHashSet<string> _ignore = ignore
        .Select(Normalize)
        .ToImmutableHashSet(StringComparer.Ordinal);

    /// <summary>Where the attribute is, which every diagnostic about the class points at.</summary>
    internal Location Location { get; } = location;

    /// <summary>The Python class name the attribute gives, if any.</summary>
    internal string? Name { get; } = name;

    /// <summary>
    /// Whether the attribute's <c>Ignore</c> names <paramref name="member"/>, by its C# name
    /// (every overload) or by its signature (one overload).
    /// </summary>
    internal bool Ignores(ISymbol member)
    {
        if (_ignore.IsEmpty)
        {
            return false;
        }

        if (member is not IMethodSymbol method)
        {
            return _ignore.Contains(member.Name);
        }

        var name = method.MethodKind == MethodKind.Constructor ? ".ctor" : method.Name;
        return _ignore.Contains(name) || _ignore.Contains(Signature(method));
    }

    /// <summary>
    /// The signature <c>Ignore</c> matches, such as <c>Append(char)</c> or <c>.ctor(int, int)</c>:
    /// parameter types as C# writes them, without namespaces.
    /// </summary>
    internal static string Signature(IMethodSymbol method)
    {
        var name = method.MethodKind == MethodKind.Constructor ? ".ctor" : method.Name;
        var parameters = method.Parameters.Select(p => p.Type.ToDisplayString(_parameterType));
        return Normalize($"{name}({string.Join(",", parameters)})");
    }

    /// <summary>
    /// Orders overloads by how naturally Python reaches them: fewer parameters first, then,
    /// position by position, the types Python's own values convert to most directly.
    /// </summary>
    /// <remarks>
    /// <c>str</c> converts to <c>string</c>, and both <c>int</c> and <c>float</c> to
    /// <c>double</c>, so <c>double</c> ranks above the integer types: <c>Math.Max(2, 3.5)</c>
    /// works where <c>Math.Max(long, long)</c> would reject <c>3.5</c>. The order is stable,
    /// so equally ranked overloads keep their declaration order.
    /// </remarks>
    internal static IEnumerable<IMethodSymbol> ByPreference(IEnumerable<IMethodSymbol> overloads) =>
        overloads
            .Select((method, index) => (method, index))
            .OrderBy(o => o.method.Parameters.Length)
            .ThenBy(o => o.method.Parameters.Select(p => Rank(p.Type)).ToArray(), RankComparer.Instance)
            .ThenBy(o => o.index)
            .Select(o => o.method);

    private static int Rank(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_String => 0,
        SpecialType.System_Double => 1,
        SpecialType.System_Int64 => 2,
        SpecialType.System_Int32 => 3,
        SpecialType.System_Boolean => 4,
        _ => 5,
    };

    private static string Normalize(string signature) =>
        new(signature.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private sealed class RankComparer : IComparer<int[]>
    {
        internal static readonly RankComparer Instance = new();

        public int Compare(int[]? x, int[]? y)
        {
            x ??= [];
            y ??= [];
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
            {
                var order = x[i].CompareTo(y[i]);
                if (order != 0)
                {
                    return order;
                }
            }

            return x.Length.CompareTo(y.Length);
        }
    }
}
