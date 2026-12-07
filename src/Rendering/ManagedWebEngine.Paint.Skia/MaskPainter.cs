using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>clip-path outlines and mask layers (CSS Masking 1) on Skia.</summary>
internal static class MaskPainter
{
    public static SKPath ToSkPath(PaintPath path)
    {
        var sk = new SKPath { FillType = path.FillRule == PaintFillRule.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding };
        foreach (var command in path.Commands)
        {
            switch (command)
            {
                case PathMoveTo move:
                    sk.MoveTo(move.To.X, move.To.Y);
                    break;
                case PathLineTo line:
                    sk.LineTo(line.To.X, line.To.Y);
                    break;
                case PathQuadTo quad:
                    sk.QuadTo(quad.Control.X, quad.Control.Y, quad.To.X, quad.To.Y);
                    break;
                case PathCubicTo cubic:
                    sk.CubicTo(cubic.Control1.X, cubic.Control1.Y, cubic.Control2.X, cubic.Control2.Y, cubic.To.X, cubic.To.Y);
                    break;
                case PathArcTo arc:
                    sk.ArcTo(arc.Radii.Width, arc.Radii.Height, arc.Rotation, arc.LargeArc ? SKPathArcSize.Large : SKPathArcSize.Small,
                        arc.Sweep ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise, arc.To.X, arc.To.Y);
                    break;
                case PathClose:
                    sk.Close();
                    break;
            }
        }

        return sk;
    }

    /// <summary>
    /// Multiplies the open group (the layer saved for <paramref name="mask"/>) by the mask: the mask layers are drawn into a
    /// layer that is composited onto the group with DstIn, so only the mask's alpha is kept of it. The caller restores the group.
    /// <paramref name="bounds"/> are the bounds of the group's layer (null for none): the mask's layers need no more.
    /// </summary>
    public static void Apply(SKCanvas canvas, PushMask mask, SKRect? bounds, Action<DisplayItem> draw)
    {
        using (var dstIn = new SKPaint { BlendMode = SKBlendMode.DstIn })
        {
            SaveLayer(canvas, bounds, dstIn);
        }

        for (var i = mask.Layers.Count - 1; i >= 0; i--)
        {
            var layer = mask.Layers[i];
            using var paint = new SKPaint
            {
                // The bottom layer is drawn onto nothing: its operator does not matter.
                BlendMode = i == mask.Layers.Count - 1 ? SKBlendMode.SrcOver : BlendMode(layer.Composite),
                ColorFilter = layer.Mode == MaskLayerMode.Luminance ? SKColorFilter.CreateLumaColor() : null,
            };
            SaveLayer(canvas, bounds, paint);
            if (layer.Image is not null)
            {
                draw(layer.Image);
            }

            canvas.Restore();
        }

        canvas.Restore();
    }

    private static void SaveLayer(SKCanvas canvas, SKRect? bounds, SKPaint paint)
    {
        if (bounds is { } rect)
        {
            canvas.SaveLayer(rect, paint);
        }
        else
        {
            canvas.SaveLayer(paint);
        }
    }

    private static SKBlendMode BlendMode(MaskCompositeMode composite) => composite switch
    {
        MaskCompositeMode.Subtract => SKBlendMode.SrcOut,
        MaskCompositeMode.Intersect => SKBlendMode.SrcIn,
        MaskCompositeMode.Exclude => SKBlendMode.Xor,
        _ => SKBlendMode.SrcOver,
    };
}
