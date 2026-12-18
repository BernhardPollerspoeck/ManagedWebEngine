using System.Globalization;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Editing;

/// <summary>A DOM boundary point: a node and an offset in it (a UTF-16 index in a text node, a child index in an element).</summary>
internal readonly record struct DomPoint(Node Node, int Offset);

/// <summary>
/// The editing commands of an editing host on the DOM (#1385), as Chrome does them by default: text goes into the text node
/// at the caret (a new one where there is none, replacing a placeholder <c>br</c>), Enter splits the caret's block (a
/// <c>div</c> where the host holds the text itself), Shift+Enter inserts a <c>br</c> (a line feed in plaintext-only or
/// where white space keeps line feeds), Backspace at a block's start and Delete at its end join two blocks. Every command
/// returns where the caret goes. No formatting and no undo: those are out of scope.
/// </summary>
internal static class RichTextEditing
{
    private static readonly HashSet<string> BlockNames =
    [
        "address", "article", "aside", "blockquote", "dd", "div", "dl", "dt", "figcaption", "figure", "footer", "h1", "h2", "h3",
        "h4", "h5", "h6", "header", "li", "main", "nav", "ol", "p", "pre", "section", "ul",
    ];

    /// <summary>Whether <paramref name="element"/> is a block the commands split and join.</summary>
    public static bool IsBlock(Element element) => element.IsHtml && BlockNames.Contains(element.LocalName);

    /// <summary>The nearest block around <paramref name="node"/> inside <paramref name="host"/>; the host itself if there is none.</summary>
    public static Element BlockOf(Node node, Element host)
    {
        for (var current = node as Element ?? node.ParentElement; current is not null && current != host; current = current.ParentElement)
        {
            if (IsBlock(current))
            {
                return current;
            }
        }

        return host;
    }

    /// <summary>Deletes the contents of <paramref name="range"/>; a range across two blocks joins them. Returns the caret.</summary>
    public static DomPoint DeleteRange(Element host, Dom.Range range)
    {
        var startBlock = BlockOf(range.StartContainer, host);
        var endBlock = BlockOf(range.EndContainer, host);
        range.DeleteContents();
        var caret = new DomPoint(range.StartContainer, range.StartOffset);
        if (startBlock != endBlock && endBlock != host && startBlock.IsConnected && endBlock.IsConnected && !endBlock.Contains(startBlock))
        {
            Join(startBlock, endBlock);
        }

        EnsurePlaceholder(BlockOf(caret.Node, host));
        return caret;
    }

    /// <summary>Inserts <paramref name="text"/> at <paramref name="at"/>; returns the caret after it.</summary>
    public static DomPoint InsertText(Node at, int offset, string text)
    {
        if (text.Length == 0)
        {
            return new DomPoint(at, offset);
        }

        if (at is Dom.Text textNode)
        {
            textNode.ReplaceData(offset, 0, text);
            return new DomPoint(textNode, offset + text.Length);
        }

        var before = offset > 0 ? ChildAt(at, offset - 1) : null;
        var after = ChildAt(at, offset);
        if (before is Dom.Text previous)
        {
            var length = previous.Length;
            previous.AppendData(text);
            return new DomPoint(previous, length + text.Length);
        }

        if (after is Dom.Text next)
        {
            next.ReplaceData(0, 0, text);
            return new DomPoint(next, text.Length);
        }

        var document = at as Document ?? at.OwnerDocument!;
        var created = document.CreateTextNode(text);
        if (after is Element { LocalName: "br" } br && IsPlaceholder(br))
        {
            at.ReplaceChild(created, br);
        }
        else
        {
            at.InsertBefore(created, after);
        }

        return new DomPoint(created, text.Length);
    }

    /// <summary>
    /// insertParagraph (Enter): splits the caret's block in two, the second a copy of the first's element (a <c>div</c> when the
    /// host holds the text itself); an empty half keeps a <c>br</c>. Returns the caret at the start of the second.
    /// </summary>
    public static DomPoint InsertParagraph(Element host, DomPoint caret, string separator = "div")
    {
        var block = BlockOf(caret.Node, host);
        var document = host.OwnerDocument!;
        var range = new Dom.Range(document);
        range.SetStart(caret.Node, caret.Offset);
        Element second;
        if (block == host)
        {
            // The text of the host itself: the inline content after the caret, up to the next block, goes into a new div.
            var end = InlineEnd(host, caret);
            range.SetEnd(end.Node, end.Offset);
            var moved = range.ExtractContents();
            second = document.CreateElement(separator);
            second.AppendChild(moved);
            var reference = range.StartContainer == host ? ChildAt(host, range.StartOffset) : TopChild(host, range.StartContainer).NextSibling;
            host.InsertBefore(second, reference);
            if (!HasContentBefore(second))
            {
                // Nothing before the caret: the first line is an empty div as well.
                var first = document.CreateElement(separator);
                host.InsertBefore(first, second);
                EnsurePlaceholder(first);
            }
        }
        else
        {
            range.SetEnd(block, ChildCount(block));
            var moved = range.ExtractContents();
            // A p, li or div splits into its own kind (with its attributes but the id), any other block into a div.
            second = document.CreateElement(block.LocalName is "p" or "div" or "li" ? block.LocalName : "div");
            if (second.LocalName == block.LocalName)
            {
                for (var i = 0; i < block.Attributes.Count; i++)
                {
                    var attribute = block.Attributes[i];
                    if (attribute.QualifiedName != "id")
                    {
                        second.SetAttribute(attribute.QualifiedName, attribute.Value);
                    }
                }
            }

            second.AppendChild(moved);
            block.ParentNode!.InsertBefore(second, block.NextSibling);
            RemoveEmptyInlines(block);
            EnsurePlaceholder(block);
        }

        RemoveEmptyInlines(second);
        EnsurePlaceholder(second);
        return FirstPosition(second);
    }

    /// <summary>
    /// insertLineBreak (Shift+Enter; Enter in plaintext-only): a line feed in plaintext-only or where white space keeps line
    /// feeds, else a <c>br</c> (two at the end of a block, so the new line shows). Returns the caret after it.
    /// </summary>
    public static DomPoint InsertLineBreak(Element host, DomPoint caret, bool lineFeed)
    {
        if (lineFeed)
        {
            return InsertText(caret.Node, caret.Offset, "\n");
        }

        var document = host.OwnerDocument!;
        var br = document.CreateElement("br");
        Node parent;
        Node? reference;
        if (caret.Node is Dom.Text text)
        {
            var after = caret.Offset >= text.Length ? text.NextSibling : caret.Offset == 0 ? text : text.SplitText(caret.Offset);
            parent = text.ParentNode!;
            reference = after;
        }
        else
        {
            parent = caret.Node;
            reference = ChildAt(caret.Node, caret.Offset);
        }

        parent.InsertBefore(br, reference);
        if (IsLastInBlock(br, host))
        {
            parent.InsertBefore(document.CreateElement("br"), br.NextSibling);
        }

        return new DomPoint(parent, IndexOf(br) + 1);
    }

    /// <summary>
    /// The range Backspace (<paramref name="forward"/> false) or Delete removes at a collapsed caret: a character (a whole
    /// grapheme cluster) or a word, a <c>br</c> before or after it; null at the start (end) of a block, which joins instead.
    /// </summary>
    public static (DomPoint Start, DomPoint End)? DeletionRange(Element host, DomPoint caret, bool forward, bool word)
    {
        var block = BlockOf(caret.Node, host);
        var position = caret.Node is Dom.Text ? caret : ToText(host, block, caret, forward);
        if (position is not { Node: Dom.Text text } at)
        {
            return BrNext(host, block, caret, forward);
        }

        var data = text.Data;
        if (forward ? at.Offset < data.Length : at.Offset > 0)
        {
            var other = word ? WordBoundary(data, at.Offset, forward) : GraphemeBoundary(data, at.Offset, forward);
            return forward ? (at, new DomPoint(text, other)) : (new DomPoint(text, other), at);
        }

        // At the edge of this text node: the neighbouring text of the same block, or a br between.
        for (var node = forward ? NextInTree(text, block) : PreviousInTree(text, block); node is not null;
             node = forward ? NextInTree(node, block) : PreviousInTree(node, block))
        {
            if (node is Element element && (element.LocalName == "br" || IsBlock(element)))
            {
                return element.LocalName == "br" && BlockOf(element, host) == block
                    ? (new DomPoint(element.ParentNode!, IndexOf(element)), new DomPoint(element.ParentNode!, IndexOf(element) + 1))
                    : null;
            }

            if (node is Dom.Text { Length: > 0 } neighbour)
            {
                var neighbourData = neighbour.Data;
                if (forward)
                {
                    var end = word ? WordBoundary(neighbourData, 0, true) : GraphemeBoundary(neighbourData, 0, true);
                    return (new DomPoint(neighbour, 0), new DomPoint(neighbour, end));
                }

                var start = word ? WordBoundary(neighbourData, neighbourData.Length, false) : GraphemeBoundary(neighbourData, neighbourData.Length, false);
                return (new DomPoint(neighbour, start), new DomPoint(neighbour, neighbourData.Length));
            }
        }

        return null;
    }

    /// <summary>
    /// Backspace at the start of a block joins it with the previous block, Delete at its end with the next one. Returns the
    /// caret at the seam; null if there is no block to join with inside the host.
    /// </summary>
    public static DomPoint? JoinBlocks(Element host, DomPoint caret, bool forward)
    {
        var block = BlockOf(caret.Node, host);
        Element? first;
        Element? second;
        if (forward)
        {
            first = block;
            second = NextBlock(host, block);
        }
        else
        {
            first = PreviousBlock(host, block);
            second = block == host ? null : block;
        }

        if (first is null || second is null)
        {
            return null;
        }

        return Join(first, second);
    }

    /// <summary>Selects the editing host's whole content: from its first to its last position.</summary>
    public static (DomPoint Start, DomPoint End) Contents(Element host) => (FirstPosition(host), LastPosition(host));

    // Moves the content of second to the end of first (or in its place, if first contains it) and removes second; the caret goes
    // to the seam.
    private static DomPoint Join(Element first, Element second)
    {
        if (first.Contains(second))
        {
            var parent = second.ParentNode!;
            var index = IndexOf(second);
            while (second.FirstChild is { } child)
            {
                if (child is Element { LocalName: "br" } br && IsPlaceholder(br))
                {
                    br.Remove();
                    continue;
                }

                parent.InsertBefore(child, second);
            }

            second.Remove();
            return new DomPoint(parent, index);
        }

        if (first.LastChild is Element { LocalName: "br" } placeholder && IsPlaceholder(placeholder))
        {
            placeholder.Remove();
        }

        var seam = LastPosition(first);
        var count = ChildCount(first);
        while (second.FirstChild is { } child)
        {
            if (child is Element { LocalName: "br" } br && IsPlaceholder(br))
            {
                br.Remove();
                continue;
            }

            first.AppendChild(child);
        }

        var parentOfSecond = second.ParentNode;
        second.Remove();
        if (parentOfSecond is Element { LocalName: "ul" or "ol" } list && list.FirstChild is null)
        {
            list.Remove();
        }

        EnsurePlaceholder(first);
        return seam.Node == first && seam.Offset > ChildCount(first) ? new DomPoint(first, count) : seam;
    }

    /// <summary>The first caret position in <paramref name="element"/>: the start of its first text, else before its first child.</summary>
    public static DomPoint FirstPosition(Element element)
    {
        for (Node? node = element.FirstChild; node is not null; node = NextInTree(node, element))
        {
            if (node is Dom.Text)
            {
                return new DomPoint(node, 0);
            }

            if (node is Element { LocalName: "br" } br)
            {
                return new DomPoint(br.ParentNode!, IndexOf(br));
            }
        }

        return new DomPoint(element, 0);
    }

    /// <summary>The last caret position in <paramref name="element"/>: the end of its last text, else before a final br.</summary>
    public static DomPoint LastPosition(Element element)
    {
        DomPoint? last = null;
        for (Node? node = element.FirstChild; node is not null; node = NextInTree(node, element))
        {
            if (node is Dom.Text text)
            {
                last = new DomPoint(text, text.Length);
            }
            else if (node is Element { LocalName: "br" } br && (br.NextSibling is not null || last is null))
            {
                last = new DomPoint(br.ParentNode!, IndexOf(br) + (br.NextSibling is null ? 0 : 1));
            }
        }

        return last ?? new DomPoint(element, ChildCount(element));
    }

    // A block left without anything that takes a line gets a br, so it keeps its line and a place for the caret.
    private static void EnsurePlaceholder(Element block)
    {
        if (block.FirstChild is null || TextOf(block, block) is false && !HasElement(block, "br") && !HasElement(block, null))
        {
            block.AppendChild(block.OwnerDocument!.CreateElement("br"));
        }
    }

    private static bool HasElement(Element root, string? localName)
    {
        for (Node? node = root.FirstChild; node is not null; node = NextInTree(node, root))
        {
            if (node is Element element && (localName is null ? element.LocalName is "img" or "hr" or "input" or "iframe" : element.LocalName == localName))
            {
                return true;
            }
        }

        return false;
    }

    // Whether root holds text (in its subtree up to a nested block other than itself).
    private static bool TextOf(Element root, Element block)
    {
        for (Node? node = root.FirstChild; node is not null; node = NextInTree(node, root))
        {
            if (node is Dom.Text { Length: > 0 } && (root != block || BlockOf(node, block) == block))
            {
                return true;
            }
        }

        return false;
    }

    // Empty text and inline elements the split left without content (the empty <b></b> of a split at its end) go away.
    private static void RemoveEmptyInlines(Element block)
    {
        foreach (var node in Descendants(block).Reverse().ToList())
        {
            if (node is Dom.Text { Length: 0 }
                || node is Element element && !IsBlock(element) && element.LocalName is not ("br" or "img" or "hr" or "input" or "iframe")
                    && element.FirstChild is null)
            {
                node.Remove();
            }
        }
    }

    private static IEnumerable<Node> Descendants(Node root)
    {
        for (var node = root.FirstChild; node is not null; node = NextInTree(node, root))
        {
            yield return node;
        }
    }

    // A br is a placeholder when it is the last thing of a block that shows nothing else, or the second of two brs at a block's
    // end (the one that makes the line after the first show).
    private static bool IsPlaceholder(Element br)
    {
        if (br.NextSibling is not null)
        {
            return false;
        }

        if (br.PreviousSibling is Element { LocalName: "br" })
        {
            return true;
        }

        var block = br.ParentElement is { } parent ? BlockOrSelf(parent) : null;
        if (block is null)
        {
            return false;
        }

        foreach (var node in Descendants(block))
        {
            if (node is Dom.Text { Length: > 0 } || node is Element { LocalName: "br" } other && other != br)
            {
                return false;
            }
        }

        return true;
    }

    private static Element BlockOrSelf(Element element)
    {
        for (var current = element; current is not null; current = current.ParentElement)
        {
            if (IsBlock(current) || ContentEditable.IsEditingHost(current))
            {
                return current;
            }
        }

        return element;
    }

    private static bool IsLastInBlock(Element br, Element host)
    {
        var block = BlockOf(br, host);
        for (var node = NextInTree(br, block); node is not null; node = NextInTree(node, block))
        {
            if (node is Dom.Text { Length: > 0 } || node is Element element && (IsBlock(element) || element.LocalName == "br"))
            {
                return node is Element nested && IsBlock(nested);
            }
        }

        return true;
    }

    // The end of the inline content after the caret in the host's own text: before the next block child.
    private static DomPoint InlineEnd(Element host, DomPoint caret)
    {
        var top = caret.Node == host ? ChildAt(host, caret.Offset) : TopChild(host, caret.Node).NextSibling;
        for (var node = top; node is not null; node = node.NextSibling)
        {
            if (node is Element element && IsBlock(element))
            {
                return new DomPoint(host, IndexOf(element));
            }
        }

        return new DomPoint(host, ChildCount(host));
    }

    // The child of host that holds node.
    private static Node TopChild(Element host, Node node)
    {
        var current = node;
        while (current.ParentNode is { } parent && parent != host)
        {
            current = parent;
        }

        return current;
    }

    // The text position at an element boundary point: the end of the text before it (backward) or the start of the text after
    // it (forward), inside the same block.
    private static DomPoint? ToText(Element host, Element block, DomPoint caret, bool forward)
    {
        var start = forward ? ChildAt(caret.Node, caret.Offset) : caret.Offset > 0 ? ChildAt(caret.Node, caret.Offset - 1) : null;

        if (start is null)
        {
            return null;
        }

        // The deepest last (first) descendant of start: a text there is the neighbour.
        var node = start;
        while ((forward ? node.FirstChild : node.LastChild) is { } inner && node is Element element && !IsBlock(element))
        {
            node = inner;
        }

        return node is Dom.Text text ? new DomPoint(text, forward ? 0 : text.Length) : null;
    }

    // A br directly next to an element boundary point.
    private static (DomPoint Start, DomPoint End)? BrNext(Element host, Element block, DomPoint caret, bool forward)
    {
        var neighbour = forward ? ChildAt(caret.Node, caret.Offset) : caret.Offset > 0 ? ChildAt(caret.Node, caret.Offset - 1) : null;
        if (neighbour is Element { LocalName: "br" } br && !(forward && IsPlaceholder(br)))
        {
            var index = IndexOf(br);
            return (new DomPoint(br.ParentNode!, index), new DomPoint(br.ParentNode!, index + 1));
        }

        return null;
    }

    // The block Backspace at the start of block joins into: the previous sibling block (its innermost last block), the block
    // around it when inline content comes before it, or the one before its parent block.
    private static Element? PreviousBlock(Element host, Element block)
    {
        if (block == host)
        {
            return null;
        }

        var previous = block.PreviousSibling;
        while (previous is not null && IsBlank(previous))
        {
            previous = previous.PreviousSibling;
        }

        if (previous is null)
        {
            return block.ParentElement is { } parent && parent != host ? PreviousBlock(host, parent) : null;
        }

        if (previous is Element element && IsBlock(element))
        {
            while (EdgeBlockChild(element, last: true) is { } inner)
            {
                element = inner;
            }

            return element;
        }

        return BlockOf(block.ParentNode!, host);
    }

    // The block Delete at the end of block joins with: the next sibling block (its innermost first block), or the one after
    // its parent block; none when inline content follows.
    private static Element? NextBlock(Element host, Element block)
    {
        if (block == host)
        {
            return null;
        }

        var next = block.NextSibling;
        while (next is not null && IsBlank(next))
        {
            next = next.NextSibling;
        }

        if (next is null)
        {
            return block.ParentElement is { } parent && parent != host ? NextBlock(host, parent) : null;
        }

        if (next is Element element && IsBlock(element))
        {
            while (EdgeBlockChild(element, last: false) is { } inner)
            {
                element = inner;
            }

            return element;
        }

        return null;
    }

    // White space between blocks, as the HTML source leaves it.
    private static bool IsBlank(Node node) => node is Dom.Text text && string.IsNullOrWhiteSpace(text.Data);

    private static bool HasContentBefore(Node node)
    {
        for (var previous = node.PreviousSibling; previous is not null; previous = previous.PreviousSibling)
        {
            if (!IsBlank(previous) && previous is Dom.Text or Element)
            {
                return true;
            }
        }

        return false;
    }

    private static Element? EdgeBlockChild(Element element, bool last)
    {
        var child = last ? element.LastChild : element.FirstChild;
        while (child is not null && IsBlank(child))
        {
            child = last ? child.PreviousSibling : child.NextSibling;
        }

        return child is Element nested && IsBlock(nested) ? nested : null;
    }

    private static Node Deepest(Node node)
    {
        while (node.LastChild is { } last)
        {
            node = last;
        }

        return node;
    }

    /// <summary>The node after <paramref name="node"/> in tree order, inside <paramref name="root"/>.</summary>
    public static Node? NextInTree(Node node, Node root)
    {
        if (node.FirstChild is { } first)
        {
            return first;
        }

        for (var current = node; current is not null && current != root; current = current.ParentNode)
        {
            if (current.NextSibling is { } next)
            {
                return next;
            }
        }

        return null;
    }

    /// <summary>The node before <paramref name="node"/> in tree order, inside <paramref name="root"/> (never root itself).</summary>
    public static Node? PreviousInTree(Node node, Node root)
    {
        if (node == root)
        {
            return null;
        }

        if (node.PreviousSibling is { } previous)
        {
            return Deepest(previous);
        }

        return node.ParentNode is { } parent && parent != root ? parent : null;
    }

    /// <summary>The child of <paramref name="parent"/> at <paramref name="index"/>; null past the last.</summary>
    public static Node? ChildAt(Node parent, int index)
    {
        var child = parent.FirstChild;
        for (var i = 0; i < index && child is not null; i++)
        {
            child = child.NextSibling;
        }

        return index < 0 ? null : child;
    }

    /// <summary>The index of <paramref name="node"/> among its siblings.</summary>
    public static int IndexOf(Node node)
    {
        var index = 0;
        for (var sibling = node.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
        {
            index++;
        }

        return index;
    }

    public static int ChildCount(Node node)
    {
        var count = 0;
        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            count++;
        }

        return count;
    }

    // The next (previous) grapheme cluster boundary from offset.
    private static int GraphemeBoundary(string data, int offset, bool forward)
    {
        var boundaries = new List<int> { 0 };
        var enumerator = StringInfo.GetTextElementEnumerator(data);
        while (enumerator.MoveNext())
        {
            boundaries.Add(enumerator.ElementIndex + ((string)enumerator.Current).Length);
        }

        return forward ? boundaries.FirstOrDefault(b => b > offset, data.Length) : boundaries.LastOrDefault(b => b < offset, 0);
    }

    // Ctrl+Backspace and Ctrl+Delete: past the white space next to the caret, then past the word (or the run of punctuation).
    private static int WordBoundary(string data, int offset, bool forward)
    {
        var i = offset;
        if (forward)
        {
            while (i < data.Length && char.IsWhiteSpace(data[i]))
            {
                i++;
            }

            var word = i < data.Length && char.IsLetterOrDigit(data[i]);
            while (i < data.Length && !char.IsWhiteSpace(data[i]) && char.IsLetterOrDigit(data[i]) == word)
            {
                i++;
            }

            return Math.Max(i, Math.Min(offset + 1, data.Length));
        }

        while (i > 0 && char.IsWhiteSpace(data[i - 1]))
        {
            i--;
        }

        var inWord = i > 0 && char.IsLetterOrDigit(data[i - 1]);
        while (i > 0 && !char.IsWhiteSpace(data[i - 1]) && char.IsLetterOrDigit(data[i - 1]) == inWord)
        {
            i--;
        }

        return Math.Min(i, Math.Max(offset - 1, 0));
    }
}
