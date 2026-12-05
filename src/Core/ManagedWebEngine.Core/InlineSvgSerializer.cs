using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Serialises an inline &lt;svg&gt; (#1267) into a standalone SVG document for the vector image decoder: the subtree with
/// every element's computed SVG presentation properties written as attributes (so page CSS applies and currentcolor
/// resolves to the element's color), &lt;style&gt; kept, and the targets of &lt;use href="#id"&gt; and url(#id) that live
/// elsewhere in the document (sprite sheets in a hidden &lt;svg&gt;) copied into a &lt;defs&gt; at the end. Scripts, comments
/// and content in other namespaces (foreignObject's HTML) are left out.
/// </summary>
internal static class InlineSvgSerializer
{
    // The properties written from the computed style; their attributes in the DOM are replaced.
    private static readonly HashSet<string> PresentationAttributes =
    [
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "opacity", "fill-opacity",
        "stroke-opacity", "fill-rule", "display", "visibility", "color",
    ];

    // The root's own size attributes and its style attribute (the CSS box's properties), replaced by the drawn size.
    private static readonly HashSet<string> RootSizeAttributes = ["width", "height", "x", "y", "style"];

    /// <summary>The document of <paramref name="root"/>, its outer size the drawn size in CSS px.</summary>
    public static string Serialize(Element root, float width, float height)
    {
        ArgumentNullException.ThrowIfNull(root);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        CollectIds(root, ids);
        var pending = new Queue<Element>();
        var builder = new StringBuilder();
        builder.Append("<svg xmlns=\"").Append(Namespaces.Svg).Append("\" xmlns:xlink=\"").Append(Namespaces.XLink).Append('"');
        builder.Append(" width=\"").Append(Number(width)).Append("\" height=\"").Append(Number(height)).Append('"');
        AppendAttributes(builder, root, computed: true, isRoot: true, root, ids, pending);
        builder.Append('>');
        AppendChildren(builder, root, computed: true, root, ids, pending);
        if (pending.Count > 0)
        {
            // Copied targets keep their own attributes only: inside a <use> they inherit from the <use>, as in the source.
            builder.Append("<defs>");
            while (pending.TryDequeue(out var target))
            {
                AppendElement(builder, target, computed: false, root, ids, pending);
            }

            builder.Append("</defs>");
        }

        builder.Append("</svg>");
        return builder.ToString();
    }

    private static void CollectIds(Element element, HashSet<string> ids)
    {
        if (element.GetAttribute("id") is { Length: > 0 } id)
        {
            ids.Add(id);
        }

        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            CollectIds(child, ids);
        }
    }

    private static void AppendChildren(StringBuilder builder, Element parent, bool computed, Element root, HashSet<string> ids, Queue<Element> pending)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            switch (child)
            {
                case Element element:
                    AppendElement(builder, element, computed, root, ids, pending);
                    break;
                case Dom.Text text:
                    AppendEscaped(builder, text.Data, attribute: false);
                    break;
            }
        }
    }

    private static void AppendElement(StringBuilder builder, Element element, bool computed, Element root, HashSet<string> ids, Queue<Element> pending)
    {
        if (element.NamespaceUri != Namespaces.Svg || element.LocalName is "script" or "foreignObject")
        {
            return;
        }

        builder.Append('<').Append(element.LocalName);
        AppendAttributes(builder, element, computed, isRoot: false, root, ids, pending);
        builder.Append('>');
        AppendChildren(builder, element, computed, root, ids, pending);
        builder.Append("</").Append(element.LocalName).Append('>');
    }

    private static void AppendAttributes(StringBuilder builder, Element element, bool computed, bool isRoot, Element root, HashSet<string> ids,
        Queue<Element> pending)
    {
        var style = computed && element.LocalName != "style" ? ElementStyle.Of(element)?.Style : null;
        var attributes = element.Attributes;
        for (var i = 0; i < attributes.Count; i++)
        {
            var attribute = attributes[i];
            string name;
            if (attribute.NamespaceUri is null)
            {
                if ((style is not null && PresentationAttributes.Contains(attribute.LocalName))
                    || (isRoot && RootSizeAttributes.Contains(attribute.LocalName))
                    || attribute.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                    || attribute.LocalName.StartsWith("xmlns", StringComparison.Ordinal))
                {
                    continue;
                }

                // The SVG parser reads references from xlink:href (an "xlink:href" without its namespace is the same).
                name = attribute.LocalName is "href" or "xlink:href" ? "xlink:href" : attribute.LocalName;
                if (name == "xlink:href" && attribute.LocalName != "href" && HasPlainHref(element))
                {
                    continue;
                }
            }
            else if (attribute.NamespaceUri == Namespaces.XLink)
            {
                if (attribute.LocalName == "href" && HasPlainHref(element))
                {
                    // SVG 2: href wins over xlink:href; it was written above.
                    continue;
                }

                name = "xlink:" + attribute.LocalName;
            }
            else if (attribute.NamespaceUri == Namespaces.Xml)
            {
                name = "xml:" + attribute.LocalName;
            }
            else
            {
                continue;
            }

            if (!IsXmlName(name))
            {
                continue;
            }

            Reference(attribute.Value, name == "xlink:href", element, root, ids, pending);
            builder.Append(' ').Append(name).Append("=\"");
            AppendEscaped(builder, attribute.Value, attribute: true);
            builder.Append('"');
        }

        if (style is not null)
        {
            AppendComputed(builder, style, element, root, ids, pending);
        }
    }

    private static void AppendComputed(StringBuilder builder, ComputedStyle style, Element element, Element root, HashSet<string> ids, Queue<Element> pending)
    {
        Paint(builder, "fill", style.Fill, style.Color, style.FillOpacity, "fill-opacity", element, root, ids, pending);
        Paint(builder, "stroke", style.Stroke, style.Color, style.StrokeOpacity, "stroke-opacity", element, root, ids, pending);
        Attribute(builder, "stroke-width", Number(style.StrokeWidth));
        Attribute(builder, "stroke-linecap", style.StrokeLinecap.ToString().ToLowerInvariant());
        Attribute(builder, "stroke-linejoin", style.StrokeLinejoin.ToString().ToLowerInvariant());
        Attribute(builder, "stroke-dasharray", style.StrokeDasharray ?? "none");
        // The outer <svg>'s own opacity is the replaced box's, which paint applies around the whole image already.
        Attribute(builder, "opacity", Number(ReferenceEquals(element, root) ? 1 : style.Opacity));
        Attribute(builder, "fill-rule", style.FillRule.ToString().ToLowerInvariant());
        Attribute(builder, "display", style.Display.Outside == DisplayOutside.None ? "none" : "inline");
        Attribute(builder, "visibility", style.Visibility.ToString().ToLowerInvariant());
        Attribute(builder, "color", Hex(style.Color));
    }

    // A paint as an attribute. A translucent color's alpha goes into the matching opacity (which the SVG parser reads
    // reliably), a transparent one is none; none and url() keep the opacity as it is, as descendants inherit it.
    private static void Paint(StringBuilder builder, string name, SvgPaint paint, Color currentColor, float opacity, string opacityName,
        Element element, Element root, HashSet<string> ids, Queue<Element> pending)
    {
        var color = paint.Kind == SvgPaintKind.CurrentColor ? currentColor : paint.Color;
        if (paint.Kind == SvgPaintKind.Reference)
        {
            Reference("url(#" + paint.Reference + ")", isHref: false, element, root, ids, pending);
            Attribute(builder, name, "url(#" + paint.Reference + ")");
        }
        else if (paint.Kind == SvgPaintKind.None || color.A == 0)
        {
            Attribute(builder, name, "none");
        }
        else
        {
            Attribute(builder, name, Hex(color));
            opacity *= color.A / 255f;
        }

        Attribute(builder, opacityName, Number(opacity));
    }

    // Queues the element a "#id" href or a url(#id) points to when it is outside the serialised subtree.
    private static void Reference(string value, bool isHref, Element element, Element root, HashSet<string> ids, Queue<Element> pending)
    {
        string? id = null;
        if (isHref)
        {
            id = value.StartsWith('#') ? value[1..] : null;
        }
        else if (value.IndexOf("url(", StringComparison.OrdinalIgnoreCase) is var start and >= 0)
        {
            var end = value.IndexOf(')', start);
            var inner = end < 0 ? string.Empty : value[(start + 4)..end].Trim().Trim('"', '\'');
            id = inner.StartsWith('#') ? inner[1..] : null;
        }

        if (string.IsNullOrEmpty(id) || ids.Contains(id) || element.NodeDocument.GetElementById(id) is not { } target
            || target.NamespaceUri != Namespaces.Svg || IsInclusiveAncestor(target, root))
        {
            return;
        }

        ids.Add(id);
        CollectIds(target, ids);
        pending.Enqueue(target);
    }

    private static bool HasPlainHref(Element element)
    {
        for (var i = 0; i < element.Attributes.Count; i++)
        {
            if (element.Attributes[i] is { NamespaceUri: null, LocalName: "href" })
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsInclusiveAncestor(Element candidate, Element element)
    {
        for (Node? node = element; node is not null; node = node.ParentNode)
        {
            if (ReferenceEquals(node, candidate))
            {
                return true;
            }
        }

        return false;
    }

    private static void Attribute(StringBuilder builder, string name, string value) =>
        builder.Append(' ').Append(name).Append("=\"").Append(value).Append('"');

    private static string Hex(Color color) => string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}");

    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool IsXmlName(string name)
    {
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':'))
            {
                return false;
            }
        }

        return true;
    }

    private static void AppendEscaped(StringBuilder builder, string text, bool attribute)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '&':
                    builder.Append("&amp;");
                    break;
                case '<':
                    builder.Append("&lt;");
                    break;
                case '>':
                    builder.Append("&gt;");
                    break;
                case '"' when attribute:
                    builder.Append("&quot;");
                    break;
                default:
                    // Characters XML 1.0 does not allow are dropped.
                    if (c >= ' ' || c is '\t' or '\n' or '\r')
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }
    }
}
