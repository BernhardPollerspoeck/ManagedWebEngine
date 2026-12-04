using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page as text for <see cref="PageText"/>, read from the fragments so only rendered, visible text appears and in the
/// order of layout. A text node counts once, at its first fragment, with its white space collapsed; every block container
/// with lines starts a paragraph; a paragraph inside h1 to h6 starts with "#" by level; a link is marked "[n] " before its
/// first text and its bounds are the union of all its fragments.
/// </summary>
internal static class PageTextBuilder
{
    public static (string Text, PageTextLink[] Links) Build(FragmentTree fragments, Url baseUrl)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        ArgumentNullException.ThrowIfNull(baseUrl);
        var state = new State(baseUrl);
        Walk(fragments.Root, 0, 0, state);
        state.EndParagraph();

        var links = state.Links.Select((link, i) => new PageTextLink(i + 1, Collapse(link.Text.ToString()).Trim(), link.Href,
            link.Bounds.X, link.Bounds.Y, link.Bounds.Width, link.Bounds.Height)).ToArray();
        return (string.Join("\n\n", state.Paragraphs), links);
    }

    private static void Walk(Fragment fragment, float originX, float originY, State state)
    {
        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        switch (fragment)
        {
            case BoxFragment box:
                var startsParagraph = box.Children.Any(child => child is LineFragment);
                var outerHeading = state.Heading;
                if (startsParagraph)
                {
                    state.EndParagraph();
                    state.Heading = HeadingLevel(box.Node);
                }

                foreach (var child in box.Children)
                {
                    Walk(child, x, y, state);
                }

                if (startsParagraph)
                {
                    state.EndParagraph();
                    state.Heading = outerHeading;
                }

                break;

            case LineFragment line:
                foreach (var child in line.Children)
                {
                    Walk(child, x, y, state);
                }

                break;

            case TextFragment text when text.Style.Visibility == Visibility.Visible:
                AddContent(text.Node, text.Node is Dom.Text { Data: var data } ? data : null, new Rect(x, y, fragment.Size.Width,
                    fragment.Size.Height), state);
                break;

            case ImageFragment image when image.Style.Visibility == Visibility.Visible:
                // An image has no text of its own; inside a link its alt text names the link.
                var alt = image.Node is Element element && Page.LinkElement(element) is not null
                    ? element.GetAttribute(AttributeNames.Alt)
                    : null;
                AddContent(image.Node, alt, new Rect(x, y, fragment.Size.Width, fragment.Size.Height), state);
                break;
        }
    }

    private static void AddContent(Node? node, string? text, Rect bounds, State state)
    {
        var anchor = Page.LinkElement(node);
        Link? link = null;
        if (anchor is not null && Page.ResolveLink(anchor, state.BaseUrl) is { } href)
        {
            if (!state.LinksByElement.TryGetValue(anchor, out link))
            {
                link = new Link(href, bounds);
                state.LinksByElement.Add(anchor, link);
                state.Links.Add(link);
                state.Current.Append(" [").Append(state.Links.Count).Append("] ");
            }
            else
            {
                link.Bounds = Union(link.Bounds, bounds);
            }
        }

        // A text node that wraps onto several lines has several fragments; its text counts once.
        if (node is null || text is null || !state.SeenNodes.Add(node))
        {
            return;
        }

        state.Current.Append(text);
        link?.Text.Append(text);
    }

    private static int HeadingLevel(Node? node)
    {
        // Along the flat tree: slotted text inside a shadow tree's heading is part of that heading.
        for (var current = node; current is not null; current = current.FlatTreeParent)
        {
            if (current is Element { IsHtml: true } element)
            {
                switch (element.LocalName)
                {
                    case HtmlNames.H1: return 1;
                    case HtmlNames.H2: return 2;
                    case HtmlNames.H3: return 3;
                    case HtmlNames.H4: return 4;
                    case HtmlNames.H5: return 5;
                    case HtmlNames.H6: return 6;
                    case HtmlNames.Body: return 0;
                }
            }
        }

        return 0;
    }

    private static string Collapse(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                {
                    builder.Append(' ');
                }
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static Rect Union(Rect a, Rect b)
    {
        var left = Math.Min(a.X, b.X);
        var top = Math.Min(a.Y, b.Y);
        return new Rect(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
    }

    private sealed class Link(string href, Rect bounds)
    {
        public string Href { get; } = href;

        public Rect Bounds { get; set; } = bounds;

        public StringBuilder Text { get; } = new();
    }

    private sealed class State(Url baseUrl)
    {
        public Url BaseUrl { get; } = baseUrl;

        public List<string> Paragraphs { get; } = [];

        public StringBuilder Current { get; } = new();

        public int Heading { get; set; }

        public HashSet<Node> SeenNodes { get; } = [];

        public Dictionary<Element, Link> LinksByElement { get; } = [];

        public List<Link> Links { get; } = [];

        public void EndParagraph()
        {
            var paragraph = Collapse(Current.ToString()).Trim();
            Current.Clear();
            if (paragraph.Length > 0)
            {
                Paragraphs.Add(Heading > 0 ? $"{new string('#', Heading)} {paragraph}" : paragraph);
            }
        }
    }
}
