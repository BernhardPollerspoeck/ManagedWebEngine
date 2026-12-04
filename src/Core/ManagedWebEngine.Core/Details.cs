using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// The details element (HTML 4.11.1): its summary opens and closes it by click, Enter or Space; details elements with the
/// same name close each other; a change of the open attribute queues a toggle event.
/// </summary>
internal static class Details
{
    /// <summary>The first summary child of <paramref name="details"/>, the one that opens and closes it; null if it has none.</summary>
    internal static Element? SummaryOf(Element details)
    {
        for (var child = details.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == "summary")
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>True for the summary of a details element (its first summary child).</summary>
    internal static bool IsSummary(Element element) =>
        element.IsHtml && element.LocalName == "summary" && element.ParentElement is { IsHtml: true, LocalName: "details" } details
        && SummaryOf(details) == element;

    /// <summary>The activation behaviour of a summary (or of the default legend of a details element without one).</summary>
    internal static void Toggle(Element details)
    {
        if (details.HasAttribute("open"))
        {
            details.RemoveAttribute("open");
        }
        else
        {
            details.SetAttribute("open", string.Empty);
        }
    }

    /// <summary>
    /// The details elements of the same tree as <paramref name="details"/> with the same non-empty name that are open, which
    /// close when it opens (the exclusive accordion).
    /// </summary>
    internal static List<Element> OpenOfGroup(Element details)
    {
        var result = new List<Element>();
        var name = details.GetAttribute("name");
        if (string.IsNullOrEmpty(name))
        {
            return result;
        }

        Node root = details;
        while (root.ParentNode is { } parent)
        {
            root = parent;
        }

        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is Element { IsHtml: true, LocalName: "details" } other && other != details && other.HasAttribute("open")
                && other.GetAttribute("name") == name)
            {
                result.Add(other);
            }

            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                stack.Push(child);
            }
        }

        return result;
    }
}
