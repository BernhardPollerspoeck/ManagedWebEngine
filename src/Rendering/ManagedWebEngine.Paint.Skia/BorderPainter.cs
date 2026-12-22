using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// Draws <see cref="DrawBorder"/>: the ring between the outer and the inner rounded rectangle, one side at a time,
/// each side clipped to its trapezoid (corners split along the line from the outer to the inner corner); adjacent filled
/// sides of the same colour are clipped to their trapezoids together, so their corner join has no seam.
/// Solid, Dashed, Dotted and Double; Groove, Ridge, Inset and Outset are drawn solid.
/// </summary>
internal static class BorderPainter
{
    public static void Draw(SKCanvas canvas, DrawBorder border)
    {
        var w = border.Widths;
        if (w.Top <= 0 && w.Right <= 0 && w.Bottom <= 0 && w.Left <= 0)
        {
            return;
        }

        using var outer = SkiaPaintBackend.ToRoundRect(border.Rect, border.Radii);
        using var inner = Inset(border.Rect, border.Radii, w, 1);

        if (IsUniformSolid(border))
        {
            using var paint = SkiaPaintBackend.Fill(border.Top.Color);
            canvas.DrawRoundRectDifference(outer, inner, paint);
            return;
        }

        canvas.Save();
        canvas.ClipRoundRect(outer, SKClipOperation.Intersect, true);
        canvas.ClipRoundRect(inner, SKClipOperation.Difference, true);
        (BorderSide Side, float Width, Side Which)[] sides =
            [(border.Top, w.Top, Side.Top), (border.Right, w.Right, Side.Right), (border.Bottom, w.Bottom, Side.Bottom), (border.Left, w.Left, Side.Left)];
        var drawn = new bool[sides.Length];
        // On whole device pixels and without radii, the join of two painted sides is drawn crisp (#1483); the sides that
        // paint nothing keep their anti-aliased joins (a disclosure triangle's slopes).
        var crisp = IsOnWholePixels(canvas, border);
        using var unpainted = new SKPath();
        if (crisp)
        {
            foreach (var (side, width, which) in sides)
            {
                if (width > 0 && side.Color.A == 0)
                {
                    using var trapezoid = Trapezoid(border.Rect, w, which);
                    unpainted.AddPath(trapezoid);
                }
            }
        }

        for (var i = 0; i < sides.Length; i++)
        {
            var (side, width, which) = sides[i];
            if (drawn[i] || width <= 0 || side.Color.A == 0)
            {
                continue;
            }

            if (!IsFilled(side, width))
            {
                DrawSide(canvas, border, outer, inner, side, width, which);
                continue;
            }

            // The filled sides of one colour are one shape (#1483): drawn side by side, each anti-aliased corner join would
            // leave a seam where the two partial coverages meet (Acid2's nose). When crisp, the trapezoids (with those of the
            // sides that paint nothing, whose joins the anti-aliased clip below draws) clip without anti-aliasing, so a pixel
            // on the join of two painted colours takes one of them, not a blend; moved down by a sixteenth of a device pixel,
            // a pixel whose centre lies exactly on a diagonal join takes the colour of the side above it (Acid2's nose, as its
            // reference).
            using var trapezoids = new SKPath();
            for (var j = i; j < sides.Length; j++)
            {
                if (!drawn[j] && sides[j].Width > 0 && sides[j].Side.Color == side.Color && IsFilled(sides[j].Side, sides[j].Width))
                {
                    using var trapezoid = Trapezoid(border.Rect, w, sides[j].Which);
                    trapezoids.AddPath(trapezoid);
                    drawn[j] = true;
                }
            }

            canvas.Save();
            if (crisp)
            {
                if (!unpainted.IsEmpty)
                {
                    canvas.ClipPath(unpainted, SKClipOperation.Difference, true);
                    trapezoids.AddPath(unpainted);
                }

                trapezoids.Offset(0, 1f / 16 / canvas.TotalMatrix.ScaleY);
                canvas.ClipPath(trapezoids, SKClipOperation.Intersect, false);
            }
            else
            {
                canvas.ClipPath(trapezoids, SKClipOperation.Intersect, true);
            }

            using var paint = SkiaPaintBackend.Fill(side.Color);
            canvas.DrawRoundRectDifference(outer, inner, paint);
            canvas.Restore();
        }

        canvas.Restore();
    }

    /// <summary>
    /// Whether the border box and its inner edges lie on whole device pixels under a matrix that only scales (not mirrored) and moves,
    /// with square corners: then only the diagonal joins differ between anti-aliased and crisp drawing.
    /// </summary>
    private static bool IsOnWholePixels(SKCanvas canvas, DrawBorder border)
    {
        var m = canvas.TotalMatrix;
        if (m.SkewX != 0 || m.SkewY != 0 || m.Persp0 != 0 || m.Persp1 != 0 || m.ScaleX <= 0 || m.ScaleY <= 0 || border.Radii != default)
        {
            return false;
        }

        var (rect, w) = (border.Rect, border.Widths);
        float[] xs = [rect.X, rect.X + w.Left, rect.X + rect.Width - w.Right, rect.X + rect.Width];
        float[] ys = [rect.Y, rect.Y + w.Top, rect.Y + rect.Height - w.Bottom, rect.Y + rect.Height];
        return xs.All(x => IsWhole(x * m.ScaleX + m.TransX)) && ys.All(y => IsWhole(y * m.ScaleY + m.TransY));
    }

    private static bool IsWhole(float value) => Math.Abs(value - MathF.Round(value)) < 0.001f;

    /// <summary>A side drawn as the whole ring within its trapezoid: every style but dashed, dotted and a wide enough double.</summary>
    private static bool IsFilled(BorderSide side, float width) =>
        side.Style is not (BorderLineStyle.Dashed or BorderLineStyle.Dotted) && !(side.Style == BorderLineStyle.Double && width >= 3);

    private static void DrawSide(SKCanvas canvas, DrawBorder border, SKRoundRect outer, SKRoundRect inner, BorderSide side, float width, Side which)
    {
        if (width <= 0 || side.Color.A == 0)
        {
            return;
        }

        canvas.Save();
        using (var trapezoid = Trapezoid(border.Rect, border.Widths, which))
        {
            canvas.ClipPath(trapezoid, SKClipOperation.Intersect, true);
        }

        using var paint = SkiaPaintBackend.Fill(side.Color);
        switch (side.Style)
        {
            case BorderLineStyle.Double when width >= 3:
                using (var outerThird = Inset(border.Rect, border.Radii, border.Widths, 1f / 3))
                using (var innerThird = Inset(border.Rect, border.Radii, border.Widths, 2f / 3))
                {
                    canvas.DrawRoundRectDifference(outer, outerThird, paint);
                    canvas.DrawRoundRectDifference(innerThird, inner, paint);
                }

                break;
            case BorderLineStyle.Dashed or BorderLineStyle.Dotted:
                var dotted = side.Style == BorderLineStyle.Dotted;
                using (var center = Inset(border.Rect, border.Radii, border.Widths, 0.5f))
                using (var dash = dotted
                           ? SKPathEffect.CreateDash([0, 2 * width], 0)
                           : SKPathEffect.CreateDash([3 * width, 3 * width], 0))
                {
                    paint.Style = SKPaintStyle.Stroke;
                    paint.StrokeWidth = width;
                    paint.StrokeCap = dotted ? SKStrokeCap.Round : SKStrokeCap.Butt;
                    paint.PathEffect = dash;
                    canvas.DrawRoundRect(center, paint);
                }

                break;
            default:
                canvas.DrawRoundRectDifference(outer, inner, paint);
                break;
        }

        canvas.Restore();
    }

    private static bool IsUniformSolid(DrawBorder border) =>
        border.Top.Style == BorderLineStyle.Solid && border.Top == border.Right && border.Top == border.Bottom && border.Top == border.Left;

    /// <summary>The rectangle inset by <paramref name="factor"/> times the widths, with the radii shrunk alike.</summary>
    private static SKRoundRect Inset(Rect rect, CornerRadii radii, Edges widths, float factor)
    {
        var (t, r, b, l) = (widths.Top * factor, widths.Right * factor, widths.Bottom * factor, widths.Left * factor);
        var inset = new Rect(rect.X + l, rect.Y + t, Math.Max(0, rect.Width - l - r), Math.Max(0, rect.Height - t - b));
        var shrunk = new CornerRadii(
            Shrink(radii.TopLeft, l, t),
            Shrink(radii.TopRight, r, t),
            Shrink(radii.BottomRight, r, b),
            Shrink(radii.BottomLeft, l, b));
        return SkiaPaintBackend.ToRoundRect(inset, shrunk);
    }

    private static Size Shrink(Size radius, float horizontal, float vertical) =>
        new(Math.Max(0, radius.Width - horizontal), Math.Max(0, radius.Height - vertical));

    private static SKPath Trapezoid(Rect rect, Edges w, Side side)
    {
        var (x0, y0, x1, y1) = (rect.X, rect.Y, rect.X + rect.Width, rect.Y + rect.Height);
        var (ix0, iy0, ix1, iy1) = (x0 + w.Left, y0 + w.Top, x1 - w.Right, y1 - w.Bottom);
        SKPoint[] points = side switch
        {
            Side.Top => [new(x0, y0), new(x1, y0), new(ix1, iy0), new(ix0, iy0)],
            Side.Right => [new(x1, y0), new(x1, y1), new(ix1, iy1), new(ix1, iy0)],
            Side.Bottom => [new(x1, y1), new(x0, y1), new(ix0, iy1), new(ix1, iy1)],
            _ => [new(x0, y1), new(x0, y0), new(ix0, iy0), new(ix0, iy1)],
        };
        var path = new SKPath();
        path.AddPoly(points, true);
        return path;
    }

    private enum Side : byte { Top, Right, Bottom, Left }
}
