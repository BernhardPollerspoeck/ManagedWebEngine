using System.Text;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Conformance.Html5Lib;

/// <summary>Serializes our DOM into the html5lib tree format ("| " lines, two spaces of indentation per level).</summary>
internal static class TreeFormat
{
    public static string Serialize(IEnumerable<Node> nodes)
    {
        var builder = new StringBuilder();
        foreach (var node in nodes)
        {
            Write(node, 0, builder);
        }

        return builder.ToString().TrimEnd('\n');
    }

    private static void Write(Node node, int depth, StringBuilder builder)
    {
        var indent = new string(' ', depth * 2);
        switch (node)
        {
            case DocumentType doctype:
                builder.Append("| ").Append(indent).Append("<!DOCTYPE ").Append(doctype.Name);
                if (doctype.PublicId.Length > 0 || doctype.SystemId.Length > 0)
                {
                    builder.Append(" \"").Append(doctype.PublicId).Append("\" \"").Append(doctype.SystemId).Append('"');
                }

                builder.Append(">\n");
                break;
            case Comment comment:
                builder.Append("| ").Append(indent).Append("<!-- ").Append(comment.Data).Append(" -->\n");
                break;
            case Text text:
                builder.Append("| ").Append(indent).Append('"').Append(text.Data).Append("\"\n");
                break;
            case Element element:
                builder.Append("| ").Append(indent).Append('<').Append(ElementName(element)).Append(">\n");
                var attributes = new List<string>();
                foreach (var attribute in element.Attributes)
                {
                    attributes.Add($"{AttributeName(attribute)}=\"{attribute.Value}\"");
                }

                attributes.Sort(StringComparer.Ordinal);
                foreach (var attribute in attributes)
                {
                    builder.Append("| ").Append(indent).Append("  ").Append(attribute).Append('\n');
                }

                if (element is TemplateElement template)
                {
                    builder.Append("| ").Append(indent).Append("  content\n");
                    foreach (var child in template.Content.ChildNodes)
                    {
                        Write(child, depth + 2, builder);
                    }
                }

                foreach (var child in element.ChildNodes)
                {
                    Write(child, depth + 1, builder);
                }

                break;
        }
    }

    private static string ElementName(Element element) => element.NamespaceUri switch
    {
        Namespaces.Svg => "svg " + element.LocalName,
        Namespaces.MathML => "math " + element.LocalName,
        _ => element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName,
    };

    private static string AttributeName(Dom.Attribute attribute) => attribute.NamespaceUri switch
    {
        Namespaces.XLink => "xlink " + attribute.LocalName,
        Namespaces.Xml => "xml " + attribute.LocalName,
        Namespaces.Xmlns => "xmlns " + attribute.LocalName,
        _ => attribute.QualifiedName,
    };
}
