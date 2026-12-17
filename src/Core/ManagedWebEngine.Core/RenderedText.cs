using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core;

/// <summary>
/// The getter of <c>innerText</c> and <c>outerText</c> (HTML, "the innerText getter steps", #1403): the rendered text
/// collection steps over the flat tree with the computed style the layout used. Content that is not rendered (display none,
/// script and style, the contents of replaced elements) and text whose visibility is not visible are left out; block-level
/// boxes and <c>&lt;option&gt;</c>/<c>&lt;optgroup&gt;</c> start and end a line, <c>&lt;p&gt;</c> with a blank line,
/// <c>&lt;br&gt;</c> is a line feed, table cells are separated by tabs and rows by line feeds; text gets the white-space
/// processing of CSS Text 3 (collapsible spaces collapsed and removed at line starts and ends) and its text-transform.
/// The content of a closed details element other than its summary is not rendered, as in the box tree. An element that is not being rendered returns its text content.
/// </summary>
internal sealed class RenderedText
{
    // The elements whose contents are not rendered as text: replaced elements and form controls without text children.
    private static readonly HashSet<string> Replaced =
        new(["img", "input", "textarea", "canvas", "video", "audio", "iframe", "object", "embed", "meter", "progress"], StringComparer.Ordinal);

    private readonly List<Item> _items = [];
    private bool _afterSpace = true;

    /// <summary>One result of the collection steps: text, a required line break count, or an atomic inline.</summary>
    private readonly record struct Item(string Text, int Breaks = 0, bool Collapsible = false, bool Atomic = false);

    /// <summary>The innerText of <paramref name="element"/>, with the document's style and layout up to date.</summary>
    public static string Of(Element element)
    {
        if (!IsBeingRendered(element))
        {
            return element.TextContent ?? string.Empty;
        }

        var collector = new RenderedText();
        foreach (var child in element.FlatTreeChildren)
        {
            collector.Collect(child);
        }

        collector.TrimEnd(0);
        return collector.Join();
    }

    /// <summary>
    /// Being rendered: connected, with a computed style that is not display none on the element and every flat tree
    /// ancestor, not inside a replaced element (fallback content of a canvas, a video or an iframe) and not in the hidden
    /// part of a closed details element.
    /// </summary>
    private static bool IsBeingRendered(Element element)
    {
        if (!element.IsConnected)
        {
            return false;
        }

        for (Node? node = element; node is not null; node = node.FlatTreeParent)
        {
            if (InClosedDetails(node))
            {
                return false;
            }

            if (node is not Element ancestor)
            {
                continue;
            }

            if (ElementStyle.Of(ancestor)?.Style is not { } style || style.Display.Outside == DisplayOutside.None
                || (ancestor != element && ancestor.IsHtml && Replaced.Contains(ancestor.LocalName)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Whether <paramref name="node"/> is a child of a closed details element other than its first summary: the box tree
    /// leaves it out (HTML 15.5.1, as BoxTreeBuilder.BuildDetailsChildren) although its computed style has a display.
    /// </summary>
    private static bool InClosedDetails(Node node)
    {
        if (node.ParentNode is not Element { IsHtml: true, LocalName: "details" } details || details.HasAttribute("open"))
        {
            return false;
        }

        for (var child = details.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == "summary")
            {
                return child != node;
            }
        }

        return true;
    }

    private void Collect(Node node)
    {
        if (InClosedDetails(node))
        {
            return;
        }

        switch (node)
        {
            case Dom.Text text:
                AddText(text);
                break;
            case Element element:
                CollectElement(element);
                break;
        }
    }

    private void CollectElement(Element element)
    {
        if (ElementStyle.Of(element)?.Style is not { } style || style.Display.Outside == DisplayOutside.None)
        {
            return;
        }

        var visible = style.Visibility == Visibility.Visible;
        var name = element.IsHtml ? element.LocalName : string.Empty;
        if (name == "br")
        {
            if (visible)
            {
                AddBreak("\n");
            }

            return;
        }

        var outside = style.Display.Outside;
        var blockLevel = outside is DisplayOutside.Block or DisplayOutside.TableCaption || name is "option" or "optgroup";
        var breaks = !visible ? 0 : name == "p" ? 2 : blockLevel ? 1 : 0;
        if (Replaced.Contains(name))
        {
            if (visible)
            {
                AddRequiredBreaks(breaks);
                _items.Add(new Item(string.Empty, Atomic: true));
                _afterSpace = false;
                AddRequiredBreaks(breaks);
            }

            return;
        }

        // A block container of its own (a cell, an inline-block): its leading and trailing collapsible spaces go.
        var ownLines = outside == DisplayOutside.TableCell
            || (outside == DisplayOutside.Inline && style.Display.Inside != DisplayInside.Flow);
        AddRequiredBreaks(breaks);
        var start = _items.Count;
        if (ownLines)
        {
            _afterSpace = true;
        }

        foreach (var child in element.FlatTreeChildren)
        {
            Collect(child);
        }

        if (ownLines)
        {
            TrimEnd(start);
            _items.Add(new Item(string.Empty, Atomic: true));
            _afterSpace = false;
        }

        if (visible && outside == DisplayOutside.TableCell && !IsLast(element, DisplayOutside.TableCell))
        {
            AddBreak("\t");
        }

        if (visible && outside == DisplayOutside.TableRow && !IsLastRow(element))
        {
            AddBreak("\n");
        }

        AddRequiredBreaks(breaks);
    }

    // CSS Text 3 §4.1 as the inline layout applies it: collapse keeps one space per run of spaces, tabs and line feeds;
    // preserve-breaks keeps line feeds (and drops the spaces before them); preserve and break-spaces keep everything.
    private void AddText(Dom.Text text)
    {
        if (text.FlatTreeParent is not Element parent || ElementStyle.Of(parent)?.Style is not { } style
            || style.Visibility != Visibility.Visible)
        {
            return;
        }

        var mode = style.WhiteSpaceCollapse;
        var collapses = mode is WhiteSpaceCollapse.Collapse or WhiteSpaceCollapse.PreserveBreaks;
        var builder = new StringBuilder(text.Data.Length);
        foreach (var raw in text.Data)
        {
            var c = raw is '\r' or '\f' ? '\n' : raw;
            if (c == '\n' && mode != WhiteSpaceCollapse.Collapse)
            {
                Flush(builder, style.TextTransform, collapses);
                AddBreak("\n");
                continue;
            }

            if (collapses && c is ' ' or '\t' or '\n')
            {
                if (!_afterSpace)
                {
                    builder.Append(' ');
                }

                _afterSpace = true;
                continue;
            }

            builder.Append(c);
            _afterSpace = false;
        }

        Flush(builder, style.TextTransform, collapses);
    }

    private void Flush(StringBuilder builder, TextTransform transform, bool collapsible)
    {
        if (builder.Length > 0)
        {
            _items.Add(new Item(Transform(builder.ToString(), transform), Collapsible: collapsible));
            builder.Clear();
        }
    }

    /// <summary>A forced line break (a br, a preserved line feed) or a tab between cells: ends the line.</summary>
    private void AddBreak(string text)
    {
        TrimEnd(0);
        _items.Add(new Item(text));
        _afterSpace = text != "\t";
    }

    private void AddRequiredBreaks(int count)
    {
        if (count > 0)
        {
            TrimEnd(0);
            _items.Add(new Item(string.Empty, Breaks: count));
            _afterSpace = true;
        }
    }

    /// <summary>Removes the collapsible spaces at the end of the line, back to <paramref name="start"/>.</summary>
    private void TrimEnd(int start)
    {
        for (var i = _items.Count - 1; i >= start; i--)
        {
            var item = _items[i];
            if (item.Atomic || item.Breaks > 0 || !item.Collapsible)
            {
                if (item.Text.Length > 0 || item.Atomic || item.Breaks > 0)
                {
                    return;
                }

                continue;
            }

            var trimmed = item.Text.TrimEnd(' ');
            _items[i] = item with { Text = trimmed };
            if (trimmed.Length > 0)
            {
                return;
            }
        }
    }

    /// <summary>
    /// The last steps of the innerText getter: empty strings go, required line breaks at the start and the end go, and a
    /// run of them becomes as many line feeds as the largest count of the run.
    /// </summary>
    private string Join()
    {
        var builder = new StringBuilder();
        var pending = 0;
        foreach (var item in _items)
        {
            if (item.Breaks > 0)
            {
                pending = Math.Max(pending, item.Breaks);
                continue;
            }

            if (item.Text.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0 && pending > 0)
            {
                builder.Append('\n', pending);
            }

            pending = 0;
            builder.Append(item.Text);
        }

        return builder.ToString();
    }

    /// <summary>Whether no later flat tree sibling of <paramref name="element"/> is a rendered box of the same display.</summary>
    private static bool IsLast(Element element, DisplayOutside display)
    {
        for (var sibling = element.NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling is Element next && ElementStyle.Of(next)?.Style.Display.Outside == display)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether <paramref name="row"/> is the last row of its table (rows of later row groups count).</summary>
    private static bool IsLastRow(Element row)
    {
        if (!IsLast(row, DisplayOutside.TableRow))
        {
            return false;
        }

        if (row.ParentElement is not { } group || ElementStyle.Of(group)?.Style.Display.Outside
                is not (DisplayOutside.TableRowGroup or DisplayOutside.TableHeaderGroup or DisplayOutside.TableFooterGroup))
        {
            return true;
        }

        for (var sibling = group.NextSibling; sibling is not null; sibling = sibling.NextSibling)
        {
            if (sibling is Element next && (ElementStyle.Of(next)?.Style.Display.Outside == DisplayOutside.TableRow || HasRow(next)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasRow(Element group)
    {
        if (ElementStyle.Of(group)?.Style.Display.Outside
            is not (DisplayOutside.TableRowGroup or DisplayOutside.TableHeaderGroup or DisplayOutside.TableFooterGroup))
        {
            return false;
        }

        foreach (var child in group.ChildNodes)
        {
            if (child is Element row && ElementStyle.Of(row)?.Style.Display.Outside == DisplayOutside.TableRow)
            {
                return true;
            }
        }

        return false;
    }

    // As the inline layout transforms text (InlineItemCollector).
    private static string Transform(string text, TextTransform transform)
    {
        switch (transform)
        {
            case TextTransform.Uppercase:
                return text.ToUpperInvariant();
            case TextTransform.Lowercase:
                return text.ToLowerInvariant();
            case TextTransform.Capitalize:
                var chars = text.ToCharArray();
                for (var i = 0; i < chars.Length; i++)
                {
                    if (char.IsLetter(chars[i]) && (i == 0 || char.IsWhiteSpace(chars[i - 1])))
                    {
                        chars[i] = char.ToUpper(chars[i], CultureInfo.InvariantCulture);
                    }
                }

                return new string(chars);
            default:
                return text;
        }
    }
}
