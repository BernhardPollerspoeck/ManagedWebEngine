using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The engine-neutral steps of innerHTML, outerHTML and the insertAdjacent methods (#1474); parsing and serialization stay
/// the script host's.
/// </summary>
public static class MarkupOperations
{
    /// <summary>The position of the insertAdjacent methods, ASCII case-insensitive and lower-cased; null for anything else.</summary>
    public static string? Position(string where) => where.ToLowerInvariant() switch
    {
        "beforebegin" => "beforebegin",
        "afterbegin" => "afterbegin",
        "beforeend" => "beforeend",
        "afterend" => "afterend",
        _ => null,
    };

    /// <summary>The SyntaxError message of a position <see cref="Position"/> does not know.</summary>
    public static string PositionError(string method, string where) =>
        $"Failed to execute '{method}': the value provided ('{where}') is not one of 'beforeBegin', 'afterBegin', 'beforeEnd', or 'afterEnd'.";

    /// <summary>The DOM standard's "insert adjacent": the inserted node, or null before or after an element without a parent.</summary>
    public static Node? InsertAdjacent(Element target, string where, Node node) => where switch
    {
        "beforebegin" => target.ParentNode?.InsertBefore(node, target),
        "afterbegin" => target.InsertBefore(node, target.FirstChild),
        "beforeend" => target.AppendChild(node),
        _ => target.ParentNode?.InsertBefore(node, target.NextSibling),
    };

    /// <summary>
    /// The context element of insertAdjacentHTML: the parent for beforebegin and afterend, the element otherwise; a body for
    /// a context that is no element or the html element of an HTML document; null when there is none (a NoModificationAllowedError).
    /// </summary>
    public static Element? InsertAdjacentHtmlContext(Element target, string where)
    {
        Node? context = where is "beforebegin" or "afterend" ? target.ParentNode : target;
        if (context is null or Document)
        {
            return null;
        }

        if (context is not Element contextElement
            || (contextElement.IsHtml && contextElement.LocalName == "html"
                && string.Equals(contextElement.NodeDocument.ContentType, "text/html", StringComparison.Ordinal)))
        {
            contextElement = target.NodeDocument.CreateElement("body");
        }

        return contextElement;
    }

    /// <summary>The innerHTML setter's step after the parse: the fragment replaces the children (of a template, its content's).</summary>
    public static void ReplaceChildren(Element target, DocumentFragment fragment)
    {
        Node parent = target is TemplateElement template ? template.Content : target;
        while (parent.FirstChild is { } child)
        {
            parent.RemoveChild(child);
        }

        parent.AppendChild(fragment);
    }
}
