using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral parts of custom elements (HTML 4.13, #1579): the HTML elements a customized built-in element may extend
/// and the tree walk of define, upgrade and the reactions, which both engines' registries use.
/// </summary>
public static class CustomElementRules
{
    // The HTML elements with an own interface (HTML's element index; an unknown name would be HTMLUnknownElement).
    private static readonly HashSet<string> KnownHtmlElements = new(StringComparer.Ordinal)
    {
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br",
        "button", "canvas", "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn",
        "dialog", "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3",
        "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label",
        "legend", "li", "link", "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript", "object", "ol",
        "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp", "script",
        "search", "section", "select", "slot", "small", "source", "span", "strong", "style", "sub", "summary", "sup",
        "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "track", "u", "ul",
        "var", "video", "wbr", "acronym", "basefont", "big", "center", "dir", "font", "frame", "frameset", "listing",
        "marquee", "nobr", "noembed", "noframes", "plaintext", "rb", "rtc", "strike", "tt", "xmp", "param",
    };

    /// <summary>Whether define's <c>extends</c> names an HTML element a customized built-in element may extend.</summary>
    public static bool IsExtendable(string localName) =>
        !Element.IsValidCustomElementName(localName) && KnownHtmlElements.Contains(localName);

    /// <summary>The inclusive descendant elements of <paramref name="root"/> in tree order (a snapshot, so callers may mutate).</summary>
    public static List<Element> InclusiveDescendantElements(Node root)
    {
        var elements = new List<Element>();
        var node = root;
        while (node is not null)
        {
            if (node is Element element)
            {
                elements.Add(element);
            }

            if (node.FirstChild is { } first)
            {
                node = first;
                continue;
            }

            while (node is not null && node != root && node.NextSibling is null)
            {
                node = node.ParentNode;
            }

            node = node is null || node == root ? null : node.NextSibling;
        }

        return elements;
    }
}
