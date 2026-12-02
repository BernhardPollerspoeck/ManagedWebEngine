using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>A placed float: its margin box and the side it floats to.</summary>
public readonly record struct Exclusion(Rect MarginBox, Float Side);

/// <summary>
/// The floats of a block formatting context that line boxes and new formatting context roots avoid (CSS 2.2 §9.5).
/// Immutable; coordinates are relative to the frame of whoever holds it (see <see cref="ConstraintSpace.Exclusions"/>).
/// </summary>
public sealed class ExclusionSpace
{
    private const float Epsilon = 0.01f;

    private ExclusionSpace(IReadOnlyList<Exclusion> exclusions) => Exclusions = exclusions;

    public static ExclusionSpace Empty { get; } = new([]);

    public IReadOnlyList<Exclusion> Exclusions { get; }

    public bool IsEmpty => Exclusions.Count == 0;

    /// <summary>The space with one more float.</summary>
    public ExclusionSpace Add(Exclusion exclusion) => new([.. Exclusions, exclusion]);

    /// <summary>The same floats moved by (dx, dy): into the frame of a box whose origin lies at (-dx, -dy) of this frame.</summary>
    public ExclusionSpace Translate(float dx, float dy) =>
        IsEmpty || (dx == 0 && dy == 0)
            ? this
            : new(Exclusions.Select(e => e with { MarginBox = e.MarginBox with { X = e.MarginBox.X + dx, Y = e.MarginBox.Y + dy } }).ToArray());

    /// <summary>
    /// The horizontal band free of floats between <paramref name="left"/> and <paramref name="right"/> for the vertical range
    /// from <paramref name="top"/> with the given height (a zero height means the floats at that one position).
    /// </summary>
    public (float Left, float Right) Band(float top, float height, float left, float right)
    {
        foreach (var exclusion in Exclusions)
        {
            if (!Overlaps(exclusion.MarginBox, top, height))
            {
                continue;
            }

            var box = exclusion.MarginBox;
            if (exclusion.Side == Float.Left)
            {
                left = Math.Max(left, box.X + box.Width);
            }
            else
            {
                right = Math.Min(right, box.X);
            }
        }

        return (left, right);
    }

    /// <summary>The nearest bottom edge below <paramref name="y"/> of a float that reaches over it; null if none.</summary>
    public float? NextBottomBelow(float y)
    {
        float? next = null;
        foreach (var exclusion in Exclusions)
        {
            var bottom = exclusion.MarginBox.Y + exclusion.MarginBox.Height;
            if (bottom > y + Epsilon && (next is null || bottom < next))
            {
                next = bottom;
            }
        }

        return next;
    }

    /// <summary>The bottom edge of the lowest float a box with this clear value must go below (CSS 2.2 §9.5.2); null if none.</summary>
    public float? ClearanceEdge(Clear clear)
    {
        float? edge = null;
        foreach (var exclusion in Exclusions)
        {
            var matches = clear == Clear.Both || (clear == Clear.Left && exclusion.Side == Float.Left)
                || (clear == Clear.Right && exclusion.Side == Float.Right);
            if (matches)
            {
                var bottom = exclusion.MarginBox.Y + exclusion.MarginBox.Height;
                edge = edge is null ? bottom : Math.Max(edge.Value, bottom);
            }
        }

        return edge;
    }

    /// <summary>The bottom edge of the lowest float; null if none.</summary>
    public float? Bottom => ClearanceEdge(Clear.Both);

    /// <summary>The top edge of the last float placed; floats never go above it (CSS 2.2 §9.5.1 rule 5).</summary>
    public float LastTop => IsEmpty ? float.NegativeInfinity : Exclusions[^1].MarginBox.Y;

    /// <summary>
    /// Places a float's margin box after CSS 2.2 §9.5.1 inside the containing block from <paramref name="left"/> to
    /// <paramref name="right"/>: no higher than <paramref name="minTop"/> and the earlier floats, as high as possible, then as far
    /// to its side as possible; where it does not fit next to earlier floats it moves down below them.
    /// </summary>
    public Rect PlaceFloat(Size marginSize, Float side, float minTop, float left, float right)
    {
        var top = Math.Max(minTop, LastTop);
        while (true)
        {
            var band = Band(top, marginSize.Height, left, right);
            var fits = band.Right - band.Left + Epsilon >= marginSize.Width;
            // A float wider than the containing block goes where no float is beside it.
            var nothingBeside = band.Left <= left + Epsilon && band.Right >= right - Epsilon;
            if (fits || nothingBeside || NextBottomBelow(top) is not { } next)
            {
                var x = side == Float.Left ? band.Left : band.Right - marginSize.Width;
                return new Rect(x, top, marginSize.Width, marginSize.Height);
            }

            top = next;
        }
    }

    private static bool Overlaps(Rect box, float top, float height) =>
        box.Height > 0 && box.Width > 0 && box.Y < top + Math.Max(height, Epsilon) - Epsilon / 2 && box.Y + box.Height > top + Epsilon / 2;
}
