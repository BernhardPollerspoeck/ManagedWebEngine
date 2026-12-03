using System.Text;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// Serializes a node and its descendants to HTML, following the HTML standard's "serializing HTML fragments" (for a
/// document: the doctype and the root element, like a document's outer HTML in DevTools).
/// </summary>
internal static class HtmlSerializer
{
    private static readonly HashSet<string> VoidElements =
    [
        "area", "base", "basefont", "bgsound", "br", "col", "embed", "frame", "hr", "img", "input", "keygen", "link", "meta",
        "param", "source", "track", "wbr",
    ];

    private static readonly HashSet<string> RawTextElements =
        ["style", "script", "xmp", "iframe", "noembed", "noframes", "plaintext"];

    /// <summary>The node itself and its descendants (outer HTML); for a document its children.</summary>
    public static string Serialize(Node node)
    {
        var builder = new StringBuilder();
        if (node is Document or DocumentFragment)
        {
            AppendChildren(builder, node);
        }
        else
        {
            AppendNode(builder, node);
        }

        return builder.ToString();
    }

    /// <summary>The children of the node (inner HTML); for a template its content's children.</summary>
    public static string SerializeChildren(Node node)
    {
        var builder = new StringBuilder();
        AppendChildren(builder, node);
        return builder.ToString();
    }

    private static void AppendChildren(StringBuilder builder, Node parent)
    {
        var children = parent is TemplateElement template ? template.Content : parent;
        for (var child = children.FirstChild; child is not null; child = child.NextSibling)
        {
            AppendNode(builder, child);
        }
    }

    private static void AppendNode(StringBuilder builder, Node node)
    {
        switch (node)
        {
            case Element element:
                AppendElement(builder, element);
                break;

            case Comment comment:
                builder.Append("<!--").Append(comment.Data).Append("-->");
                break;

            case ProcessingInstruction instruction:
                builder.Append("<?").Append(instruction.Target).Append(' ').Append(instruction.Data).Append('>');
                break;

            case DocumentType doctype:
                builder.Append("<!DOCTYPE ").Append(doctype.Name).Append('>');
                break;

            case Dom.Text text:
                // noscript counts as raw text only with scripting enabled; this engine has no JavaScript yet.
                if (text.ParentNode is Element { IsHtml: true } parent && RawTextElements.Contains(parent.LocalName))
                {
                    builder.Append(text.Data);
                }
                else
                {
                    AppendEscaped(builder, text.Data, attributeMode: false);
                }

                break;
        }
    }

    private static void AppendElement(StringBuilder builder, Element element)
    {
        var name = IsHtmlSvgOrMathMl(element) || element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName;
        builder.Append('<').Append(name);
        foreach (var attribute in element.Attributes)
        {
            builder.Append(' ').Append(AttributeName(attribute)).Append("=\"");
            AppendEscaped(builder, attribute.Value, attributeMode: true);
            builder.Append('"');
        }

        builder.Append('>');
        if (element.IsHtml && VoidElements.Contains(element.LocalName))
        {
            return;
        }

        AppendChildren(builder, element);
        builder.Append("</").Append(name).Append('>');
    }

    private static bool IsHtmlSvgOrMathMl(Element element) =>
        element.NamespaceUri is Namespaces.Html or Namespaces.Svg or Namespaces.MathML;

    private static string AttributeName(Dom.Attribute attribute) => attribute.NamespaceUri switch
    {
        null => attribute.LocalName,
        Namespaces.Xml => "xml:" + attribute.LocalName,
        Namespaces.Xmlns => attribute.LocalName == "xmlns" ? "xmlns" : "xmlns:" + attribute.LocalName,
        Namespaces.XLink => "xlink:" + attribute.LocalName,
        _ => attribute.QualifiedName,
    };

    private static void AppendEscaped(StringBuilder builder, string value, bool attributeMode)
    {
        foreach (var c in value)
        {
            switch (c)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case ' ':
                    builder.Append("&nbsp;");
                    break;
                case '"' when attributeMode:
                    builder.Append("&quot;");
                    break;
                case '<' when !attributeMode:
                    builder.Append("&lt;");
                    break;
                case '>' when !attributeMode:
                    builder.Append("&gt;");
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }
    }
}
