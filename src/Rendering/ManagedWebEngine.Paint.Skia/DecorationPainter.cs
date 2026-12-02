using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>Draws <see cref="DrawLine"/> (text decorations) in its five line styles.</summary>
internal static class DecorationPainter
{
    public static void Draw(SKCanvas canvas, DrawLine line, SKMaskFilter? maskFilter = null)
    {
        var thickness = Math.Max(line.Thickness, 0.5f);
        var from = new SKPoint(line.From.X, line.From.Y);
        var to = new SKPoint(line.To.X, line.To.Y);
        var length = SKPoint.Distance(from, to);
        if (length <= 0 || line.Color.A == 0)
        {
            return;
        }

        using var paint = new SKPaint
        {
            Color = SkiaPaintBackend.ToSk(line.Color),
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = thickness,
            MaskFilter = maskFilter,
        };

        var along = new SKPoint((to.X - from.X) / length, (to.Y - from.Y) / length);
        var normal = new SKPoint(-along.Y, along.X);
        switch (line.Style)
        {
            case LineStyle.Double:
                var shift = new SKPoint(normal.X * thickness, normal.Y * thickness);
                canvas.DrawLine(from - shift, to - shift, paint);
                canvas.DrawLine(from + shift, to + shift, paint);
                break;
            case LineStyle.Dotted:
                using (var dots = SKPathEffect.CreateDash([0, 2 * thickness], 0))
                {
                    paint.StrokeCap = SKStrokeCap.Round;
                    paint.PathEffect = dots;
                    canvas.DrawLine(from, to, paint);
                }

                break;
            case LineStyle.Dashed:
                using (var dashes = SKPathEffect.CreateDash([3 * thickness, 2 * thickness], 0))
                {
                    paint.PathEffect = dashes;
                    canvas.DrawLine(from, to, paint);
                }

                break;
            case LineStyle.Wavy:
                using (var wave = Wave(from, along, normal, length, thickness))
                {
                    canvas.DrawPath(wave, paint);
                }

                break;
            default:
                canvas.DrawLine(from, to, paint);
                break;
        }
    }

    private static SKPath Wave(SKPoint from, SKPoint along, SKPoint normal, float length, float thickness)
    {
        var halfWave = 2 * thickness;
        var amplitude = 1.5f * thickness;
        var path = new SKPath();
        path.MoveTo(from);
        var sign = 1;
        for (var d = 0f; d < length; d += halfWave, sign = -sign)
        {
            var end = Math.Min(d + halfWave, length);
            var mid = (d + end) / 2;
            path.QuadTo(Point(from, along, normal, mid, 2 * amplitude * sign), Point(from, along, normal, end, 0));
        }

        return path;
    }

    private static SKPoint Point(SKPoint from, SKPoint along, SKPoint normal, float distance, float offset) =>
        new(from.X + along.X * distance + normal.X * offset, from.Y + along.Y * distance + normal.Y * offset);
}
