using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace PyDotNet.Generators;

/// <summary>Python names derived from .NET ones.</summary>
internal static class Naming
{
    private static readonly HashSet<string> _keywords = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class",
        "continue", "def", "del", "elif", "else", "except", "finally", "for", "from",
        "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass",
        "raise", "return", "try", "while", "with", "yield",
    };

    /// <summary>
    /// <c>AddNumbers</c> → <c>add_numbers</c>, <c>HTTPServer</c> → <c>http_server</c>,
    /// <c>firstValue</c> → <c>first_value</c>.
    /// </summary>
    internal static string ToSnakeCase(string name)
    {
        var builder = new StringBuilder(name.Length + 4);

        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var previous = i > 0 ? name[i - 1] : '\0';
                var next = i + 1 < name.Length ? name[i + 1] : '\0';

                var boundary = i > 0 && previous != '_' &&
                    (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && char.IsLower(next)));

                if (boundary)
                {
                    builder.Append('_');
                }

                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    /// <summary>A Python keyword gets a trailing underscore, as PEP 8 suggests.</summary>
    internal static string AvoidKeyword(string name) => _keywords.Contains(name) ? name + "_" : name;

    internal static bool IsValidIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name) || _keywords.Contains(name))
        {
            return false;
        }

        if (!(name[0] == '_' || IsAsciiLetter(name[0])))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(c == '_' || IsAsciiLetter(c) || (c >= '0' && c <= '9')))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    /// <summary>The default module name: the assembly name, lower-cased, made an identifier.</summary>
    internal static string DefaultModuleName(string assemblyName)
    {
        var builder = new StringBuilder(assemblyName.Length);
        foreach (var c in assemblyName.ToLowerInvariant())
        {
            builder.Append(c == '_' || IsAsciiLetter(c) || (c >= '0' && c <= '9') ? c : '_');
        }

        if (builder.Length == 0 || char.IsDigit(builder[0]))
        {
            builder.Insert(0, '_');
        }

        return AvoidKeyword(builder.ToString());
    }

    /// <summary>A Python name used as a C# identifier in generated code.</summary>
    internal static string CSharpIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>The <c>[PyName]</c> on <paramref name="symbol"/>, if any.</summary>
    /// <summary>
    /// The default Python name of a class exported with <c>[assembly: PyExport(typeof(T))]</c>:
    /// its name, and for a closed generic its type arguments' names after it, such as
    /// <c>QueueOfString</c> or <c>DictionaryOfStringAndInt32</c>.
    /// </summary>
    internal static string ForeignName(INamedTypeSymbol type) =>
        type.TypeArguments.IsEmpty
            ? type.Name
            : type.Name + "Of" + string.Join("And", type.TypeArguments.Select(ArgumentName));

    private static string ArgumentName(ITypeSymbol argument) => argument switch
    {
        INamedTypeSymbol named => ForeignName(named),
        IArrayTypeSymbol array => "ArrayOf" + ArgumentName(array.ElementType),
        _ => argument.Name,
    };

    internal static string? ExplicitName(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "PyDotNet.Exports.PyNameAttribute" &&
                attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is string name)
            {
                return name;
            }
        }

        return null;
    }

    internal static bool HasAttribute(ISymbol symbol, string fullName)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == fullName)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The Python module <paramref name="assembly"/> exports into.</summary>
    internal static string ModuleName(IAssemblySymbol assembly)
    {
        foreach (var attribute in assembly.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == "PyDotNet.Exports.PyModuleAttribute" &&
                attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is string name)
            {
                return name;
            }
        }

        return DefaultModuleName(assembly.Name);
    }
}
