using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's text selection: an anchor (where the selection started) and a focus (where it ends), both DOM positions in
/// text nodes, so the selection survives relayout. The document's <see cref="Dom.Selection"/> is its source of truth (#1383):
/// the user's selection is written into it, and a change made there (by script or by the live range steps) is read back,
/// its boundary points mapped to the nearest text. Also the rules around it: user-select, word boundaries for a
/// double-click, select all, and the selected text as rendered for copying.
/// </summary>
internal sealed class TextSelection
{
    private Document? _document;
    // The version of the document's selection the positions below belong to.
    private long _version = -1;
    private TextPosition? _anchor;
    private TextPosition? _focus;

    public TextPosition? Anchor
    {
        get
        {
            Sync();
            return _anchor;
        }
    }

    public TextPosition? Focus
    {
        get
        {
            Sync();
            return _focus;
        }
    }

    /// <summary>The selected range; null if nothing is selected (no selection or a collapsed one).</summary>
    public TextRange? Range => Anchor is { } anchor && Focus is { } focus && anchor != focus ? TextRange.Between(anchor, focus) : null;

    /// <summary>Takes the selection of a new document of the context: empty until the user or a script selects.</summary>
    public void Attach(Document document)
    {
        _document = document;
        _anchor = null;
        _focus = null;
        _version = document.SelectionIfCreated?.Version ?? -1;
    }

    public void Clear() => Write(null, null);

    /// <summary>
    /// Selects from <paramref name="anchor"/> to <paramref name="focus"/>; an end inside a user-select: all element grows to
    /// take in the whole element.
    /// </summary>
    public void Select(TextPosition anchor, TextPosition focus)
    {
        var anchorRoot = SelectAllRoot(anchor.Node);
        var focusRoot = SelectAllRoot(focus.Node);
        if (anchorRoot is not null && anchorRoot == focusRoot && Bounds(anchorRoot) is var (start, end))
        {
            (anchor, focus) = (start, end);
        }
        else
        {
            if (anchorRoot is not null && Bounds(anchorRoot) is var (anchorStart, anchorEnd))
            {
                anchor = TextRange.Compare(focus, anchor) < 0 ? anchorEnd : anchorStart;
            }

            if (focusRoot is not null && Bounds(focusRoot) is var (focusStart, focusEnd))
            {
                focus = TextRange.Compare(focus, anchor) < 0 ? focusStart : focusEnd;
            }
        }

        Write(anchor, focus);
    }

    /// <summary>Selects the whole document: from the start of its first text node to the end of its last.</summary>
    public void SelectAll(Document document)
    {
        if (Bounds(document) is var (start, end))
        {
            Write(start, end);
        }
        else
        {
            Clear();
        }
    }

    // Keeps the positions and writes them into the document's selection (a shadow tree end moves out to its host there).
    private void Write(TextPosition? anchor, TextPosition? focus)
    {
        _anchor = anchor;
        _focus = focus;
        if (_document is not { } document)
        {
            return;
        }

        var selection = document.Selection;
        if (anchor is { } a && focus is { } f)
        {
            selection.SelectAcrossTrees(a.Node, a.Offset, f.Node, f.Offset);
        }
        else
        {
            selection.RemoveAllRanges();
        }

        _version = selection.Version;
    }

    // Reads a change of the document's selection made elsewhere (script, live range steps) back into text positions.
    private void Sync()
    {
        if (_document?.SelectionIfCreated is not { } selection || selection.Version == _version)
        {
            return;
        }

        _version = selection.Version;
        (_anchor, _focus) = (null, null);
        if (selection.Range is not { } range)
        {
            return;
        }

        var start = ToText(range.StartContainer, range.StartOffset, forward: true);
        var end = range.Collapsed ? start : ToText(range.EndContainer, range.EndOffset, forward: false);
        if (start is not { } first || end is not { } last || TextRange.Compare(first, last) >= 0)
        {
            (_anchor, _focus) = (start ?? end, start ?? end);
            return;
        }

        (_anchor, _focus) = selection.Direction == SelectionDirection.Backward ? (last, first) : (first, last);
    }

    /// <summary>
    /// The text position of a DOM boundary point: itself in a text node; else the start of the first text after it
    /// (<paramref name="forward"/>, for a range's start) or the end of the last text before it (for a range's end).
    /// </summary>
    internal static TextPosition? ToText(Node node, int offset, bool forward)
    {
        if (node is Dom.Text text)
        {
            return new TextPosition(text, Math.Min(offset, text.Length));
        }

        var root = node.GetRootNode();
        if (forward)
        {
            var child = node.FirstChild;
            for (var i = 0; i < offset && child is not null; i++)
            {
                child = child.NextSibling;
            }

            for (var current = child ?? AfterSubtree(node, root); current is not null; current = Dom.Range.Following(current, root))
            {
                if (current is Dom.Text found)
                {
                    return new TextPosition(found, 0);
                }
            }

            return null;
        }

        Node? previous;
        if (offset > 0 && node.FirstChild is not null)
        {
            previous = node.FirstChild;
            for (var i = 1; i < offset && previous.NextSibling is not null; i++)
            {
                previous = previous.NextSibling;
            }

            while (previous.LastChild is { } last)
            {
                previous = last;
            }
        }
        else
        {
            previous = Preceding(node);
        }

        for (var current = previous; current is not null; current = Preceding(current))
        {
            if (current is Dom.Text found)
            {
                return new TextPosition(found, found.Length);
            }
        }

        return null;
    }

    private static Node? AfterSubtree(Node node, Node root)
    {
        for (Node? current = node; current is not null && current != root; current = current.ParentNode)
        {
            if (current.NextSibling is { } next)
            {
                return next;
            }
        }

        return null;
    }

    private static Node? Preceding(Node node)
    {
        if (node.PreviousSibling is not { } sibling)
        {
            return node.ParentNode;
        }

        while (sibling.LastChild is { } last)
        {
            sibling = last;
        }

        return sibling;
    }

    /// <summary>True if the text node's text can be selected: its user-select is not none.</summary>
    public static bool IsSelectable(Node node) =>
        node.FlatTreeParent is not Element parent || ElementStyle.Of(parent)?.Style.UserSelect != UserSelect.None;

    /// <summary>
    /// The text of the nearest block around the position, for a triple click: from the first text node to the last one inside
    /// the closest ancestor element that is not inline. Null if the node has no such ancestor with text.
    /// </summary>
    public static (TextPosition Start, TextPosition End)? ParagraphAt(TextPosition position)
    {
        for (var element = position.Node.FlatTreeParent as Element; element is not null; element = element.FlatTreeParent as Element)
        {
            if (ElementStyle.Of(element)?.Style.Display is { } display && display.Outside is not (DisplayOutside.Inline or DisplayOutside.Contents or DisplayOutside.None))
            {
                return Bounds(element);
            }
        }

        return position.Node.NodeDocument is { } document ? Bounds(document) : null;
    }

    /// <summary>
    /// The word, the run of white space or the single other character at a position (UAX #29-like: letters, digits, marks and
    /// connectors form words, an apostrophe between letters stays inside). A position right after a word selects that word.
    /// </summary>
    public static (TextPosition Start, TextPosition End) WordAt(TextPosition position)
    {
        var data = position.Node is CharacterData text ? text.Data : string.Empty;
        var i = Math.Clamp(position.Offset, 0, data.Length);
        if (i == data.Length || (KindAt(data, i) != CharKind.Word && i > 0 && KindAt(data, i - 1) == CharKind.Word))
        {
            i--;
        }

        if (i < 0)
        {
            return (position, position);
        }

        var kind = KindAt(data, i);
        var start = i;
        var end = i + 1;
        if (kind != CharKind.Other)
        {
            while (start > 0 && KindAt(data, start - 1) == kind)
            {
                start--;
            }

            while (end < data.Length && KindAt(data, end) == kind)
            {
                end++;
            }
        }

        return (position with { Offset = start }, position with { Offset = end });
    }

    /// <summary>
    /// The selected text as rendered, from the fragments: collapsed white space as laid out, a line feed at every block
    /// boundary and forced break, a space where a line wrapped at a space. Text with user-select: none is left out. The
    /// fragments of one line are read in logical order, so a line with right-to-left runs copies as typed, not as drawn.
    /// </summary>
    public static string TextOf(FragmentTree fragments, TextRange range)
    {
        var selected = new List<Piece>();
        foreach (var piece in Pieces(fragments))
        {
            if (piece.Text.Style.UserSelect != UserSelect.None && piece.Text.TryGetSelectedCharacters(range, out var from, out var to))
            {
                selected.Add(piece with { From = from, To = to });
            }
        }

        InLogicalOrder(selected);
        var text = new StringBuilder();
        Piece? previous = null;
        foreach (var piece in selected)
        {
            if (previous is { } before)
            {
                if (piece.Block != before.Block || (piece.Line != before.Line && before.Line is { EndsWithForcedBreak: true }))
                {
                    text.Append('\n');
                }
                else if (piece.Line != before.Line && WrappedAtSpace(before.Text, piece.Text, piece.From))
                {
                    text.Append(' ');
                }
            }

            text.Append(piece.Text.Text, piece.From, piece.To - piece.From);
            previous = piece;
        }

        return text.ToString();
    }

    /// <summary>A text fragment of a DOM text node with the block and the line it sits in and, if selected, its characters.</summary>
    internal readonly record struct Piece(TextFragment Text, Fragment Block, LineFragment? Line, int From = 0, int To = 0)
    {
        public TextPosition Start => new(Text.Node!, Text.SourceOffsets[From]);
    }

    /// <summary>The text fragments of the tree in fragment order (visual order inside a line).</summary>
    internal static List<Piece> Pieces(FragmentTree fragments)
    {
        var pieces = new List<Piece>();
        Collect(fragments.Root, fragments.Root, null, pieces);
        return pieces;
    }

    /// <summary>
    /// Puts the pieces of every line into logical order: a bidi line holds its text fragments in visual order.
    /// </summary>
    internal static void InLogicalOrder(List<Piece> pieces)
    {
        for (var i = 0; i < pieces.Count;)
        {
            var j = i + 1;
            while (j < pieces.Count && pieces[j].Line is not null && pieces[j].Line == pieces[i].Line)
            {
                j++;
            }

            if (j - i > 1)
            {
                var ordered = pieces.GetRange(i, j - i).OrderBy(piece => piece.Start, Comparer<TextPosition>.Create(TextRange.Compare)).ToList();
                pieces.RemoveRange(i, j - i);
                pieces.InsertRange(i, ordered);
            }

            i = j;
        }
    }

    // A soft wrap at a space: the space hangs at the end of the line (not in the fragment) or was removed at the start of the next.
    internal static bool WrappedAtSpace(Piece previous, Piece next) => WrappedAtSpace(previous.Text, next.Text, next.From);

    internal enum CharKind : byte { Word, Space, Other }

    private static void Collect(Fragment fragment, Fragment block, LineFragment? line, List<Piece> pieces)
    {
        switch (fragment)
        {
            case BoxFragment box:
                var inner = box.Box is InlineBox ? block : box;
                foreach (var child in box.Children)
                {
                    Collect(child, inner, line, pieces);
                }

                break;
            case LineFragment lineFragment:
                foreach (var child in lineFragment.Children)
                {
                    Collect(child, block, lineFragment, pieces);
                }

                break;
            case TextFragment { Node: CharacterData } text when text.Text.Length > 0 && text.SourceOffsets.Count == text.Text.Length + 1:
                pieces.Add(new Piece(text, block, line));
                break;
        }
    }

    // A soft wrap at a space: the space hangs at the end of the line (not in the fragment) or was removed at the start of the next.
    private static bool WrappedAtSpace(TextFragment previous, TextFragment next, int nextFrom)
    {
        var previousEnd = previous.Glyphs.TextStart + previous.Glyphs.TextLength;
        return (previousEnd < previous.Text.Length && previous.Text[previousEnd] == ' ')
            || (nextFrom > 0 && next.Text[nextFrom - 1] == ' ');
    }

    /// <summary>The outermost element around the node whose user-select is all, or null.</summary>
    private static Element? SelectAllRoot(Node node)
    {
        Element? root = null;
        for (var current = node.FlatTreeParent; current is Element element; current = element.FlatTreeParent)
        {
            if (ElementStyle.Of(element)?.Style.UserSelect == UserSelect.All)
            {
                root = element;
            }
        }

        return root;
    }

    /// <summary>The start of the first and the end of the last text node inside <paramref name="root"/>, or null if it has none.</summary>
    private static (TextPosition Start, TextPosition End)? Bounds(Node root)
    {
        Dom.Text? first = null;
        Dom.Text? last = null;
        foreach (var text in TextNodes(root))
        {
            first ??= text;
            last = text;
        }

        return first is null || last is null ? null : (new TextPosition(first, 0), new TextPosition(last, last.Data.Length));
    }

    // The text nodes in flat tree order: a host's shadow tree with its slotted content, not its light DOM children.
    private static IEnumerable<Dom.Text> TextNodes(Node root)
    {
        foreach (var child in root.FlatTreeChildren)
        {
            if (child is Dom.Text text)
            {
                yield return text;
            }

            foreach (var descendant in TextNodes(child))
            {
                yield return descendant;
            }
        }
    }

    internal static CharKind KindAt(string data, int index)
    {
        var c = data[index];
        if (char.IsWhiteSpace(c))
        {
            return CharKind.Space;
        }

        if (IsWordChar(c))
        {
            return CharKind.Word;
        }

        // An apostrophe between two letters (don't, l'homme) belongs to the word.
        return c is '\'' or '’' && index > 0 && index + 1 < data.Length && char.IsLetter(data[index - 1])
            && char.IsLetter(data[index + 1])
            ? CharKind.Word
            : CharKind.Other;
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is
        UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
        or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.Surrogate;
}
