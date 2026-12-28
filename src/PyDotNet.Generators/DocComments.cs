using System.Text;
using System.Xml.Linq;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace PyDotNet.Generators;

/// <summary>
/// Reads the <c>&lt;summary&gt;</c> of an XML doc comment, for use as a docstring.
/// </summary>
/// <remarks>
/// Read from the syntax trivia rather than <see cref="ISymbol.GetDocumentationCommentXml"/>,
/// which returns nothing unless the project generates a documentation file: a docstring
/// should not depend on that setting. A symbol from a referenced assembly has no syntax,
/// and its comment comes from the XML documentation shipped beside that assembly, when
/// there is one.
/// </remarks>
internal static class DocComments
{
    private static readonly string[] _paragraphBreak = ["\n\n"];

    internal static string? Summary(ISymbol symbol)
    {
        if (symbol.DeclaringSyntaxReferences.IsEmpty)
        {
            return FromMetadata(symbol);
        }

        foreach (var node in symbol.DeclaringSyntaxReferences.Select(r => CommentedNode(r.GetSyntax())))
        {
            // A primary constructor is declared by its type's declaration, whose comment
            // describes the type, not the constructor.
            if (symbol is not ITypeSymbol && node is Microsoft.CodeAnalysis.CSharp.Syntax.TypeDeclarationSyntax)
            {
                continue;
            }
            var text = new StringBuilder();

            foreach (var trivia in node.GetLeadingTrivia())
            {
                if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
                {
                    foreach (var trimmed in trivia.ToFullString().Split('\n').Select(line => line.TrimStart()))
                    {
                        text.AppendLine(trimmed.StartsWith("///", StringComparison.Ordinal) ? trimmed.Substring(3) : trimmed);
                    }
                }
                else if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                {
                    // Without a documentation file the compiler does not parse doc comments,
                    // and each /// line arrives as an ordinary comment.
                    var comment = trivia.ToString();
                    if (comment.StartsWith("///", StringComparison.Ordinal) && !comment.StartsWith("////", StringComparison.Ordinal))
                    {
                        text.AppendLine(comment.Substring(3));
                    }
                }
            }

            if (text.Length == 0)
            {
                continue;
            }

            try
            {
                var summary = XElement.Parse("<doc>" + text + "</doc>").Element("summary");
                if (summary is not null)
                {
                    var flattened = Flatten(summary);
                    return flattened.Length == 0 ? null : flattened;
                }
            }
            catch (System.Xml.XmlException)
            {
                // A malformed comment is the compiler's to report; it just has no docstring.
            }
        }

        return null;
    }

    private static string? FromMetadata(ISymbol symbol)
    {
        // A member of a constructed generic, such as List<int>.Add, is documented on its
        // definition.
        var xml = symbol.OriginalDefinition.GetDocumentationCommentXml(expandIncludes: true);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            var summary = XElement.Parse(xml).Element("summary");
            if (summary is null)
            {
                return null;
            }

            var flattened = Flatten(summary);
            return flattened.Length == 0 ? null : flattened;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The node a declaration's comment is attached to. A field's comment sits on its
    /// declaration, which may declare several fields.
    /// </summary>
    private static SyntaxNode CommentedNode(SyntaxNode node) =>
        node is Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax { Parent.Parent: { } declaration }
            ? declaration
            : node;

    private static string Flatten(XElement element)
    {
        var builder = new StringBuilder();
        Append(element, builder);

        // Collapse the comment's own line breaks and indentation into single spaces, but
        // keep the blank line a <para> leaves as a paragraph break.
        var paragraphs = builder.ToString().Split(_paragraphBreak, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(
            "\n\n",
            paragraphs
                .Select(p => string.Join(" ", p.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
                .Where(p => p.Length > 0));
    }

    private static void Append(XElement element, StringBuilder builder)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    builder.Append(text.Value.Replace('\n', ' ').Replace('\r', ' '));
                    break;

                case XElement child when child.Name.LocalName is "see" or "seealso":
                    var reference = (string?)child.Attribute("cref") ?? (string?)child.Attribute("langword") ?? (string?)child.Attribute("href");
                    builder.Append(child.IsEmpty ? ShortName(reference) : child.Value);
                    break;

                case XElement child when child.Name.LocalName is "paramref" or "typeparamref":
                    builder.Append((string?)child.Attribute("name"));
                    break;

                case XElement child when child.Name.LocalName == "para":
                    builder.Append("\n\n");
                    Append(child, builder);
                    builder.Append("\n\n");
                    break;

                case XElement child:
                    Append(child, builder);
                    break;
            }
        }
    }

    private static string ShortName(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return string.Empty;
        }

        // "M:Ns.Type.Method(System.Int32)" → "Method"; "true" stays "true".
        var name = reference!;
        var colon = name.IndexOf(':');
        if (colon >= 0)
        {
            name = name.Substring(colon + 1);
        }

        var parenthesis = name.IndexOf('(');
        if (parenthesis >= 0)
        {
            name = name.Substring(0, parenthesis);
        }

        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name.Substring(dot + 1) : name;
    }
}
