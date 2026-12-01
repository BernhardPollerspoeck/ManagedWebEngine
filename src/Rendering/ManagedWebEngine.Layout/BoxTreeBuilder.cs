using System.Globalization;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Builds the box tree from a styled DOM (design section 4.5.2, "Who generates boxes"). The only owner of box generation:
/// formatting contexts receive the finished tree and never change it.
/// </summary>
public sealed class BoxTreeBuilder
{
    private readonly IImageLookup _images;

    public BoxTreeBuilder(IImageLookup images)
    {
        ArgumentNullException.ThrowIfNull(images);
        _images = images;
    }

    /// <summary>
    /// The box of the initial containing block (node = the document), holding the root element's box.
    /// Tables are laid out as blocks until the table ticket adds the table fix-up.
    /// </summary>
    public BlockContainerBox Build(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var icbStyle = ComputedStyle.CreateAnonymous(ComputedStyle.Initial, new Display(DisplayOutside.Block, DisplayInside.Flow, false));
        var children = new List<Box>();
        if (document.DocumentElement is { } root)
        {
            BuildNode(root, icbStyle, children, isRoot: true);
        }

        return CreateBlockContainer(document, icbStyle, children, establishesBfc: true);
    }

    private void BuildNode(Node node, ComputedStyle parentStyle, List<Box> output, bool isRoot = false)
    {
        switch (node)
        {
            case Dom.Text text:
                if (text.Data.Length > 0)
                {
                    output.Add(new TextBox(text, ComputedStyle.InheritFrom(parentStyle), text.Data));
                }

                break;
            case Element element:
                BuildElement(element, parentStyle, output, isRoot);
                break;
        }
    }

    private void BuildElement(Element element, ComputedStyle parentStyle, List<Box> output, bool isRoot)
    {
        // An element without computed style (the style engine did not run for it) inherits and is inline.
        var style = ElementStyle.Of(element)?.Style ?? ComputedStyle.InheritFrom(parentStyle);
        var display = style.Display;
        if (display.Outside == DisplayOutside.None)
        {
            return;
        }

        if (display.Outside == DisplayOutside.Contents)
        {
            BuildContent(element, style, output);
            return;
        }

        var background = ResolveBackground(style);
        if (element.IsHtml && element.LocalName == HtmlNames.Img)
        {
            var found = _images.TryGetImage(element, out var naturalSize, out var image);
            output.Add(new ReplacedBox(element, style, found ? image : null, found ? naturalSize : null, background));
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Br)
        {
            output.Add(new LineBreakBox(element, style));
            return;
        }

        var inlineLevel = display.Outside == DisplayOutside.Inline;
        if (display.Inside == DisplayInside.Flex)
        {
            var flex = new FlexContainerBox(element, style, background);
            foreach (var item in BuildFlexItems(element, style))
            {
                flex.AppendChild(item);
            }

            output.Add(flex);
            return;
        }

        if (inlineLevel && display.Inside == DisplayInside.Flow && !display.ListItem)
        {
            BuildInline(element, style, background, output);
            return;
        }

        // Block containers: block, list-item, flow-root, inline-block; tables and table parts until their ticket.
        var children = new List<Box>();
        if (display.ListItem)
        {
            AddListMarker(element, style, children);
        }

        BuildContent(element, style, children);
        var establishesBfc = isRoot || inlineLevel || display.Inside != DisplayInside.Flow
            || style.OverflowX != Overflow.Visible || style.OverflowY != Overflow.Visible;
        output.Add(CreateBlockContainer(element, style, children, establishesBfc, background));
    }

    // The element's children between its ::before and ::after boxes.
    private void BuildContent(Element element, ComputedStyle style, List<Box> output)
    {
        var pseudo = ElementStyle.Of(element);
        AddGenerated(pseudo?.Before, output);
        BuildChildren(element, style, output);
        AddGenerated(pseudo?.After, output);
    }

    // A ::before/::after box (string content only, design Q7): anonymous, by its display, holding the content as text.
    private void AddGenerated(ComputedStyle? style, List<Box> output)
    {
        if (style?.Content is not { } content || style.Display.Outside is DisplayOutside.None or DisplayOutside.Contents)
        {
            return;
        }

        var text = new TextBox(null, ComputedStyle.InheritFrom(style), content);
        var background = ResolveBackground(style);
        if (style.Display.Outside == DisplayOutside.Inline && style.Display.Inside == DisplayInside.Flow)
        {
            var inline = new InlineBox(null, style, background);
            inline.AppendChild(text);
            output.Add(inline);
            return;
        }

        output.Add(CreateBlockContainer(null, style, [text], style.Display.Outside == DisplayOutside.Inline, background));
    }

    private void BuildChildren(Node parent, ComputedStyle parentStyle, List<Box> output)
    {
        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            BuildNode(child, parentStyle, output);
        }
    }

    // An inline element; block-level descendants split it (CSS 2.2 §9.2.1.1): the parts before and after are
    // inline boxes of the same element, the block-level boxes go to the parent's level.
    private void BuildInline(Element element, ComputedStyle style, BackgroundImage? background, List<Box> output)
    {
        var children = new List<Box>();
        BuildContent(element, style, children);
        var current = new InlineBox(element, style, background);
        foreach (var child in children)
        {
            if (IsBlockLevel(child))
            {
                output.Add(current);
                output.Add(child);
                current = new InlineBox(element, style, background);
                continue;
            }

            current.AppendChild(child);
        }

        // The part after the last block is kept even when empty: it carries the end edge of the inline box.
        output.Add(current);
    }

    private List<Box> BuildFlexItems(Element element, ComputedStyle style)
    {
        var children = new List<Box>();
        BuildContent(element, style, children);
        var items = new List<Box>();
        var run = new List<Box>();
        foreach (var child in children)
        {
            if (child is TextBox or InlineBox or LineBreakBox)
            {
                run.Add(child);
                continue;
            }

            FlushAnonymous(style, run, items, inline: true);
            items.Add(child);
        }

        FlushAnonymous(style, run, items, inline: true);
        return items;
    }

    private BlockContainerBox CreateBlockContainer(Node? node, ComputedStyle style, List<Box> children, bool establishesBfc,
        BackgroundImage? background = null)
    {
        var marker = children.Count > 0 && children[0] is ListMarkerBox ? children[0] : null;
        var content = marker is null ? children : children.GetRange(1, children.Count - 1);
        var anyBlock = content.Any(IsBlockLevel);
        var box = new BlockContainerBox(node, style, childrenAreInline: !anyBlock, establishesBfc, background);
        if (marker is not null)
        {
            box.AppendChild(marker);
        }

        if (!anyBlock)
        {
            foreach (var child in content)
            {
                box.AppendChild(child);
            }

            return box;
        }

        // Mixed content: runs of inline-level boxes go into anonymous block boxes (CSS 2.2 §9.2.1.1).
        var wrapped = new List<Box>();
        var run = new List<Box>();
        foreach (var child in content)
        {
            if (IsBlockLevel(child))
            {
                FlushAnonymous(style, run, wrapped, inline: false);
                wrapped.Add(child);
            }
            else
            {
                run.Add(child);
            }
        }

        FlushAnonymous(style, run, wrapped, inline: false);
        foreach (var child in wrapped)
        {
            box.AppendChild(child);
        }

        return box;
    }

    // Wraps a run of inline-level boxes into an anonymous block; a run of collapsible white space only is dropped.
    private static void FlushAnonymous(ComputedStyle parentStyle, List<Box> run, List<Box> output, bool inline)
    {
        if (run.Count == 0)
        {
            return;
        }

        if (!run.All(IsCollapsibleWhiteSpace))
        {
            var anonymous = new BlockContainerBox(null,
                ComputedStyle.CreateAnonymous(parentStyle, new Display(DisplayOutside.Block, DisplayInside.Flow, false)),
                childrenAreInline: true, establishesBfc: inline);
            foreach (var box in run)
            {
                anonymous.AppendChild(box);
            }

            output.Add(anonymous);
        }

        run.Clear();
    }

    private void AddListMarker(Element element, ComputedStyle style, List<Box> children)
    {
        var text = MarkerText(element, style.ListStyleType);
        if (text is null)
        {
            return;
        }

        var markerStyle = ComputedStyle.CreateAnonymous(style, new Display(DisplayOutside.Inline, DisplayInside.Flow, false));
        children.Add(style.ListStylePosition == ListStylePosition.Inside
            ? new TextBox(null, markerStyle, text)
            : new ListMarkerBox(null, markerStyle, text));
    }

    // Marker text with the space that separates it from the content. Decimal counts the preceding list items
    // of the parent, starting at the parent's start attribute (1 if none).
    private static string? MarkerText(Element element, ListStyleType type)
    {
        switch (type)
        {
            case ListStyleType.None:
                return null;
            case ListStyleType.Disc:
                return "• ";
            case ListStyleType.Circle:
                return "◦ ";
            case ListStyleType.Square:
                return "▪ ";
        }

        var ordinal = 1;
        if (element.ParentElement?.GetAttribute(AttributeNames.Start) is { } start
            && int.TryParse(start, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var startValue))
        {
            ordinal = startValue;
        }

        for (var sibling = element.PreviousElementSibling; sibling is not null; sibling = sibling.PreviousElementSibling)
        {
            if (ElementStyle.Of(sibling)?.Style.Display is { ListItem: true, Outside: not DisplayOutside.None })
            {
                ordinal++;
            }
        }

        // Alphabetic and roman counters are not in this ticket; they fall back to decimal.
        return ordinal.ToString(CultureInfo.InvariantCulture) + ". ";
    }

    private BackgroundImage? ResolveBackground(ComputedStyle style) =>
        style.BackgroundImage is { } url && _images.TryGetImage(url, out var size, out var image) ? new BackgroundImage(image, size) : null;

    internal static bool IsBlockLevel(Box box) => box switch
    {
        InlineBox or TextBox or LineBreakBox or ListMarkerBox => false,
        _ => box.Style.Display.Outside != DisplayOutside.Inline,
    };

    private static bool IsCollapsibleWhiteSpace(Box box) =>
        box is TextBox text && text.Style.WhiteSpaceCollapse == WhiteSpaceCollapse.Collapse
        && text.Text.AsSpan().IndexOfAnyExcept(" \t\n\r\f") < 0;
}
