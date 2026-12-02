using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>Draws <see cref="DrawBoxShadow"/>: outer shadows outside the border box, inset shadows inside the padding box.</summary>
internal static class ShadowPainter
{
    public static void Draw(SKCanvas canvas, DrawBoxShadow shadow)
    {
        if (shadow.Color.A == 0 || shadow.Rect.Width <= 0 || shadow.Rect.Height <= 0)
        {
            return;
        }

        using var paint = SkiaPaintBackend.Fill(shadow.Color);
        using var blur = Blur(shadow.Blur);
        paint.MaskFilter = blur;
        using var box = SkiaPaintBackend.ToRoundRect(shadow.Rect, shadow.Radii);
        var moved = new Rect(shadow.Rect.X + shadow.Offset.X, shadow.Rect.Y + shadow.Offset.Y, shadow.Rect.Width, shadow.Rect.Height);

        canvas.Save();
        if (shadow.Inset)
        {
            // The shadow is everything inside the padding box except the moved and shrunk box (CSS Backgrounds 3, §7.1).
            canvas.ClipRoundRect(box, SKClipOperation.Intersect, true);
            var margin = shadow.Blur + Math.Abs(shadow.Spread) + Math.Abs(shadow.Offset.X) + Math.Abs(shadow.Offset.Y) + 1;
            using var path = new SKPath { FillType = SKPathFillType.EvenOdd };
            path.AddRect(SkiaPaintBackend.ToSk(Inflate(shadow.Rect, margin)));
            var hole = Inflate(moved, -shadow.Spread);
            if (hole.Width > 0 && hole.Height > 0)
            {
                using var holeShape = SkiaPaintBackend.ToRoundRect(hole, Spread(shadow.Radii, -shadow.Spread));
                path.AddRoundRect(holeShape);
            }

            canvas.DrawPath(path, paint);
        }
        else
        {
            // The shadow is the moved and grown box, never painted below the box itself (CSS Backgrounds 3, §7.1).
            canvas.ClipRoundRect(box, SKClipOperation.Difference, true);
            var shape = Inflate(moved, shadow.Spread);
            if (shape.Width > 0 && shape.Height > 0)
            {
                using var shapeRect = SkiaPaintBackend.ToRoundRect(shape, Spread(shadow.Radii, shadow.Spread));
                canvas.DrawRoundRect(shapeRect, paint);
            }
        }

        canvas.Restore();
    }

    /// <summary>The Gaussian blur of a shadow: sigma is half the blur radius; null without blur.</summary>
    public static SKMaskFilter? Blur(float blurRadius) =>
        blurRadius > 0 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blurRadius / 2) : null;

    private static Rect Inflate(Rect rect, float by) =>
        new(rect.X - by, rect.Y - by, rect.Width + 2 * by, rect.Height + 2 * by);

    private static CornerRadii Spread(CornerRadii radii, float spread) => new(
        Spread(radii.TopLeft, spread), Spread(radii.TopRight, spread), Spread(radii.BottomRight, spread), Spread(radii.BottomLeft, spread));

    private static Size Spread(Size radius, float spread) => radius.Width > 0 && radius.Height > 0
        ? new Size(Spread(radius.Width, spread), Spread(radius.Height, spread))
        : default;

    /// <summary>
    /// A corner radius grown by the spread distance, with the adjustment of CSS Backgrounds 3 §7.2 for radii smaller than
    /// the spread (so a small radius does not turn into a large round corner); a negative spread shrinks it down to 0.
    /// </summary>
    private static float Spread(float radius, float spread)
    {
        if (spread <= 0)
        {
            return Math.Max(0, radius + spread);
        }

        if (radius >= spread)
        {
            return radius + spread;
        }

        var ratio = radius / spread - 1;
        return radius + spread * (1 + ratio * ratio * ratio);
    }
}
