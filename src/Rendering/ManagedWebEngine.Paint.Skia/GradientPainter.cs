using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>Draws <see cref="DrawGradient"/> with Skia's gradient shaders; repeated tiles go through a picture shader.</summary>
internal static class GradientPainter
{
    // Extra stops between two stops of different alpha: Skia interpolates unpremultiplied, CSS premultiplied.
    private const int PremultipliedSteps = 16;

    public static void Draw(SKCanvas canvas, DrawGradient item)
    {
        var tile = item.Tile;
        if (tile.Width <= 0 || tile.Height <= 0 || item.Gradient.Stops.Count == 0)
        {
            return;
        }

        using var shader = CreateShader(item.Gradient);
        if (shader is null)
        {
            return;
        }

        using var paint = new SKPaint { IsAntialias = true };
        var tileRect = SKRect.Create(tile.Width, tile.Height);
        if (item.Repeat == TileRepeat.None)
        {
            // One tile: the gradient in the tile, clipped to the painting area.
            using var placed = shader.WithLocalMatrix(SKMatrix.CreateTranslation(tile.X, tile.Y));
            paint.Shader = placed;
            var area = SkiaPaintBackend.ToSk(item.Area);
            var target = SkiaPaintBackend.ToSk(tile);
            if (target.IntersectsWith(area))
            {
                target.Intersect(area);
                canvas.DrawRect(target, paint);
            }

            return;
        }

        using var recorder = new SKPictureRecorder();
        var recording = recorder.BeginRecording(tileRect);
        using (var tilePaint = new SKPaint { Shader = shader, IsAntialias = true })
        {
            recording.DrawRect(tileRect, tilePaint);
        }

        using var picture = recorder.EndRecording();
        var tileX = item.Repeat is TileRepeat.X or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        var tileY = item.Repeat is TileRepeat.Y or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        using var tiled = SKShader.CreatePicture(picture, tileX, tileY, SKFilterMode.Linear, SKMatrix.CreateTranslation(tile.X, tile.Y), tileRect);
        paint.Shader = tiled;
        canvas.DrawRect(SkiaPaintBackend.ToSk(item.Area), paint);
    }

    private static SKShader? CreateShader(GradientPaint gradient)
    {
        var (colors, offsets) = Premultiplied(gradient.Stops);
        var mode = gradient.Repeating ? SKShaderTileMode.Repeat : SKShaderTileMode.Clamp;
        var start = new SKPoint(gradient.Start.X, gradient.Start.Y);
        switch (gradient.Kind)
        {
            case GradientPaintKind.Linear:
                return SKShader.CreateLinearGradient(start, new SKPoint(gradient.End.X, gradient.End.Y), colors, offsets, mode);
            case GradientPaintKind.Radial:
                var rx = Math.Max(gradient.Radii.Width, 0.0001f);
                var ry = Math.Max(gradient.Radii.Height, 0.0001f);

                // A circle of radius rx, stretched vertically into the ellipse.
                var stretch = SKMatrix.CreateScale(1, ry / rx, start.X, start.Y);
                return SKShader.CreateTwoPointConicalGradient(start, rx * Math.Clamp(gradient.From, 0, 1), start, rx, colors, offsets, mode, stretch);
            default:
                // Skia's sweep starts at 3 o'clock, CSS at 12 o'clock; both turn clockwise on a y-down canvas.
                var span = Math.Max(gradient.To - gradient.From, 0.0001f);
                var rotate = SKMatrix.CreateRotationDegrees(gradient.From - 90, start.X, start.Y);
                return SKShader.CreateSweepGradient(start, colors, offsets, mode, 0, span, rotate);
        }
    }

    /// <summary>The stops for Skia, with extra stops where the alpha changes so that the interpolation is premultiplied.</summary>
    private static (SKColor[] Colors, float[] Offsets) Premultiplied(IReadOnlyList<GradientColorStop> stops)
    {
        var colors = new List<SKColor>();
        var offsets = new List<float>();
        for (var i = 0; i < stops.Count; i++)
        {
            var stop = stops[i];
            if (i > 0)
            {
                var previous = stops[i - 1];
                if (previous.Color.A != stop.Color.A && stop.Offset > previous.Offset)
                {
                    for (var step = 1; step < PremultipliedSteps; step++)
                    {
                        var t = (float)step / PremultipliedSteps;
                        colors.Add(SkiaPaintBackend.ToSk(Mix(previous.Color, stop.Color, t)));
                        offsets.Add(previous.Offset + (stop.Offset - previous.Offset) * t);
                    }
                }
            }

            colors.Add(SkiaPaintBackend.ToSk(stop.Color));
            offsets.Add(stop.Offset);
        }

        if (colors.Count == 1)
        {
            colors.Add(colors[0]);
            offsets.Add(1);
        }

        return ([.. colors], [.. offsets]);
    }

    private static Color Mix(Color from, Color to, float t)
    {
        var a0 = from.A / 255f;
        var a1 = to.A / 255f;
        var a = a0 + (a1 - a0) * t;
        if (a <= 0)
        {
            return new Color(0, 0, 0, 0);
        }

        byte Channel(byte c0, byte c1) => (byte)MathF.Round(Math.Clamp((c0 * a0 + (c1 * a1 - c0 * a0) * t) / a, 0, 255));
        return new Color(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B), (byte)MathF.Round(a * 255));
    }
}
