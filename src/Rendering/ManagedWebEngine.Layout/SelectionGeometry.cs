using ManagedWebEngine.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Text positions on text fragments, shared by the layout engine's hit testing and selection rectangles and by the paint
/// phase's selection highlight. Character boundaries follow the glyph clusters, left to right.
/// </summary>
internal static class SelectionGeometry
{
    /// <summary>A text fragment of a DOM text node with its border box origin in document coordinates.</summary>
    public readonly record struct PlacedText(TextFragment Text, Point Position);

    /// <summary>The text fragments of DOM text nodes in tree order, with their positions (as hit testing places them).</summary>
    public static List<PlacedText> TextFragments(FragmentTree fragments)
    {
        var result = new List<PlacedText>();
        Collect(fragments.Root, 0, 0, result);
        return result;
    }

    /// <summary>True if the fragment's characters can be mapped to offsets in a DOM text node.</summary>
    public static bool HasSource(TextFragment text) =>
        text.Node is CharacterData && text.SourceOffsets.Count == text.Text.Length + 1 && text.Text.Length > 0;

    /// <summary>The x of the boundary before rendered character <paramref name="index"/>, from the fragment's left edge.</summary>
    public static float BoundaryX(TextFragment text, int index)
    {
        var run = text.Glyphs;
        var pen = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            if (run.Clusters[g] >= index)
            {
                return pen;
            }

            pen += run.Advances[g];
        }

        return pen;
    }

    /// <summary>
    /// The horizontal extent, from the fragment's left edge, of the glyphs of the rendered characters from
    /// <paramref name="from"/> to <paramref name="to"/> (exclusive). In a right-to-left run the glyphs are in visual order, so
    /// the extent is the one of the glyphs whose cluster lies in the range, not the distance between two boundaries.
    /// </summary>
    public static (float Left, float Right) SpanX(TextFragment text, int from, int to)
    {
        var run = text.Glyphs;
        var pen = 0f;
        float? left = null;
        var right = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            var advance = run.Advances[g];
            if (run.Clusters[g] >= from && run.Clusters[g] < to)
            {
                left ??= pen;
                right = pen + advance;
            }

            pen += advance;
        }

        return left is { } start ? (start, right) : (BoundaryX(text, from), BoundaryX(text, from));
    }

    /// <summary>True if the glyphs of the run are in visual order of a right-to-left run: the clusters fall from left to right.</summary>
    private static bool IsRightToLeft(GlyphRun run) => run.Clusters.Length > 1 && run.Clusters[0] > run.Clusters[^1];

    // The text index after the characters of the glyph's cluster: the next higher cluster of the run, or the end of the run.
    private static int ClusterEnd(GlyphRun run, int glyph, int runEnd)
    {
        var cluster = run.Clusters[glyph];
        var next = runEnd;
        foreach (var other in run.Clusters)
        {
            if (other > cluster && other < next)
            {
                next = other;
            }
        }

        return next;
    }

    /// <summary>The rendered character boundary nearest to <paramref name="x"/> (from the fragment's left edge).</summary>
    public static int BoundaryAt(TextFragment text, float x)
    {
        var run = text.Glyphs;
        var end = run.TextStart + run.TextLength;
        var rtl = IsRightToLeft(run);
        var pen = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            var advance = run.Advances[g];
            if (x < pen + advance / 2)
            {
                // In a right-to-left run the left half of a glyph is the end of its characters, the right half their start.
                return rtl ? ClusterEnd(run, g, end) : run.Clusters[g];
            }

            pen += advance;
        }

        return rtl ? run.Clusters[^1] : end;
    }

    /// <summary>The nearest text position to the point, or null if there is no text.</summary>
    public static TextPosition? HitTest(FragmentTree fragments, Point point)
    {
        PlacedText? best = null;
        var bestDy = float.PositiveInfinity;
        var bestDx = float.PositiveInfinity;
        foreach (var placed in TextFragments(fragments))
        {
            if (!HasSource(placed.Text))
            {
                continue;
            }

            var dy = Distance(point.Y, placed.Position.Y, placed.Text.Size.Height);
            var dx = Distance(point.X, placed.Position.X, placed.Text.Size.Width);
            if (dy < bestDy || (dy == bestDy && dx < bestDx))
            {
                best = placed;
                bestDy = dy;
                bestDx = dx;
            }
        }

        if (best is not { } hit)
        {
            return null;
        }

        var index = BoundaryAt(hit.Text, point.X - hit.Position.X);
        return new TextPosition(hit.Text.Node!, hit.Text.SourceOffsets[index]);
    }

    public static IReadOnlyList<Rect> Rects(FragmentTree fragments, TextRange range)
    {
        var rects = new List<Rect>();
        foreach (var placed in TextFragments(fragments))
        {
            if (placed.Text.Style.UserSelect == UserSelect.None || !placed.Text.TryGetSelectedCharacters(range, out var from, out var to))
            {
                continue;
            }

            var (left, right) = SpanX(placed.Text, from, to);
            rects.Add(new Rect(placed.Position.X + left, placed.Position.Y, right - left, placed.Text.Size.Height));
        }

        return rects;
    }

    private static float Distance(float value, float start, float length) =>
        value < start ? start - value : value >= start + length ? value - (start + length) : 0;

    private static void Collect(Fragment fragment, float originX, float originY, List<PlacedText> result)
    {
        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        if (fragment is TextFragment { Node: not null } text)
        {
            result.Add(new PlacedText(text, new Point(x, y)));
            return;
        }

        var children = fragment switch
        {
            BoxFragment box => box.Children,
            // A line cut by text-overflow: ellipsis places the caret in its whole text (#1607).
            LineFragment line => (line.Unellipsized ?? line).Children,
            _ => [],
        };
        foreach (var child in children)
        {
            Collect(child, x, y, result);
        }
    }
}
