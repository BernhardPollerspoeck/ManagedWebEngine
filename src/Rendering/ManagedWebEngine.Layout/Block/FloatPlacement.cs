using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Block;

/// <summary>Lays out a float shrink-to-fit and places it among the floats before it (CSS 2.2 §9.5.1, §9.5.2, §10.3.5).</summary>
internal static class FloatPlacement
{
    /// <summary>
    /// Returns the exclusion space with the float added; <paramref name="position"/> is the float's border box origin in the
    /// frame of the containing block's content box. Margins of floats never collapse.
    /// </summary>
    public static ExclusionSpace Place(Box box, in BoxEdges edges, float minTop, float contentWidth, float? definiteHeight,
        ExclusionSpace exclusions, ILayoutContext context, out BoxFragment fragment, out Point position)
    {
        var margin = edges.Margin;
        var available = Math.Max(0, contentWidth - margin.Left - margin.Right);
        fragment = context.LayoutChild(box, new ConstraintSpace(available, null, contentWidth, definiteHeight)).Fragment;
        var style = box.Style;
        if (style.Clear != Clear.None && exclusions.ClearanceEdge(style.Clear) is { } edge)
        {
            minTop = Math.Max(minTop, edge);
        }

        var marginSize = new Size(fragment.Size.Width + margin.Left + margin.Right, fragment.Size.Height + margin.Top + margin.Bottom);
        var rect = exclusions.PlaceFloat(marginSize, style.Float, minTop, 0, contentWidth);
        position = new Point(rect.X + margin.Left, rect.Y + margin.Top);
        return exclusions.Add(new Exclusion(rect, style.Float));
    }
}
