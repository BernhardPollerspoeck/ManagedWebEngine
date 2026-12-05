using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Core;

/// <summary>A match of find in page (#1297): its range in the document and the text nodes it covers.</summary>
internal sealed record FindMatch(TextRange Range, Node[] Nodes);

/// <summary>
/// Find in page (#1297) over one document: the text as rendered, read from the fragments as a copy reads it
/// (<see cref="TextSelection.TextOf"/>): white space collapsed as laid out, inline boxes joined across element boundaries
/// (<c>foo&lt;b&gt;bar&lt;/b&gt;</c> holds "foobar"), the lines of a bidi paragraph in logical order, a space where a line
/// wrapped at one. Blocks and forced breaks separate the text: a match never spans them. Text that is not rendered
/// (display: none), not visible (visibility: hidden) or inert is not found.
/// </summary>
internal static class FindInPage
{
    // Ends the text of a block: no search text holds it (white space in the search text becomes a space).
    private const char BlockEnd = '\n';

    /// <summary>The search text as it is matched: every run of white space one space. Empty if nothing is left to find.</summary>
    public static string Normalize(string text)
    {
        var normalized = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (normalized.Length == 0 || normalized[^1] != ' ')
                {
                    normalized.Append(' ');
                }
            }
            else
            {
                normalized.Append(c);
            }
        }

        return normalized.ToString();
    }

    /// <summary>
    /// The matches of <paramref name="text"/> (normalized, see <see cref="Normalize"/>) in the fragments, in reading order,
    /// not overlapping; case-insensitive unless <paramref name="matchCase"/>.
    /// </summary>
    public static List<FindMatch> Search(FragmentTree fragments, string text, bool matchCase)
    {
        var matches = new List<FindMatch>();
        if (text.Length == 0)
        {
            return matches;
        }

        var pieces = new List<TextSelection.Piece>();
        foreach (var piece in TextSelection.Pieces(fragments))
        {
            var fragment = piece.Text;
            var first = Math.Clamp(fragment.Glyphs.TextStart, 0, fragment.Text.Length);
            var last = Math.Clamp(fragment.Glyphs.TextStart + fragment.Glyphs.TextLength, first, fragment.Text.Length);
            if (last > first && fragment.Style.Visibility == Visibility.Visible && !Document.IsInert(fragment.Node!))
            {
                pieces.Add(piece with { From = first, To = last });
            }
        }

        TextSelection.InLogicalOrder(pieces);

        // The page's text, and for each of its characters the DOM positions before and after it (none for a block end).
        var flat = new StringBuilder();
        var starts = new List<TextPosition?>();
        var ends = new List<TextPosition?>();
        TextSelection.Piece? previous = null;
        foreach (var piece in pieces)
        {
            if (previous is { } before)
            {
                if (piece.Block != before.Block || (piece.Line != before.Line && before.Line is { EndsWithForcedBreak: true }))
                {
                    flat.Append(BlockEnd);
                    starts.Add(null);
                    ends.Add(null);
                }
                else if (piece.Line != before.Line && TextSelection.WrappedAtSpace(before, piece))
                {
                    // The space a line wrapped at is not in the fragments: it stands between the two lines' text.
                    var at = new TextPosition(before.Text.Node!, before.Text.SourceOffsets[before.To]);
                    flat.Append(' ');
                    starts.Add(at);
                    ends.Add(at);
                }
            }

            var fragment = piece.Text;
            for (var i = piece.From; i < piece.To; i++)
            {
                flat.Append(fragment.Text[i]);
                starts.Add(new TextPosition(fragment.Node!, fragment.SourceOffsets[i]));
                ends.Add(new TextPosition(fragment.Node!, fragment.SourceOffsets[i + 1]));
            }

            previous = piece;
        }

        var haystack = matchCase ? flat.ToString() : Fold(flat.ToString());
        var needle = matchCase ? text : Fold(text);
        for (var index = haystack.IndexOf(needle, StringComparison.Ordinal); index >= 0;
            index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            if (starts[index] is not { } start || ends[index + needle.Length - 1] is not { } end)
            {
                continue;
            }

            var nodes = new List<Node>();
            for (var i = index; i < index + needle.Length; i++)
            {
                if (starts[i] is { } position && (nodes.Count == 0 || nodes[^1] != position.Node))
                {
                    nodes.Add(position.Node);
                }
            }

            matches.Add(new FindMatch(TextRange.Between(start, end), [.. nodes]));
        }

        return matches;
    }

    /// <summary>The highlights of the matches per text node, the one at <paramref name="active"/> marked active.</summary>
    public static Dictionary<Node, IReadOnlyList<TextHighlight>> Highlights(IReadOnlyList<FindMatch> matches, FindMatch? active)
    {
        var lists = new Dictionary<Node, List<TextHighlight>>();
        foreach (var match in matches)
        {
            foreach (var node in match.Nodes)
            {
                if (!lists.TryGetValue(node, out var list))
                {
                    lists[node] = list = [];
                }

                list.Add(new TextHighlight(match.Range, ReferenceEquals(match, active)));
            }
        }

        return lists.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<TextHighlight>)pair.Value);
    }

    // Lower case character by character, so the folded text keeps the positions of the original.
    private static string Fold(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            span[i] = char.ToLowerInvariant(source[i]);
        }
    });
}
