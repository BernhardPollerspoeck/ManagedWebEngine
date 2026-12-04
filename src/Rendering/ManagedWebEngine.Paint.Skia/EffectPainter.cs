using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// The filters and blend modes of the display list (#1238): filter operations as a chain of Skia image filters (the
/// colour functions as colour matrices on unpremultiplied colour, Filter Effects 1, §13), blend modes as Skia's, and the
/// backdrop of backdrop-filter as a save layer that starts with the filtered content below it.
/// </summary>
internal static class EffectPainter
{
    /// <summary>
    /// The operations chained in order: each one's input is the result of the one before. <paramref name="edges"/> is how a
    /// blur reads beyond the group: transparent for filter (the blur fades out), the edge pixels for a backdrop.
    /// </summary>
    public static SKImageFilter? Filter(IReadOnlyList<FilterOperation> operations, SKShaderTileMode edges)
    {
        SKImageFilter? filter = null;
        foreach (var operation in operations)
        {
            var input = filter;
            filter = operation.Kind switch
            {
                FilterOperationKind.Blur when operation.Amount > 0 =>
                    SKImageFilter.CreateBlur(operation.Amount, operation.Amount, edges, input),
                FilterOperationKind.Blur => input,
                FilterOperationKind.DropShadow => SKImageFilter.CreateDropShadow(operation.Offset.X, operation.Offset.Y,
                    operation.Amount / 2, operation.Amount / 2, SkiaPaintBackend.ToSk(operation.Color), input),
                _ => ColorMatrix(operation) is { } matrix ? WithColorMatrix(matrix, input) : input,
            };
            if (!ReferenceEquals(filter, input))
            {
                input?.Dispose();
            }
        }

        return filter;
    }

    /// <summary>Draws the filtered backdrop into the rounded rectangle of <paramref name="backdrop"/>.</summary>
    public static void DrawBackdrop(SKCanvas canvas, DrawBackdrop backdrop)
    {
        using var filter = Filter(backdrop.Filters, SKShaderTileMode.Clamp);
        if (filter is null || backdrop.Rect.Width <= 0 || backdrop.Rect.Height <= 0)
        {
            return;
        }

        var count = canvas.Save();
        if (SkiaPaintBackend.IsZero(backdrop.Radii))
        {
            canvas.ClipRect(SkiaPaintBackend.ToSk(backdrop.Rect), SKClipOperation.Intersect, true);
        }
        else
        {
            using var rounded = SkiaPaintBackend.ToRoundRect(backdrop.Rect, backdrop.Radii);
            canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
        }

        // The new layer starts with the filtered content of the layer below it; restoring draws it back, clipped.
        canvas.SaveLayer(new SKCanvasSaveLayerRec { Bounds = SkiaPaintBackend.ToSk(backdrop.Rect), Backdrop = filter });
        canvas.RestoreToCount(count);
    }

    public static SKBlendMode Blend(PaintBlendMode mode) => mode switch
    {
        PaintBlendMode.Multiply => SKBlendMode.Multiply,
        PaintBlendMode.Screen => SKBlendMode.Screen,
        PaintBlendMode.Overlay => SKBlendMode.Overlay,
        PaintBlendMode.Darken => SKBlendMode.Darken,
        PaintBlendMode.Lighten => SKBlendMode.Lighten,
        PaintBlendMode.ColorDodge => SKBlendMode.ColorDodge,
        PaintBlendMode.ColorBurn => SKBlendMode.ColorBurn,
        PaintBlendMode.HardLight => SKBlendMode.HardLight,
        PaintBlendMode.SoftLight => SKBlendMode.SoftLight,
        PaintBlendMode.Difference => SKBlendMode.Difference,
        PaintBlendMode.Exclusion => SKBlendMode.Exclusion,
        PaintBlendMode.Hue => SKBlendMode.Hue,
        PaintBlendMode.Saturation => SKBlendMode.Saturation,
        PaintBlendMode.Color => SKBlendMode.Color,
        PaintBlendMode.Luminosity => SKBlendMode.Luminosity,
        _ => SKBlendMode.SrcOver,
    };

    private static SKImageFilter WithColorMatrix(float[] matrix, SKImageFilter? input)
    {
        using var colorFilter = SKColorFilter.CreateColorMatrix(matrix);
        return SKImageFilter.CreateColorFilter(colorFilter, input);
    }

    // The 4x5 matrices (rows R, G, B, A; the fifth column adds in 0..1) of the colour functions; null for no change.
    private static float[]? ColorMatrix(FilterOperation operation)
    {
        var a = operation.Amount;
        switch (operation.Kind)
        {
            case FilterOperationKind.Brightness:
                return Linear(a, 0);
            case FilterOperationKind.Contrast:
                return Linear(a, 0.5f - 0.5f * a);
            case FilterOperationKind.Invert:
                return Linear(1 - 2 * a, a);
            case FilterOperationKind.Opacity:
                return
                [
                    1, 0, 0, 0, 0,
                    0, 1, 0, 0, 0,
                    0, 0, 1, 0, 0,
                    0, 0, 0, a, 0,
                ];
            case FilterOperationKind.Grayscale:
            {
                var g = 1 - a;
                return Rgb(
                    0.2126f + 0.7874f * g, 0.7152f - 0.7152f * g, 0.0722f - 0.0722f * g,
                    0.2126f - 0.2126f * g, 0.7152f + 0.2848f * g, 0.0722f - 0.0722f * g,
                    0.2126f - 0.2126f * g, 0.7152f - 0.7152f * g, 0.0722f + 0.9278f * g);
            }
            case FilterOperationKind.Sepia:
            {
                var g = 1 - a;
                return Rgb(
                    0.393f + 0.607f * g, 0.769f - 0.769f * g, 0.189f - 0.189f * g,
                    0.349f - 0.349f * g, 0.686f + 0.314f * g, 0.168f - 0.168f * g,
                    0.272f - 0.272f * g, 0.534f - 0.534f * g, 0.131f + 0.869f * g);
            }
            case FilterOperationKind.Saturate:
                return Rgb(
                    0.213f + 0.787f * a, 0.715f - 0.715f * a, 0.072f - 0.072f * a,
                    0.213f - 0.213f * a, 0.715f + 0.285f * a, 0.072f - 0.072f * a,
                    0.213f - 0.213f * a, 0.715f - 0.715f * a, 0.072f + 0.928f * a);
            case FilterOperationKind.HueRotate:
            {
                var radians = a * MathF.PI / 180;
                var cos = MathF.Cos(radians);
                var sin = MathF.Sin(radians);
                return Rgb(
                    0.213f + cos * 0.787f - sin * 0.213f, 0.715f - cos * 0.715f - sin * 0.715f, 0.072f - cos * 0.072f + sin * 0.928f,
                    0.213f - cos * 0.213f + sin * 0.143f, 0.715f + cos * 0.285f + sin * 0.140f, 0.072f - cos * 0.072f - sin * 0.283f,
                    0.213f - cos * 0.213f - sin * 0.787f, 0.715f - cos * 0.715f + sin * 0.715f, 0.072f + cos * 0.928f + sin * 0.072f);
            }
            default:
                return null;
        }
    }

    private static float[] Linear(float slope, float intercept) =>
    [
        slope, 0, 0, 0, intercept,
        0, slope, 0, 0, intercept,
        0, 0, slope, 0, intercept,
        0, 0, 0, 1, 0,
    ];

    private static float[] Rgb(float r0, float r1, float r2, float g0, float g1, float g2, float b0, float b1, float b2) =>
    [
        r0, r1, r2, 0, 0,
        g0, g1, g2, 0, 0,
        b0, b1, b2, 0, 0,
        0, 0, 0, 1, 0,
    ];
}
