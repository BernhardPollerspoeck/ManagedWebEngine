using System.Globalization;
using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's text selection: an anchor (where the selection started) and a focus (where it ends), both DOM positions in
/// text nodes, so the selection survives relayout. Also the rules around it: user-select, word boundaries for a
/// double-click, select all, and the selected text as rendered for copying.
/// </summary>
internal sealed class TextSelection
{
    public TextPosition? Anchor { get; private set; }

    public TextPosition? Focus { get; private set; }

    /// <summary>The selected range; null if nothing is selected (no selection or a collapsed one).</summary>
    public TextRange? Range => Anchor is { } anchor && Focus is { } focus && anchor != focus ? TextRange.Between(anchor, focus) : null;

    public void Clear()
    {
        Anchor = null;
        Focus = null;
    }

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

        Anchor = anchor;
        Focus = focus;
    }

    /// <summary>Selects the whole document: from the start of its first text node to the end of its last.</summary>
    public void SelectAll(Document document)
    {
        if (Bounds(document) is var (start, end))
        {
            Anchor = start;
            Focus = end;
        }
        else
        {
            Clear();
        }
    }

    /// <summary>True if the text node's text can be selected: its user-select is not none.</summary>
    public static bool IsSelectable(Node node) =>
        node.ParentNode is not Element parent || ElementStyle.Of(parent)?.Style.UserSelect != UserSelect.None;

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
    /// The selected text as rendered, from the fragments in tree order: collapsed white space as laid out, a line feed at
    /// every block boundary and forced break, a space where a line wrapped at a space. Text with user-select: none is left out.
    /// </summary>
    public static string TextOf(FragmentTree fragments, TextRange range)
    {
        var text = new StringBuilder();
        var state = new CopyState();
        Append(fragments.Root, fragments.Root, null, range, text, ref state);
        return text.ToString();
    }

    private enum CharKind : byte { Word, Space, Other }

    private struct CopyState
    {
        public TextFragment? Previous;
        public Fragment? PreviousBlock;
        public LineFragment? PreviousLine;
    }

    private static void Append(Fragment fragment, Fragment block, LineFragment? line, TextRange range, StringBuilder text,
        ref CopyState state)
    {
        switch (fragment)
        {
            case BoxFragment box:
                var inner = box.Box is InlineBox ? block : box;
                foreach (var child in box.Children)
                {
                    Append(child, inner, line, range, text, ref state);
                }

                break;
            case LineFragment lineFragment:
                foreach (var child in lineFragment.Children)
                {
                    Append(child, block, lineFragment, range, text, ref state);
                }

                break;
            case TextFragment textFragment when textFragment.Style.UserSelect != UserSelect.None
                && textFragment.TryGetSelectedCharacters(range, out var from, out var to):
                if (state.Previous is { } previous)
                {
                    if (block != state.PreviousBlock || (line != state.PreviousLine && state.PreviousLine is { EndsWithForcedBreak: true }))
                    {
                        text.Append('\n');
                    }
                    else if (line != state.PreviousLine && WrappedAtSpace(previous, textFragment, from))
                    {
                        text.Append(' ');
                    }
                }

                text.Append(textFragment.Text, from, to - from);
                state.Previous = textFragment;
                state.PreviousBlock = block;
                state.PreviousLine = line;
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
        for (var current = node.ParentNode; current is Element element; current = element.ParentNode)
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

    private static IEnumerable<Dom.Text> TextNodes(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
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

    private static CharKind KindAt(string data, int index)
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
