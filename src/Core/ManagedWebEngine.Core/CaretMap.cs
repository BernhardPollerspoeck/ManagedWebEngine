using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>
/// The places a selection can end in the rendered text, in logical order, for Shift+arrow keys: one entry per rendered
/// character (collapsed white space has none), with a line feed between two blocks. A position in the DOM data maps to a
/// caret index and back, so moving by a character or a word never lands in white space the page does not show.
/// </summary>
internal sealed class CaretMap
{
    private readonly List<TextPosition> _starts = [];
    private readonly List<TextPosition> _ends = [];
    private readonly List<bool> _rtl = [];
    private readonly System.Text.StringBuilder _text = new();
    private string? _flat;

    public CaretMap(FragmentTree fragments)
    {
        var pieces = TextSelection.Pieces(fragments).Where(piece => piece.Text.Style.UserSelect != UserSelect.None).ToList();
        // The fragments of a bidi line come in visual order: sort every run of one line into logical order.
        var comparer = Comparer<TextPosition>.Create(TextRange.Compare);
        for (var i = 0; i < pieces.Count;)
        {
            var j = i + 1;
            while (j < pieces.Count && pieces[j].Line is not null && pieces[j].Line == pieces[i].Line)
            {
                j++;
            }

            if (j - i > 1)
            {
                var ordered = pieces.GetRange(i, j - i).OrderBy(piece => FirstStart(piece), comparer).ToList();
                pieces.RemoveRange(i, j - i);
                pieces.InsertRange(i, ordered);
            }

            i = j;
        }

        Fragment? block = null;
        foreach (var piece in pieces)
        {
            var text = piece.Text;
            var first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
            var last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
            if (first == last)
            {
                continue;
            }

            // The direction of the element (the paragraph), not of the bidi run: a move always goes on logically through the
            // text and never gets stuck at a run boundary. Inside a run of the other direction (a Hebrew word in a
            // left-to-right paragraph, English in a dir="rtl" one) the selection therefore grows against the visual direction.
            var rtl = text.Style.Direction == Direction.Rtl;
            if (block is not null && piece.Block != block)
            {
                var position = new TextPosition(text.Node!, text.SourceOffsets[first]);
                Add(position, position, '\n', rtl);
            }

            block = piece.Block;
            for (var i = first; i < last; i++)
            {
                Add(new TextPosition(text.Node!, text.SourceOffsets[i]), new TextPosition(text.Node!, text.SourceOffsets[i + 1]), text.Text[i], rtl);
            }
        }
    }

    private static TextPosition FirstStart(TextSelection.Piece piece) =>
        new(piece.Text.Node!, piece.Text.SourceOffsets[Math.Clamp(piece.Text.Glyphs.TextStart, 0, piece.Text.Text.Length)]);

    private void Add(TextPosition start, TextPosition end, char c, bool rtl)
    {
        _starts.Add(start);
        _ends.Add(end);
        _text.Append(c);
        _rtl.Add(rtl);
    }

    public bool IsEmpty => _starts.Count == 0;

    /// <summary>The caret index of a position: the number of characters that start before it (and not the line feed right there).</summary>
    public int IndexOf(TextPosition position)
    {
        int low = 0, high = _starts.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (TextRange.Compare(_starts[middle], position) < 0)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        // A position at the start of a block is the same place as the line feed before it: take the side after it.
        while (low < _starts.Count && _starts[low] == _ends[low])
        {
            low++;
        }

        return low;
    }

    /// <summary>The position of a caret index: the start of the character after it, the end of the last character at the end.</summary>
    public TextPosition At(int index) => index < _starts.Count ? _starts[index] : _ends[^1];

    /// <summary>True if the element of the text around the caret index is right-to-left: the arrow keys then move the other way.</summary>
    public bool IsRtl(int index) => _rtl[Math.Clamp(index, 0, _rtl.Count - 1)];

    /// <summary>
    /// The position one character, or one word, before or after <paramref name="from"/>; null if there is none. A word move goes
    /// to the start of the next word (as on Windows) or the start of the word before.
    /// </summary>
    public TextPosition? Move(TextPosition from, bool forward, bool byWord)
    {
        var index = IndexOf(from);
        var n = _starts.Count;
        var target = index;
        if (!byWord)
        {
            target = forward ? index + 1 : index - 1;
        }
        else if (forward)
        {
            if (index < n && Kind(index) != TextSelection.CharKind.Space)
            {
                var kind = Kind(index);
                target = index + 1;
                while (kind == TextSelection.CharKind.Word && target < n && Kind(target) == kind)
                {
                    target++;
                }
            }

            while (target < n && Kind(target) == TextSelection.CharKind.Space)
            {
                target++;
            }
        }
        else
        {
            while (target > 0 && Kind(target - 1) == TextSelection.CharKind.Space)
            {
                target--;
            }

            if (target > 0)
            {
                var kind = Kind(target - 1);
                target--;
                while (kind == TextSelection.CharKind.Word && target > 0 && Kind(target - 1) == kind)
                {
                    target--;
                }
            }
        }

        // A line feed between blocks has no extent: keep going until the position changes.
        while (target >= 0 && target <= n && At(Math.Clamp(target, 0, n)) == from)
        {
            target += forward ? 1 : -1;
        }

        return target < 0 || target > n ? null : At(target);
    }

    private TextSelection.CharKind Kind(int index) => TextSelection.KindAt(_flat ??= _text.ToString(), index);
}
