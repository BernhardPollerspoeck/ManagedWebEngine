using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// Rasterizes display lists with Skia on the CPU. Typefaces and images are created once per id and cached
/// for as long as the same <see cref="IPaintResources"/> is passed in. Not thread-safe: one per engine thread.
/// </summary>
public sealed class SkiaPaintBackend : IPaintBackend, IDisposable
{
    private readonly Dictionary<FontFaceId, SKTypeface?> _typefaces = [];
    // Keyed by id and checked against the bitmap: a canvas's id gets a new bitmap whenever its script drew (#1200).
    private readonly Dictionary<ImageId, (Bitmap Bitmap, SKImage Image)> _images = [];
    private IPaintResources? _cachedFor;

    public IRenderSurface CreateSurface(PixelSize size) => new SkiaRenderSurface(size);

    public IPdfDocument CreatePdf(Stream output) => new SkiaPdfDocument(output);

    public void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(devicePixelRatio);
        if (surface is not SkiaRenderSurface skiaSurface)
        {
            throw new ArgumentException($"The surface must come from {nameof(SkiaPaintBackend)}.{nameof(CreateSurface)}.", nameof(surface));
        }

        if (!ReferenceEquals(_cachedFor, resources))
        {
            ClearCaches();
            _cachedFor = resources;
        }

        var canvas = skiaSurface.Canvas;
        var baseCount = canvas.Save();
        try
        {
            if (!skiaSurface.IsDocumentPage)
            {
                canvas.Clear(SKColors.Transparent);
            }

            canvas.Scale(devicePixelRatio);
            // One entry per open push; a mask entry holds the mask drawn over its group when it is popped.
            var open = new Stack<PushMask?>();
            foreach (var item in list.Items)
            {
                switch (item)
                {
                    case PushClip clip:
                        canvas.Save();
                        if (IsZero(clip.Radii))
                        {
                            canvas.ClipRect(ToSk(clip.Rect), SKClipOperation.Intersect, true);
                        }
                        else
                        {
                            using var rounded = ToRoundRect(clip.Rect, clip.Radii);
                            canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
                        }

                        open.Push(null);
                        break;
                    case PushPathClip pathClip:
                        canvas.Save();
                        using (var path = MaskPainter.ToSkPath(pathClip.Path))
                        {
                            canvas.ClipPath(path, SKClipOperation.Intersect, true);
                        }

                        open.Push(null);
                        break;
                    case PushMask mask:
                        canvas.SaveLayer();
                        open.Push(mask);
                        break;
                    case PushGlyphClip glyphClip:
                        canvas.Save();
                        using (var path = GlyphPath(glyphClip, resources))
                        {
                            canvas.ClipPath(path, SKClipOperation.Intersect, true);
                        }

                        open.Push(null);
                        break;
                    case PushOpacity opacity:
                        using (var layerPaint = new SKPaint { Color = new SKColor(0, 0, 0, ToByte(opacity.Opacity)) })
                        {
                            canvas.SaveLayer(layerPaint);
                        }

                        open.Push(null);
                        break;
                    case PushFilter filter:
                        using (var imageFilter = EffectPainter.Filter(filter.Filters, SKShaderTileMode.Decal))
                        using (var layerPaint = new SKPaint { ImageFilter = imageFilter })
                        {
                            canvas.SaveLayer(layerPaint);
                        }

                        open.Push(null);
                        break;
                    case PushBlend blend:
                        using (var layerPaint = new SKPaint { BlendMode = EffectPainter.Blend(blend.Mode) })
                        {
                            canvas.SaveLayer(layerPaint);
                        }

                        open.Push(null);
                        break;
                    case DrawBackdrop backdrop:
                        EffectPainter.DrawBackdrop(canvas, backdrop);
                        break;
                    case PushTransform transform:
                        canvas.Save();
                        var m = transform.Matrix;
                        var matrix = new SKMatrix(m.A, m.C, m.E, m.B, m.D, m.F, 0, 0, 1);
                        canvas.Concat(in matrix);
                        open.Push(null);
                        break;
                    case PushTransform3D transform3D:
                        // Flattened to the projective 3x3 matrix: the z row and column dropped (x, y and w stay).
                        canvas.Save();
                        var p = transform3D.Matrix;
                        var projective = new SKMatrix(p.M11, p.M21, p.M41, p.M12, p.M22, p.M42, p.M14, p.M24, p.M44);
                        canvas.Concat(in projective);
                        open.Push(null);
                        break;
                    case PopClip or PopOpacity or PopTransform or PopFilter or PopBlend or PopMask:
                        // A display list is always renderable: a pop without a push is ignored.
                        if (open.TryPop(out var popped))
                        {
                            if (popped is not null)
                            {
                                MaskPainter.Apply(canvas, popped, layer => Draw(canvas, layer, resources));
                            }

                            canvas.Restore();
                        }

                        break;
                    default:
                        Draw(canvas, item, resources);
                        break;
                }
            }
        }
        finally
        {
            canvas.RestoreToCount(baseCount);
            canvas.Flush();
        }
    }

    public void Dispose() => ClearCaches();

    private void Draw(SKCanvas canvas, DisplayItem item, IPaintResources resources)
    {
        switch (item)
        {
            case FillRect fill:
                using (var paint = Fill(fill.Color))
                {
                    canvas.DrawRect(ToSk(fill.Rect), paint);
                }

                break;
            case FillRoundedRect fill:
                using (var paint = Fill(fill.Color))
                using (var rounded = ToRoundRect(fill.Rect, fill.Radii))
                {
                    canvas.DrawRoundRect(rounded, paint);
                }

                break;
            case DrawBorder border:
                BorderPainter.Draw(canvas, border);
                break;
            case DrawGlyphs glyphs:
                DrawText(canvas, glyphs, resources);
                break;
            case DrawLine line:
                DecorationPainter.Draw(canvas, line);
                break;
            case DrawImage image:
                using (var paint = new SKPaint())
                {
                    // An empty Source means the whole image: the paint phase does not know the image's pixel size.
                    var skImage = GetImage(image.Image, resources);
                    var source = image.Source.Width > 0 && image.Source.Height > 0
                        ? ToSk(image.Source)
                        : SKRect.Create(skImage.Width, skImage.Height);
                    canvas.DrawImage(skImage, source, ToSk(image.Destination), Sampling(image.Sampling), paint);
                }

                break;
            case DrawImageTiled tiled:
                DrawTiled(canvas, tiled, resources);
                break;
            case DrawBoxShadow shadow:
                ShadowPainter.Draw(canvas, shadow);
                break;
            case DrawTextShadow shadow:
                DrawTextShadow(canvas, shadow, resources);
                break;
            case DrawLineShadow shadow:
                using (var blur = ShadowPainter.Blur(shadow.Blur))
                {
                    DecorationPainter.Draw(canvas, new DrawLine(shadow.From, shadow.To, shadow.Thickness, shadow.Color, shadow.Style), blur);
                }

                break;
            case DrawGradient gradient:
                GradientPainter.Draw(canvas, gradient);
                break;
        }
    }

    /// <summary>The outlines of the glyph runs; a face Skia cannot read adds nothing (the clip is then empty there).</summary>
    private SKPath GlyphPath(PushGlyphClip clip, IPaintResources resources)
    {
        var path = new SKPath();
        foreach (var run in clip.Runs)
        {
            if (GetTypeface(run.Font, resources) is not { } typeface)
            {
                continue;
            }

            using var font = new SKFont(typeface, run.SizePx);
            var count = Math.Min(run.GlyphIds.Length, run.Positions.Length);
            for (var i = 0; i < count; i++)
            {
                using var glyph = font.GetGlyphPath(run.GlyphIds[i]);
                if (glyph is null)
                {
                    continue;
                }

                path.AddPath(glyph, run.Origin.X + run.Positions[i].X, run.Origin.Y + run.Positions[i].Y);
            }
        }

        return path;
    }

    private void DrawText(SKCanvas canvas, DrawGlyphs glyphs, IPaintResources resources, SKMaskFilter? maskFilter = null)
    {
        var count = Math.Min(glyphs.GlyphIds.Length, glyphs.Positions.Length);
        if (count == 0 || GetTypeface(glyphs.Font, resources) is not { } typeface)
        {
            return;
        }

        // Synthetic styles as browsers draw them: emboldened outlines, and a skew of -1/4 (about 14 degrees, CSS Fonts 4 oblique).
        using var font = new SKFont(typeface, glyphs.SizePx)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Embolden = glyphs.Synthesis.HasFlag(FontSynthesis.Bold),
            SkewX = glyphs.Synthesis.HasFlag(FontSynthesis.Oblique) ? -0.25f : 0,
        };
        using var builder = new SKTextBlobBuilder();
        var run = builder.AllocatePositionedRun(font, count);
        var ids = run.Glyphs;
        var positions = run.Positions;
        for (var i = 0; i < count; i++)
        {
            ids[i] = glyphs.GlyphIds[i];
            positions[i] = new SKPoint(glyphs.Positions[i].X, glyphs.Positions[i].Y);
        }

        using var blob = builder.Build();
        if (blob is null)
        {
            return;
        }

        using var paint = Fill(glyphs.Color);
        paint.MaskFilter = maskFilter;
        canvas.DrawText(blob, glyphs.Origin.X, glyphs.Origin.Y, paint);
    }

    private void DrawTextShadow(SKCanvas canvas, DrawTextShadow shadow, IPaintResources resources)
    {
        using var blur = ShadowPainter.Blur(shadow.Blur);
        DrawText(canvas, new DrawGlyphs(shadow.Font, shadow.SizePx, shadow.Origin, shadow.GlyphIds, shadow.Positions, shadow.Color)
        {
            Synthesis = shadow.Synthesis,
        }, resources, blur);
    }

    private void DrawTiled(SKCanvas canvas, DrawImageTiled tiled, IPaintResources resources)
    {
        if (tiled.Tile.Width <= 0 || tiled.Tile.Height <= 0)
        {
            return;
        }

        var image = GetImage(tiled.Image, resources);
        var tileX = tiled.Repeat is TileRepeat.X or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        var tileY = tiled.Repeat is TileRepeat.Y or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        var matrix = SKMatrix.CreateScale(tiled.Tile.Width / image.Width, tiled.Tile.Height / image.Height)
            .PostConcat(SKMatrix.CreateTranslation(tiled.Tile.X, tiled.Tile.Y));
        using var shader = image.ToShader(tileX, tileY, Sampling(ImageSampling.Smooth), matrix);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawRect(ToSk(tiled.Area), paint);
    }

    private SKTypeface? GetTypeface(FontFaceId id, IPaintResources resources)
    {
        if (!_typefaces.TryGetValue(id, out var typeface))
        {
            var face = resources.GetFont(id);
            if (!face.Data.IsEmpty)
            {
                using var data = SKData.CreateCopy(face.Data.Span);
                typeface = SKTypeface.FromData(data, face.CollectionIndex);
            }

            // A face Skia cannot read draws nothing: a display list is always renderable.
            _typefaces.Add(id, typeface);
        }

        return typeface;
    }

    private SKImage GetImage(ImageId id, IPaintResources resources)
    {
        var bitmap = resources.GetImage(id);
        if (_images.TryGetValue(id, out var cached))
        {
            if (ReferenceEquals(cached.Bitmap, bitmap))
            {
                return cached.Image;
            }

            cached.Image.Dispose();
        }

        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var image = SKImage.FromPixelCopy(info, bitmap.Pixels.Span, bitmap.Stride);
        _images[id] = (bitmap, image);
        return image;
    }

    private void ClearCaches()
    {
        foreach (var typeface in _typefaces.Values)
        {
            typeface?.Dispose();
        }

        foreach (var (_, image) in _images.Values)
        {
            image.Dispose();
        }

        _typefaces.Clear();
        _images.Clear();
        _cachedFor = null;
    }

    internal static SKPaint Fill(Color color) => new() { Color = ToSk(color), IsAntialias = true, Style = SKPaintStyle.Fill };

    internal static SKColor ToSk(Color color) => new(color.R, color.G, color.B, color.A);

    internal static SKRect ToSk(Rect rect) => SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height);

    internal static bool IsZero(CornerRadii radii) =>
        IsZero(radii.TopLeft) && IsZero(radii.TopRight) && IsZero(radii.BottomRight) && IsZero(radii.BottomLeft);

    internal static SKRoundRect ToRoundRect(Rect rect, CornerRadii radii)
    {
        var rounded = new SKRoundRect();
        rounded.SetRectRadii(ToSk(rect),
        [
            new SKPoint(radii.TopLeft.Width, radii.TopLeft.Height),
            new SKPoint(radii.TopRight.Width, radii.TopRight.Height),
            new SKPoint(radii.BottomRight.Width, radii.BottomRight.Height),
            new SKPoint(radii.BottomLeft.Width, radii.BottomLeft.Height),
        ]);
        return rounded;
    }

    private static bool IsZero(Size size) => size.Width <= 0 || size.Height <= 0;

    private static byte ToByte(float opacity) => (byte)MathF.Round(Math.Clamp(opacity, 0, 1) * 255);

    private static SKSamplingOptions Sampling(ImageSampling sampling) => sampling == ImageSampling.Pixelated
        ? new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None)
        : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
}
