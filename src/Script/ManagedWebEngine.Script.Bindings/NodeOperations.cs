using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The tree steps of Node, ParentNode and ChildNode that both engines' bindings call (#1474): the element siblings, the
/// "convert nodes into a node" of append/prepend/before/after/replaceWith, compareDocumentPosition and the document base URL.
/// </summary>
public static class NodeOperations
{
    /// <summary>The first element from <paramref name="start"/> on, forward or backward through the siblings.</summary>
    public static Element? ElementSibling(Node? start, bool forward)
    {
        for (var node = start; node is not null; node = forward ? node.NextSibling : node.PreviousSibling)
        {
            if (node is Element element)
            {
                return element;
            }
        }

        return null;
    }

    /// <summary>The number of element children (ParentNode.childElementCount).</summary>
    public static int ChildElementCount(Node parent)
    {
        var count = 0;
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>The first following sibling of <paramref name="self"/> that is not one of <paramref name="nodes"/>.</summary>
    public static Node? ViableNextSibling(Node self, IReadOnlySet<Node> nodes)
    {
        var next = self.NextSibling;
        while (next is not null && nodes.Contains(next))
        {
            next = next.NextSibling;
        }

        return next;
    }

    /// <summary>The first preceding sibling of <paramref name="self"/> that is not one of <paramref name="nodes"/>.</summary>
    public static Node? ViablePreviousSibling(Node self, IReadOnlySet<Node> nodes)
    {
        var previous = self.PreviousSibling;
        while (previous is not null && nodes.Contains(previous))
        {
            previous = previous.PreviousSibling;
        }

        return previous;
    }

    /// <summary>
    /// The DOM standard's "convert nodes into a node": each item is a node or the string of a new Text node; one node is
    /// returned as it is, several are moved into a new DocumentFragment.
    /// </summary>
    public static Node ConvertNodesIntoNode(Document document, IReadOnlyList<object> nodesOrStrings)
    {
        var nodes = new List<Node>(nodesOrStrings.Count);
        foreach (var item in nodesOrStrings)
        {
            nodes.Add(item as Node ?? document.CreateTextNode((string)item));
        }

        if (nodes.Count == 1)
        {
            return nodes[0];
        }

        var fragment = document.CreateDocumentFragment();
        foreach (var node in nodes)
        {
            fragment.AppendChild(node);
        }

        return fragment;
    }

    /// <summary>
    /// ParentNode.replaceChildren: the nodes (and strings as Text nodes) become the only children of <paramref name="parent"/>;
    /// nothing at all empties it. The pre-insertion checks run before anything is removed (HierarchyRequestError).
    /// </summary>
    public static void ReplaceChildren(Node parent, IReadOnlyList<object> nodesOrStrings)
    {
        var node = nodesOrStrings.Count == 0
            ? parent.NodeDocument.CreateDocumentFragment()
            : ConvertNodesIntoNode(parent.NodeDocument, nodesOrStrings);
        parent.EnsureCanReplaceAllWith(node);
        parent.ReplaceAll(node);
    }

    /// <summary>ChildNode.before: the nodes go before <paramref name="self"/>, after its viable previous sibling.</summary>
    public static void Before(Node self, IReadOnlyList<object> nodesOrStrings)
    {
        if (self.ParentNode is not { } parent)
        {
            return;
        }

        var viablePrevious = ViablePreviousSibling(self, NodesOf(nodesOrStrings));
        var node = ConvertNodesIntoNode(self.NodeDocument, nodesOrStrings);
        parent.InsertBefore(node, viablePrevious is null ? parent.FirstChild : viablePrevious.NextSibling);
    }

    /// <summary>ChildNode.after: the nodes go before the viable next sibling of <paramref name="self"/>.</summary>
    public static void After(Node self, IReadOnlyList<object> nodesOrStrings)
    {
        if (self.ParentNode is not { } parent)
        {
            return;
        }

        var viableNext = ViableNextSibling(self, NodesOf(nodesOrStrings));
        parent.InsertBefore(ConvertNodesIntoNode(self.NodeDocument, nodesOrStrings), viableNext);
    }

    /// <summary>ChildNode.replaceWith: the nodes take the place of <paramref name="self"/>.</summary>
    public static void ReplaceWith(Node self, IReadOnlyList<object> nodesOrStrings)
    {
        if (self.ParentNode is not { } parent)
        {
            return;
        }

        var viableNext = ViableNextSibling(self, NodesOf(nodesOrStrings));
        var node = ConvertNodesIntoNode(self.NodeDocument, nodesOrStrings);
        if (self.ParentNode == parent)
        {
            parent.ReplaceChild(node, self);
        }
        else
        {
            parent.InsertBefore(node, viableNext);
        }
    }

    private static HashSet<Node> NodesOf(IReadOnlyList<object> nodesOrStrings) => [.. nodesOrStrings.OfType<Node>()];

    /// <summary>
    /// compareDocumentPosition (DOM 4.4); attributes are no nodes of their own here. Disconnected nodes are preceding or
    /// following consistently for the pair.
    /// </summary>
    public static int CompareDocumentPosition(Node self, Node other)
    {
        if (self == other)
        {
            return 0;
        }

        if (self.GetRootNode() != other.GetRootNode())
        {
            return 1 | 32 | (RuntimeHelpers.GetHashCode(other) < RuntimeHelpers.GetHashCode(self) ? 2 : 4);
        }

        if (other.Contains(self))
        {
            return 8 | 2;
        }

        if (self.Contains(other))
        {
            return 16 | 4;
        }

        return Dom.Range.CompareTreeOrder(other, self) < 0 ? 2 : 4;
    }

    /// <summary>
    /// The document base URL (HTML): the href of the first base element with one, in tree order, parsed against the
    /// document's URL; otherwise the document's URL.
    /// </summary>
    public static string DocumentBaseUrl(Document document)
    {
        static Element? FirstBaseWithHref(Element element)
        {
            if (element.LocalName == HtmlNames.Base && element.IsHtml && element.HasAttribute("href"))
            {
                return element;
            }

            for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                if (FirstBaseWithHref(child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        return document.DocumentElement is { } root && FirstBaseWithHref(root) is { } baseElement
            && Url.TryParse(baseElement.GetAttribute("href")!, document.Url, out var url) && url is not null
            ? url.Href
            : document.Url.Href;
    }

    /// <summary>The descendant elements of a root that getElementsByTagName(name) collects (DOM 4.4 "list of elements with qualified name").</summary>
    public static Func<Element, bool> TagNameFilter(Node root, string name)
    {
        if (name == "*")
        {
            return static _ => true;
        }

        var lowerName = name.ToLowerInvariant();
        var html = string.Equals(root.NodeDocument.ContentType, "text/html", StringComparison.Ordinal);
        return element => QualifiedName(element) == (html && element.IsHtml ? lowerName : name);
    }

    /// <summary>The elements getElementsByClassName(classNames) collects: every class of the list (none for an empty list).</summary>
    public static Func<Element, bool> ClassNameFilter(string classNames)
    {
        var classes = classNames.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
        return element => classes.Length > 0 && classes.All(name => element.ClassList.Contains(name));
    }

    /// <summary>An element's qualified name: the prefix and the local name.</summary>
    public static string QualifiedName(Element element) => element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName;

    /// <summary>
    /// The attribute of an element by qualified name (getAttributeNode, NamedNodeMap.getNamedItem): lower-cased first for an
    /// HTML element in an HTML document.
    /// </summary>
    public static Dom.Attribute? FindAttribute(Element element, string qualifiedName)
    {
        var name = element.IsHtml && string.Equals(element.NodeDocument.ContentType, "text/html", StringComparison.Ordinal)
            ? qualifiedName.ToLowerInvariant()
            : qualifiedName;
        foreach (var attribute in element.Attributes)
        {
            if (attribute.QualifiedName == name)
            {
                return attribute;
            }
        }

        return null;
    }

    /// <summary>toggleAttribute(name, force): whether the attribute is there afterwards.</summary>
    public static bool ToggleAttribute(Element element, string name, bool? force)
    {
        if (!element.HasAttribute(name))
        {
            if (force != false)
            {
                element.SetAttribute(name, string.Empty);
                return true;
            }

            return false;
        }

        if (force != true)
        {
            element.RemoveAttribute(name);
            return false;
        }

        return true;
    }

    /// <summary>substringData(offset, count) of CharacterData: an offset past the length is an IndexSizeError.</summary>
    public static string SubstringData(CharacterData data, int offset, int count)
    {
        var text = data.Data;
        if (offset > text.Length)
        {
            throw new DomException("IndexSizeError", "The offset is outside the data.");
        }

        return text.Substring(offset, Math.Min(count, text.Length - offset));
    }

    /// <summary>Text.wholeText: the data of the contiguous Text nodes around this one, in order.</summary>
    public static string WholeText(Text text)
    {
        Node first = text;
        while (first.PreviousSibling is Text previous)
        {
            first = previous;
        }

        var whole = new System.Text.StringBuilder();
        for (Node? node = first; node is Text t; node = node.NextSibling)
        {
            whole.Append(t.Data);
        }

        return whole.ToString();
    }
}
