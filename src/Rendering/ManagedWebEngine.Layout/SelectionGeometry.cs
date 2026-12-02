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

    /// <summary>The rendered character boundary nearest to <paramref name="x"/> (from the fragment's left edge).</summary>
    public static int BoundaryAt(TextFragment text, float x)
    {
        var run = text.Glyphs;
        var pen = 0f;
        for (var g = 0; g < run.GlyphIds.Length; g++)
        {
            var advance = run.Advances[g];
            if (x < pen + advance / 2)
            {
                return run.Clusters[g];
            }

            pen += advance;
        }

        return run.TextStart + run.TextLength;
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

            var left = BoundaryX(placed.Text, from);
            var right = BoundaryX(placed.Text, to);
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
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            Collect(child, x, y, result);
        }
    }
}
