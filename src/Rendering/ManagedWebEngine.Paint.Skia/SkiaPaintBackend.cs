using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// Rasterizes display lists with Skia on the CPU. Typefaces and images are created once per id and cached
/// for as long as the same <see cref="IPaintResources"/> is passed in; an image keeps its Skia copy only while each render
/// draws it (#1466), so pixels the page's image cache dropped are not kept alive here. Not thread-safe: one per engine thread.
/// On a raster surface only what can reach the frame is drawn (#1344): items and whole groups whose bounds miss the
/// current clip are skipped, and the layers of opacity, filter, blend and mask groups are bounded to their content.
/// A PDF page draws every item as it is.
/// </summary>
public sealed class SkiaPaintBackend : IPaintBackend, IDisposable
{
    private readonly Dictionary<FontFaceId, SKTypeface?> _typefaces = [];
    private readonly DisplayListBounds _bounds;
    // Keyed by id and checked against the bitmap: a canvas's id gets a new bitmap whenever its script drew (#1200).
    private readonly Dictionary<ImageId, (Bitmap Bitmap, SKImage Image)> _images = [];
    // The images the current render drew; the others' copies are let go at its end.
    private readonly HashSet<ImageId> _drawnImages = [];
    private IPaintResources? _cachedFor;

    public SkiaPaintBackend() => _bounds = new DisplayListBounds(EmBox);

    /// <summary>Test hook: the items drawn by the last <see cref="Render"/>, groups' masks not counted.</summary>
    internal int ItemsDrawn { get; private set; }

    /// <summary>Test hook: the layers the last <see cref="Render"/> saved for groups and backdrops.</summary>
    internal int LayersSaved { get; private set; }

    /// <summary>Test hook: the images whose Skia copy is kept after the last <see cref="Render"/>.</summary>
    internal int ImagesKept => _images.Count;

    public IRenderSurface CreateSurface(PixelSize size) => new SkiaRenderSurface(size);

    public IPdfDocument CreatePdf(Stream output) => new SkiaPdfDocument(output);

    public IPdfDocument CreatePdf(Stream output, string title) => new SkiaPdfDocument(output, title);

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
            ItemsDrawn = 0;
            LayersSaved = 0;
            var items = list.Items;
            // A PDF page draws as before: everything, layers unbounded.
            var cull = !skiaSurface.IsDocumentPage;
            if (cull)
            {
                _bounds.Measure(items, canvas.TotalMatrix);
            }

            var clip = canvas.DeviceClipBounds;
            // One entry per open push; a mask entry holds the mask drawn over its group when it is popped.
            var open = new Stack<(PushMask? Mask, SKRect? Layer)>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (cull && DisplayListBounds.Misses(_bounds.Bounds(i), clip))
                {
                    // An item, or a whole group up to its pop, outside the clip: nothing of it reaches the frame.
                    i = _bounds.End(i);
                    continue;
                }

                switch (item)
                {
                    case PushClip pushClip:
                        canvas.Save();
                        if (IsZero(pushClip.Radii))
                        {
                            canvas.ClipRect(ToSk(pushClip.Rect), SKClipOperation.Intersect, true);
                        }
                        else
                        {
                            using var rounded = ToRoundRect(pushClip.Rect, pushClip.Radii);
                            canvas.ClipRoundRect(rounded, SKClipOperation.Intersect, true);
                        }

                        open.Push((null, null));
                        break;
                    case PushPathClip pathClip:
                        canvas.Save();
                        using (var path = MaskPainter.ToSkPath(pathClip.Path))
                        {
                            canvas.ClipPath(path, SKClipOperation.Intersect, true);
                        }

                        open.Push((null, null));
                        break;
                    case PushMask mask:
                        var maskLayer = cull ? LayerBounds(canvas, i) : null;
                        SaveLayer(canvas, maskLayer, null);
                        open.Push((mask, maskLayer));
                        break;
                    case PushGlyphClip glyphClip:
                        canvas.Save();
                        using (var path = GlyphPath(glyphClip, resources))
                        {
                            canvas.ClipPath(path, SKClipOperation.Intersect, true);
                        }

                        open.Push((null, null));
                        break;
                    case PushOpacity opacity:
                        using (var layerPaint = new SKPaint { Color = new SKColor(0, 0, 0, ToByte(opacity.Opacity)) })
                        {
                            SaveLayer(canvas, cull ? LayerBounds(canvas, i) : null, layerPaint);
                        }

                        open.Push((null, null));
                        break;
                    case PushFilter filter:
                        // The layer holds the group's content; Skia grows what it draws by the filter (blur, drop shadow).
                        using (var imageFilter = EffectPainter.Filter(filter.Filters, SKShaderTileMode.Decal))
                        using (var layerPaint = new SKPaint { ImageFilter = imageFilter })
                        {
                            SaveLayer(canvas, cull ? LayerBounds(canvas, i) : null, layerPaint);
                        }

                        open.Push((null, null));
                        break;
                    case PushBlend blend:
                        using (var layerPaint = new SKPaint { BlendMode = EffectPainter.Blend(blend.Mode) })
                        {
                            SaveLayer(canvas, cull ? LayerBounds(canvas, i) : null, layerPaint);
                        }

                        open.Push((null, null));
                        break;
                    case DrawBackdrop backdrop:
                        EffectPainter.DrawBackdrop(canvas, backdrop);
                        ItemsDrawn++;
                        LayersSaved++;
                        break;
                    case PushTransform transform:
                        canvas.Save();
                        var matrix = DisplayListBounds.ToSk(transform.Matrix);
                        canvas.Concat(in matrix);
                        open.Push((null, null));
                        break;
                    case PushTransform3D transform3D:
                        canvas.Save();
                        var projective = DisplayListBounds.ToSk(transform3D.Matrix);
                        canvas.Concat(in projective);
                        open.Push((null, null));
                        break;
                    case PopClip or PopOpacity or PopTransform or PopFilter or PopBlend or PopMask:
                        // A display list is always renderable: a pop without a push is ignored.
                        if (open.TryPop(out var popped))
                        {
                            if (popped.Mask is not null)
                            {
                                MaskPainter.Apply(canvas, popped.Mask, popped.Layer, layer => Draw(canvas, layer, resources));
                            }

                            canvas.Restore();
                        }

                        break;
                    default:
                        Draw(canvas, item, resources);
                        ItemsDrawn++;
                        break;
                }

                if (cull && (_bounds.End(i) != i || item is PopClip or PopOpacity or PopTransform or PopFilter or PopBlend or PopMask))
                {
                    // A push or pop changed the clip.
                    clip = canvas.DeviceClipBounds;
                }
            }
        }
        finally
        {
            canvas.RestoreToCount(baseCount);
            canvas.Flush();
            ReleaseUndrawnImages();
        }
    }

    // An image this render did not draw (off screen, removed, or dropped by the page's image cache) lets its bitmap and its
    // Skia copy go; drawn again, it is copied again.
    private void ReleaseUndrawnImages()
    {
        if (_images.Count > _drawnImages.Count)
        {
            foreach (var id in _images.Keys.Where(id => !_drawnImages.Contains(id)).ToList())
            {
                _images.Remove(id, out var gone);
                gone.Image.Dispose();
            }
        }

        _drawnImages.Clear();
    }

    public void Dispose() => ClearCaches();

    /// <summary>
    /// The local bounds of the layer of the group pushed at <paramref name="index"/>: its content's device bounds mapped back.
    /// Null (a layer of the whole clip) when the group holds a backdrop, which must read the pixels around it as before.
    /// </summary>
    private SKRect? LayerBounds(SKCanvas canvas, int index)
    {
        var content = _bounds.Content(index);
        if (_bounds.HasBackdrop(index) || DisplayListBounds.IsUnbounded(content) || !canvas.TotalMatrix.TryInvert(out var inverse))
        {
            return null;
        }

        return inverse.MapRect(content);
    }

    private void SaveLayer(SKCanvas canvas, SKRect? bounds, SKPaint? paint)
    {
        if (bounds is { } rect)
        {
            canvas.SaveLayer(rect, paint);
        }
        else if (paint is not null)
        {
            canvas.SaveLayer(paint);
        }
        else
        {
            canvas.SaveLayer();
        }

        LayersSaved++;
    }

    /// <summary>
    /// The extent of a face's glyphs around the pen in em (its bounding box from the font metrics: x min, top, x max,
    /// bottom), for the bounds of its glyphs; null for a face Skia cannot read.
    /// </summary>
    private SKRect? EmBox(FontFaceId id)
    {
        if (_cachedFor is null || GetTypeface(id, _cachedFor) is not { } typeface)
        {
            return null;
        }

        const float size = 100;
        using var font = new SKFont(typeface, size);
        font.GetFontMetrics(out var metrics);
        return new SKRect(metrics.XMin / size, metrics.Top / size, metrics.XMax / size, metrics.Bottom / size);
    }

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
        _drawnImages.Add(id);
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
        _bounds.Clear();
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
