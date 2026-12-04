using System.Globalization;
using System.Reflection;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine side of an open inspector for one document: hands out the DOM tree one level at a time with the DOM's node ids,
/// remembers the nodes it handed out and reports their changes (as the document's mutation listener).
/// </summary>
internal sealed class DomInspector(Document document, Action<EngineMessage> publish, PageId page) : IDomMutationListener
{
    private readonly Dictionary<long, Node> _known = [];

    public Document Document => document;

    /// <summary>The node with this id (0 is the document): one handed out before, else searched in the document.</summary>
    public Node? Find(long nodeId)
    {
        if (nodeId == 0)
        {
            return document;
        }

        if (_known.TryGetValue(nodeId, out var known))
        {
            return known.NodeDocument == document ? known : null;
        }

        var found = Descendants(document).FirstOrDefault(n => n.NodeId == nodeId);
        if (found is not null)
        {
            _known[nodeId] = found;
        }

        return found;
    }

    public DomChildren Children(long requestId, long parentNodeId)
    {
        var children = new List<DomNode>();
        var attributes = new List<DomAttribute>();
        if (Find(parentNodeId) is { } parent)
        {
            // A shadow host shows its shadow root first, as "#shadow-root (open)", then its light DOM children.
            if (parent is Element { ShadowRoot: { } shadowRoot })
            {
                children.Add(Describe(shadowRoot));
            }

            foreach (var child in parent.ChildNodes)
            {
                if (IsShown(child))
                {
                    children.Add(Describe(child));
                    AddAttributes(child, attributes);
                }
            }
        }

        return new DomChildren(page, requestId, parentNodeId, [.. children], [.. attributes]);
    }

    /// <summary>The nodes from a child of the document down to <paramref name="node"/>, all remembered as handed out.</summary>
    public DomNode[] PathTo(Node node)
    {
        var path = new List<DomNode>();
        for (var current = node; current is not null && current is not Dom.Document; current = current.ParentNode ?? (current as ShadowRoot)?.Host)
        {
            path.Add(Describe(current));
        }

        path.Reverse();
        return [.. path];
    }

    public DomNode Describe(Node node)
    {
        _known[node.NodeId] = node;
        var count = node is Element { ShadowRoot: not null } ? 1 : 0;
        foreach (var child in node.ChildNodes)
        {
            count += IsShown(child) ? 1 : 0;
        }

        return node switch
        {
            ShadowRoot shadowRoot => new DomNode(node.NodeId, DomNodeKind.Other,
                shadowRoot.Mode == ShadowRootMode.Open ? "#shadow-root (open)" : "#shadow-root (closed)", string.Empty, count),
            Element element => new DomNode(node.NodeId, DomNodeKind.Element, element.LocalName, string.Empty, count),
            Dom.Text text => new DomNode(node.NodeId, DomNodeKind.Text, "#text", text.Data, count),
            Comment comment => new DomNode(node.NodeId, DomNodeKind.Comment, "#comment", comment.Data, count),
            DocumentType doctype => new DomNode(node.NodeId, DomNodeKind.DocumentType, doctype.Name, string.Empty, count),
            _ => new DomNode(node.NodeId, DomNodeKind.Other, node.NodeName, string.Empty, count),
        };
    }

    public void ChildrenChanged(Node parent, Node? addedOrNull, Node? removedOrNull, Node? previousSibling, Node? nextSibling)
    {
        if (parent is Document || _known.ContainsKey(parent.NodeId))
        {
            var count = parent is Element { ShadowRoot: not null } ? 1 : 0;
            foreach (var child in parent.ChildNodes)
            {
                count += IsShown(child) ? 1 : 0;
            }

            publish(new DomChildrenChanged(page, parent is Document ? 0 : parent.NodeId, count));
        }
    }

    public void AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue) => NodeChanged(element);

    public void CharacterDataChanged(CharacterData node, string oldValue) => NodeChanged(node);

    private void NodeChanged(Node node)
    {
        if (_known.ContainsKey(node.NodeId))
        {
            var attributes = new List<DomAttribute>();
            AddAttributes(node, attributes);
            publish(new DomNodeChanged(page, Describe(node), [.. attributes]));
        }
    }

    private static void AddAttributes(Node node, List<DomAttribute> attributes)
    {
        if (node is Element element)
        {
            foreach (var attribute in element.Attributes)
            {
                attributes.Add(new DomAttribute(node.NodeId, attribute.QualifiedName, attribute.Value));
            }
        }
    }

    private static bool IsShown(Node node) => node is not Dom.Text text || !string.IsNullOrWhiteSpace(text.Data);

    private static IEnumerable<Node> Descendants(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            for (var child = node.LastChild; child is not null; child = child.PreviousSibling)
            {
                stack.Push(child);
            }

            if (node is Element { ShadowRoot: { } shadowRoot })
            {
                stack.Push(shadowRoot);
            }
        }
    }
}

/// <summary>The inspector's views of a node: its styles as text, its box model and the highlight overlay.</summary>
internal static class InspectorData
{
    /// <summary>The DevTools overlay colours (Chrome's): content, padding, border, margin.</summary>
    public static readonly Color ContentColor = new(111, 168, 220, 168);
    public static readonly Color PaddingColor = new(147, 196, 125, 140);
    public static readonly Color BorderColor = new(255, 229, 153, 168);
    public static readonly Color MarginColor = new(246, 178, 107, 168);

    internal static readonly PropertyInfo[] ComputedProperties = typeof(ComputedStyle)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0 && p.Name != nameof(ComputedStyle.CustomProperties) && p.Name != "EqualityContract")
        .OrderBy(p => Kebab(p.Name), StringComparer.Ordinal)
        .ToArray();

    public static NodeStyles Styles(PageId page, long requestId, long nodeId, Element? element, IStyleEngine styleEngine)
    {
        if (element is null)
        {
            return new NodeStyles(page, requestId, nodeId, false, [], [], []);
        }

        var rules = new List<MatchedCssRule>();
        var declarations = new List<CssDeclarationEntry>();
        foreach (var matched in styleEngine.GetMatchedRules(element))
        {
            var index = rules.Count;
            rules.Add(matched.Rule is null
                ? new MatchedCssRule("element.style", element.NodeDocument.Url.Href, 0, CssRuleOrigin.StyleAttribute)
                : new MatchedCssRule(matched.Rule.SelectorText, SourceOf(matched), matched.Rule.Line, OriginOf(matched.Origin)));
            foreach (var declaration in matched.Declarations)
            {
                declarations.Add(new CssDeclarationEntry(index, Kebab(declaration.Declaration.Property.ToString()),
                    ValueText(declaration.Declaration.Value), declaration.Declaration.Important, declaration.Overridden));
            }
        }

        var computed = new List<ComputedCssProperty>();
        if (ElementStyle.Of(element)?.Style is { } style)
        {
            foreach (var property in ComputedProperties)
            {
                computed.Add(new ComputedCssProperty(Kebab(property.Name), ComputedText(property.GetValue(style))));
            }
        }

        return new NodeStyles(page, requestId, nodeId, true, [.. rules], [.. declarations], [.. computed]);
    }

    public static NodeBoxModel BoxModel(PageId page, long requestId, long nodeId, Node? node, FragmentTree? fragments)
    {
        if (node is null || fragments is null || FindBox(fragments.Root, fragments.Root.Offset, node, null) is not { } found)
        {
            return new NodeBoxModel(page, requestId, nodeId, false, default, default, default, default);
        }

        var (margin, border, padding, content) = Boxes(found);
        return new NodeBoxModel(page, requestId, nodeId, true, ToBoxRect(margin), ToBoxRect(border), ToBoxRect(padding), ToBoxRect(content));
    }

    /// <summary>The overlay items of the highlighted node in viewport coordinates at <paramref name="scroll"/>, empty if it has no box.</summary>
    public static IReadOnlyList<DisplayItem> Overlay(FragmentTree fragments, Node node, Point scroll)
    {
        if (FindBox(fragments.Root, fragments.Root.Offset, node, null) is not { } found)
        {
            return [];
        }

        var (margin, border, padding, content) = Boxes(found);
        var items = new List<DisplayItem>();
        Ring(items, margin, border, MarginColor, scroll);
        Ring(items, border, padding, BorderColor, scroll);
        Ring(items, padding, content, PaddingColor, scroll);
        items.Add(new FillRect(Move(content, scroll), ContentColor));
        return items;
    }

    private static void Ring(List<DisplayItem> items, Rect outer, Rect inner, Color color, Point scroll)
    {
        // Four strips between the outer and the inner rectangle, so the colours do not mix.
        AddRect(items, new Rect(outer.X, outer.Y, outer.Width, inner.Y - outer.Y), color, scroll);
        AddRect(items, new Rect(outer.X, inner.Y + inner.Height, outer.Width, outer.Y + outer.Height - inner.Y - inner.Height), color, scroll);
        AddRect(items, new Rect(outer.X, inner.Y, inner.X - outer.X, inner.Height), color, scroll);
        AddRect(items, new Rect(inner.X + inner.Width, inner.Y, outer.X + outer.Width - inner.X - inner.Width, inner.Height), color, scroll);
    }

    private static void AddRect(List<DisplayItem> items, Rect rect, Color color, Point scroll)
    {
        if (rect.Width > 0 && rect.Height > 0)
        {
            items.Add(new FillRect(Move(rect, scroll), color));
        }
    }

    private static Rect Move(Rect rect, Point scroll) => rect with { X = rect.X - scroll.X, Y = rect.Y - scroll.Y };

    private readonly record struct FoundBox(BoxFragment Box, Point Position, BoxFragment? Parent);

    // Depth first, positions summed from the root (document CSS px); the node's first box.
    private static FoundBox? FindBox(BoxFragment box, Point position, Node node, BoxFragment? parent)
    {
        if (box.Node == node && box.Box.Node == node)
        {
            return new FoundBox(box, position, parent);
        }

        foreach (var child in box.Children)
        {
            if (child is BoxFragment childBox
                && FindBox(childBox, new Point(position.X + child.Offset.X, position.Y + child.Offset.Y), node, box) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static (Rect Margin, Rect Border, Rect Padding, Rect Content) Boxes(FoundBox found)
    {
        var box = found.Box;
        var border = new Rect(found.Position.X, found.Position.Y, box.Size.Width, box.Size.Height);
        var padding = Inset(border, box.Border);
        var content = Inset(padding, box.Padding);
        var basis = found.Parent is { } parent
            ? parent.Size.Width - parent.Border.Left - parent.Border.Right - parent.Padding.Left - parent.Padding.Right
            : box.Size.Width;
        var style = box.Style;
        var margins = new Edges(Resolve(style.MarginTop, basis), Resolve(style.MarginRight, basis), Resolve(style.MarginBottom, basis),
            Resolve(style.MarginLeft, basis));
        var margin = new Rect(border.X - margins.Left, border.Y - margins.Top, border.Width + margins.Left + margins.Right,
            border.Height + margins.Top + margins.Bottom);
        return (margin, border, padding, content);
    }

    private static float Resolve(LengthPercentageAuto value, float basis) =>
        value.Kind is LengthKind.Length or LengthKind.Percentage || value.Calc is not null ? value.Resolve(basis) : 0;

    private static Rect Inset(Rect rect, Edges edges) => new(rect.X + edges.Left, rect.Y + edges.Top,
        Math.Max(0, rect.Width - edges.Left - edges.Right), Math.Max(0, rect.Height - edges.Top - edges.Bottom));

    private static BoxRect ToBoxRect(Rect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);

    private static string SourceOf(MatchedStyleRule matched) =>
        matched.Origin == CssOrigin.UserAgent ? "user agent" : matched.Sheet?.BaseUrl.Href ?? string.Empty;

    private static CssRuleOrigin OriginOf(CssOrigin origin) => origin switch
    {
        CssOrigin.UserAgent => CssRuleOrigin.UserAgent,
        CssOrigin.User => CssRuleOrigin.User,
        _ => CssRuleOrigin.Author,
    };

    /// <summary>"BorderTopWidth" to "border-top-width".</summary>
    internal static string Kebab(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]))
            {
                if (i > 0)
                {
                    builder.Append('-');
                }

                builder.Append(char.ToLowerInvariant(name[i]));
            }
            else
            {
                builder.Append(name[i]);
            }
        }

        return builder.ToString();
    }

    /// <summary>A declared value as CSS text.</summary>
    internal static string ValueText(CssValue value) => value switch
    {
        CssKeyword keyword => Kebab(keyword.Value.ToString()),
        CssWideKeyword wide => Kebab(wide.Value.ToString()),
        CssLength length => Number(length.Value) + LengthUnitText(length.Unit),
        CssPercentage percentage => Number(percentage.Value) + "%",
        CssNumber number => Number(number.Value),
        CssInteger integer => integer.Value.ToString(CultureInfo.InvariantCulture),
        CssColorValue color => ColorText(color.Value),
        CssString text => "\"" + text.Value + "\"",
        CssUrl url => "url(\"" + url.Value.Href + "\")",
        CssList list => string.Join(list.Separator == ListSeparator.Comma ? ", " : list.Separator == ListSeparator.Slash ? " / " : " ",
            list.Items.Select(ValueText)),
        CssUnresolved unresolved => unresolved.Text,
        CssCustomIdent ident => ident.Value,
        CssAngle angle => Number(angle.Value) + angle.Unit.ToString().ToLowerInvariant(),
        CssFlex flex => Number(flex.Value) + "fr",
        CssFunction function => function.Name + "(" + string.Join(", ", function.Arguments.Select(ValueText)) + ")",
        CssFitContent fit => "fit-content(" + ValueText(fit.Limit) + ")",
        CssCalc calc => "calc(" + string.Join(" + ", calc.Terms.Select(ValueText)) + ")",
        _ => value.GetType().Name,
    };

    private static string LengthUnitText(LengthUnit unit) => unit.ToString().ToLowerInvariant();

    /// <summary>A computed value as text: lengths in px, keywords in CSS spelling.</summary>
    internal static string ComputedText(object? value) => value switch
    {
        null => "none",
        float number => Number(number) + "px",
        int integer => integer.ToString(CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        string text => text,
        Enum keyword => Kebab(keyword.ToString()),
        Color color => ColorText(color),
        LengthPercentage length => length.Calc is not null ? "calc()" : Number(length.Value) + (length.IsPercentage ? "%" : "px"),
        LengthPercentageAuto length => length.Calc is not null ? "calc()" : length.Kind switch
        {
            LengthKind.Length => Number(length.Value) + "px",
            LengthKind.Percentage => Number(length.Value) + "%",
            _ => Kebab(length.Kind.ToString()),
        },
        System.Collections.IEnumerable items => string.Join(", ", items.Cast<object?>().Select(ComputedText)),
        _ => value.ToString() ?? string.Empty,
    };

    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string ColorText(Color color) => color.A == 255
        ? $"rgb({color.R}, {color.G}, {color.B})"
        : $"rgba({color.R}, {color.G}, {color.B}, {Number(color.A / 255f)})";
}
