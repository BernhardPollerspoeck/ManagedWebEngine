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
            AppendNode(builder, node, null);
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

    /// <summary>
    /// <c>getHTML</c> (HTML "serializing HTML fragments" with shadow roots): the children of the node, a shadow host's
    /// shadow root as a <c>&lt;template shadowrootmode&gt;</c> before its children when it is serializable and
    /// <paramref name="serializableShadowRoots"/> is set, or when it is one of <paramref name="shadowRoots"/>.
    /// </summary>
    public static string SerializeChildren(Node node, bool serializableShadowRoots, IReadOnlyCollection<ShadowRoot> shadowRoots)
    {
        var builder = new StringBuilder();
        var options = new ShadowRootOptions(serializableShadowRoots, shadowRoots);
        // The node's own shadow root comes first, as for every host below it.
        if (node is Element element)
        {
            AppendShadowRoot(builder, element, options);
        }

        AppendChildren(builder, node, options);
        return builder.ToString();
    }

    private static void AppendChildren(StringBuilder builder, Node parent, ShadowRootOptions? shadowRoots = null)
    {
        var children = parent is TemplateElement template ? template.Content : parent;
        for (var child = children.FirstChild; child is not null; child = child.NextSibling)
        {
            AppendNode(builder, child, shadowRoots);
        }
    }

    private static void AppendNode(StringBuilder builder, Node node, ShadowRootOptions? shadowRoots)
    {
        switch (node)
        {
            case Element element:
                AppendElement(builder, element, shadowRoots);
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
                // noscript counts as raw text only when its document has scripting enabled (HTML 13.3).
                if (text.ParentNode is Element { IsHtml: true } parent && (RawTextElements.Contains(parent.LocalName)
                    || (parent.LocalName == "noscript" && parent.NodeDocument.ScriptingEnabled)))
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

    private static void AppendElement(StringBuilder builder, Element element, ShadowRootOptions? shadowRoots)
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

        AppendShadowRoot(builder, element, shadowRoots);
        AppendChildren(builder, element, shadowRoots);
        builder.Append("</").Append(name).Append('>');
    }

    // A shadow host's shadow root as a <template shadowrootmode> when it is serializable and serializableShadowRoots is set, or
    // when it is one of the named shadow roots.
    private static void AppendShadowRoot(StringBuilder builder, Element element, ShadowRootOptions? shadowRoots)
    {
        if (shadowRoots is { } options && element.ShadowRoot is { } root
            && ((options.Serializable && root.Serializable) || options.Roots.Contains(root)))
        {
            builder.Append("<template shadowrootmode=\"").Append(root.Mode == ShadowRootMode.Open ? "open" : "closed").Append('"');
            if (root.DelegatesFocus)
            {
                builder.Append(" shadowrootdelegatesfocus=\"\"");
            }

            if (root.Serializable)
            {
                builder.Append(" shadowrootserializable=\"\"");
            }

            if (root.Clonable)
            {
                builder.Append(" shadowrootclonable=\"\"");
            }

            builder.Append('>');
            AppendChildren(builder, root, shadowRoots);
            builder.Append("</template>");
        }
    }

    private readonly record struct ShadowRootOptions(bool Serializable, IReadOnlyCollection<ShadowRoot> Roots);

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
