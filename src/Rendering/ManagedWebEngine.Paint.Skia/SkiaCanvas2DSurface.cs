using System.Runtime.InteropServices;
using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// The bitmap of one canvas on Skia (<see cref="SkiaCanvas2DBackend"/>). Every call sets the call's transform on the Skia
/// canvas; the clip lives in the Skia canvas's save stack. Composite operations other than source-over draw into a layer
/// that is then composited with the operation over the whole clip, so the unbounded operators (copy, source-in, ...) clear
/// what the shape does not cover, as the canvas specification says. Shadows are Skia drop shadows under the drawing.
/// </summary>
public sealed class SkiaCanvas2DSurface : ICanvas2DSurface
{
    private readonly IFontSystem _fonts;
    private readonly ITextShaper _shaper;
    private readonly Dictionary<FontFaceId, SKTypeface?> _typefaces = [];
    private SKBitmap? _bitmap;
    private SKCanvas? _canvas;
    private int _saved;

    internal SkiaCanvas2DSurface(int width, int height, IFontSystem fonts, ITextShaper shaper)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        _fonts = fonts;
        _shaper = shaper;
        Width = width;
        Height = height;
        if (width > 0 && height > 0)
        {
            _bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            _bitmap.Erase(SKColors.Transparent);
            _canvas = new SKCanvas(_bitmap);
        }
    }

    public int Width { get; }

    public int Height { get; }

    public void Save()
    {
        _canvas?.Save();
        _saved++;
    }

    public void Restore()
    {
        if (_saved == 0)
        {
            return;
        }

        _canvas?.Restore();
        _saved--;
    }

    public void Reset()
    {
        if (_canvas is null)
        {
            _saved = 0;
            return;
        }

        _canvas.RestoreToCount(1);
        _canvas.ResetMatrix();
        _canvas.Clear(SKColors.Transparent);
        _saved = 0;
    }

    public void Fill(CanvasPath path, CanvasFillRule rule, CanvasDrawState state)
    {
        if (_canvas is null)
        {
            return;
        }

        using var skPath = ToSkPath(path);
        skPath.FillType = ToSk(rule);
        Draw(state, SKPaintStyle.Fill, (canvas, paint) => canvas.DrawPath(skPath, paint));
    }

    public void Stroke(CanvasPath path, CanvasDrawState state)
    {
        if (_canvas is null)
        {
            return;
        }

        using var skPath = ToSkPath(path);
        Draw(state, SKPaintStyle.Stroke, (canvas, paint) => canvas.DrawPath(skPath, paint));
    }

    public void Clip(CanvasPath path, CanvasFillRule rule, Matrix2D transform)
    {
        if (_canvas is null)
        {
            return;
        }

        using var skPath = ToSkPath(path);
        skPath.FillType = ToSk(rule);
        _canvas.SetMatrix(ToSk(transform));
        _canvas.ClipPath(skPath, SKClipOperation.Intersect, antialias: true);
    }

    public void ClearRect(Rect rect, Matrix2D transform)
    {
        if (_canvas is null)
        {
            return;
        }

        _canvas.SetMatrix(ToSk(transform));
        using var paint = new SKPaint { BlendMode = SKBlendMode.Clear, IsAntialias = true };
        _canvas.DrawRect(SkiaPaintBackend.ToSk(rect), paint);
    }

    public void DrawText(string text, float x, float y, float? maxWidth, bool stroke, CanvasDrawState state)
    {
        if (_canvas is null || text.Length == 0)
        {
            return;
        }

        var layout = LayOutText(text, state);
        if (layout.Width <= 0 && layout.Runs.Count == 0)
        {
            return;
        }

        // maxWidth squeezes the text horizontally around the alignment point (HTML, text preparation algorithm).
        var squeeze = maxWidth is { } max && layout.Width > max ? Math.Max(0, max) / layout.Width : 1;
        if (squeeze == 0)
        {
            return;
        }

        var placement = Matrix2D.Then(new Matrix2D(squeeze, 0, 0, 1, 0, 0), Matrix2D.Translation(x, y));
        var drawState = state with { Transform = Matrix2D.Then(placement, state.Transform) };
        var originX = AlignOffset(state, layout.Width);
        var originY = layout.BaselineShift;
        var blobs = new List<SKTextBlob>();
        try
        {
            var pen = originX;
            foreach (var run in layout.Runs)
            {
                if (BuildBlob(run, pen) is { } blob)
                {
                    blobs.Add(blob);
                }

                pen += run.Width;
            }

            Draw(drawState, stroke ? SKPaintStyle.Stroke : SKPaintStyle.Fill, (canvas, paint) =>
            {
                foreach (var blob in blobs)
                {
                    canvas.DrawText(blob, 0, originY, paint);
                }
            });
        }
        finally
        {
            foreach (var blob in blobs)
            {
                blob.Dispose();
            }
        }
    }

    public CanvasTextMetrics MeasureText(string text, CanvasDrawState state)
    {
        var layout = LayOutText(text, state);
        var shift = -layout.BaselineShift;
        var align = AlignOffset(state, layout.Width);

        // The ink of the glyphs, relative to the alphabetic baseline (y down).
        float top = 0, bottom = 0, left = float.MaxValue, right = float.MinValue;
        var pen = 0f;
        foreach (var run in layout.Runs)
        {
            if (Font(run) is { } font)
            {
                using (font)
                {
                    var widths = new float[run.GlyphIds.Length];
                    var bounds = new SKRect[run.GlyphIds.Length];
                    font.GetGlyphWidths(run.GlyphIds, widths, bounds);
                    var glyphPen = pen;
                    for (var i = 0; i < run.GlyphIds.Length; i++)
                    {
                        var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                        var b = bounds[i];
                        if (!b.IsEmpty)
                        {
                            top = Math.Min(top, b.Top + offset.Y);
                            bottom = Math.Max(bottom, b.Bottom + offset.Y);
                            left = Math.Min(left, glyphPen + offset.X + b.Left);
                            right = Math.Max(right, glyphPen + offset.X + b.Right);
                        }

                        glyphPen += i < run.Advances.Length ? run.Advances[i] : 0;
                    }
                }
            }

            pen += run.Width;
        }

        if (left > right)
        {
            left = 0;
            right = 0;
        }

        var metrics = layout.Metrics;
        var emAscent = metrics.Ascent + metrics.Descent > 0 ? layout.SizePx * metrics.Ascent / (metrics.Ascent + metrics.Descent) : layout.SizePx;
        return new CanvasTextMetrics(
            layout.Width,
            -(align + left),
            align + right,
            metrics.Ascent - shift,
            metrics.Descent + shift,
            -top - shift,
            bottom + shift,
            emAscent - shift,
            layout.SizePx - emAscent + shift,
            metrics.Ascent * 0.8f - shift,
            -shift,
            -metrics.Descent - shift);
    }

    public void DrawImage(Bitmap image, Rect source, Rect destination, CanvasDrawState state)
    {
        if (_canvas is null || image.Width == 0 || image.Height == 0)
        {
            return;
        }

        using var skImage = ToSkImage(image);
        var sampling = state.ImageSmoothing ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None) : new SKSamplingOptions(SKFilterMode.Nearest);
        var src = SkiaPaintBackend.ToSk(source);
        var dst = SkiaPaintBackend.ToSk(destination);
        Draw(state with { Style = new CanvasColor(new Color(0, 0, 0, 255)) }, SKPaintStyle.Fill,
            (canvas, paint) => canvas.DrawImage(skImage, src, dst, sampling, paint));
    }

    public unsafe byte[] GetImageData(int x, int y, int width, int height)
    {
        var result = new byte[checked(width * height * 4)];
        if (_bitmap is null)
        {
            return result;
        }

        var left = Math.Max(x, 0);
        var top = Math.Max(y, 0);
        var right = Math.Min(x + width, Width);
        var bottom = Math.Min(y + height, Height);
        if (right <= left || bottom <= top)
        {
            return result;
        }

        using var pixmap = _bitmap.PeekPixels();
        var info = new SKImageInfo(right - left, bottom - top, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        fixed (byte* pixels = result)
        {
            var start = pixels + ((top - y) * width + (left - x)) * 4;
            pixmap.ReadPixels(info, (IntPtr)start, width * 4, left, top);
        }

        return result;
    }

    public unsafe void PutImageData(ReadOnlySpan<byte> rgba, int width, int height, int dx, int dy, PixelRect dirty)
    {
        if (_bitmap is null || width <= 0 || height <= 0)
        {
            return;
        }

        // The dirty rectangle within the image data, then within the bitmap.
        var left = Math.Max(dirty.X, 0);
        var top = Math.Max(dirty.Y, 0);
        var right = Math.Min(dirty.X + dirty.Width, width);
        var bottom = Math.Min(dirty.Y + dirty.Height, height);
        left = Math.Max(left, -dx);
        top = Math.Max(top, -dy);
        right = Math.Min(right, Width - dx);
        bottom = Math.Min(bottom, Height - dy);
        if (right <= left || bottom <= top)
        {
            return;
        }

        var sourceInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var targetInfo = new SKImageInfo(right - left, bottom - top, SKColorType.Bgra8888, SKAlphaType.Premul);
        fixed (byte* source = rgba)
        {
            using var pixmap = new SKPixmap(sourceInfo, (IntPtr)source, width * 4);
            var target = (byte*)_bitmap.GetPixels() + (dy + top) * _bitmap.RowBytes + (dx + left) * 4;
            pixmap.ReadPixels(targetInfo, (IntPtr)target, _bitmap.RowBytes, left, top);
        }

        _bitmap.NotifyPixelsChanged();
    }

    public Bitmap Snapshot()
    {
        if (_bitmap is null)
        {
            return new Bitmap(0, 0, 0, []);
        }

        return new Bitmap(Width, Height, _bitmap.RowBytes, _bitmap.GetPixelSpan().ToArray());
    }

    public byte[] EncodePng()
    {
        if (_bitmap is null)
        {
            return [];
        }

        using var data = _bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public bool IsPointInPath(CanvasPath path, float x, float y, CanvasFillRule rule, Matrix2D transform)
    {
        using var skPath = ToSkPath(path);
        skPath.FillType = ToSk(rule);
        skPath.Transform(ToSk(transform));
        return skPath.Contains(x, y);
    }

    public bool IsPointInStroke(CanvasPath path, float x, float y, CanvasDrawState state)
    {
        using var skPath = ToSkPath(path);
        using var paint = new SKPaint();
        ApplyLine(paint, state);
        using var outline = new SKPath();
        if (!paint.GetFillPath(skPath, outline))
        {
            return false;
        }

        outline.Transform(ToSk(state.Transform));
        return outline.Contains(x, y);
    }

    public void Dispose()
    {
        _canvas?.Dispose();
        _canvas = null;
        _bitmap?.Dispose();
        _bitmap = null;
        foreach (var typeface in _typefaces.Values)
        {
            typeface?.Dispose();
        }

        _typefaces.Clear();
    }

    // One drawing: the paint of the state, its shadow, and its composite operation through a layer.
    private void Draw(CanvasDrawState state, SKPaintStyle style, Action<SKCanvas, SKPaint> draw)
    {
        var canvas = _canvas!;
        using var paint = new SKPaint { IsAntialias = true, Style = style };
        if (style == SKPaintStyle.Stroke)
        {
            ApplyLine(paint, state);
        }

        using var shader = ApplyStyle(paint, state.Style, state.GlobalAlpha);
        using var shadow = Shadow(state);
        paint.ImageFilter = shadow;
        canvas.SetMatrix(ToSk(state.Transform));
        if (state.Composite == CanvasCompositeOperation.SourceOver)
        {
            draw(canvas, paint);
            return;
        }

        using var layer = new SKPaint { BlendMode = ToSk(state.Composite) };
        canvas.SaveLayer(layer);
        draw(canvas, paint);
        canvas.Restore();
    }

    private static void ApplyLine(SKPaint paint, CanvasDrawState state)
    {
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeWidth = state.LineWidth;
        paint.StrokeCap = state.LineCap switch
        {
            CanvasLineCap.Round => SKStrokeCap.Round,
            CanvasLineCap.Square => SKStrokeCap.Square,
            _ => SKStrokeCap.Butt,
        };
        paint.StrokeJoin = state.LineJoin switch
        {
            CanvasLineJoin.Round => SKStrokeJoin.Round,
            CanvasLineJoin.Bevel => SKStrokeJoin.Bevel,
            _ => SKStrokeJoin.Miter,
        };
        paint.StrokeMiter = state.MiterLimit;
        if (state.LineDash.Count > 0 && state.LineDash.Any(length => length > 0))
        {
            paint.PathEffect = SKPathEffect.CreateDash([.. state.LineDash], state.LineDashOffset);
        }
    }

    // The colour or shader of the style, with globalAlpha; returns the shader to dispose.
    private static SKShader? ApplyStyle(SKPaint paint, CanvasStyle style, float globalAlpha)
    {
        var alpha = Math.Clamp(globalAlpha, 0, 1);
        if (style is CanvasColor { Color: var color })
        {
            paint.Color = new SKColor(color.R, color.G, color.B, (byte)MathF.Round(color.A * alpha));
            return null;
        }

        var shader = style switch
        {
            CanvasLinearGradient linear => Gradient(linear.Stops, (colors, offsets) => SKShader.CreateLinearGradient(
                new SKPoint(linear.X0, linear.Y0), new SKPoint(linear.X1, linear.Y1), colors, offsets, SKShaderTileMode.Clamp)),
            CanvasRadialGradient radial => Gradient(radial.Stops, (colors, offsets) => SKShader.CreateTwoPointConicalGradient(
                new SKPoint(radial.X0, radial.Y0), radial.R0, new SKPoint(radial.X1, radial.Y1), radial.R1, colors, offsets, SKShaderTileMode.Clamp)),
            CanvasConicGradient conic => Gradient(conic.Stops, (colors, offsets) => SKShader.CreateSweepGradient(
                new SKPoint(conic.X, conic.Y), colors, offsets, SKMatrix.CreateRotation(conic.StartAngle, conic.X, conic.Y))),
            CanvasPattern pattern => Pattern(pattern),
            _ => null,
        };
        paint.Color = new SKColor(255, 255, 255, (byte)MathF.Round(255 * alpha));
        if (shader is null)
        {
            // A gradient without stops paints transparent black.
            paint.Color = SKColors.Transparent;
            return null;
        }

        paint.Shader = shader;
        return shader;
    }

    private static SKShader? Gradient(IReadOnlyList<GradientColorStop> stops, Func<SKColor[], float[], SKShader> create)
    {
        if (stops.Count == 0)
        {
            return null;
        }

        // addColorStop() may come in any order: stops are sorted by offset, equal offsets keep their order.
        var sorted = stops.OrderBy(stop => stop.Offset).ToArray();
        if (sorted.Length == 1)
        {
            sorted = [sorted[0] with { Offset = 0 }, sorted[0] with { Offset = 1 }];
        }

        return create(
            sorted.Select(stop => SkiaPaintBackend.ToSk(stop.Color)).ToArray(),
            sorted.Select(stop => Math.Clamp(stop.Offset, 0, 1)).ToArray());
    }

    private static SKShader? Pattern(CanvasPattern pattern)
    {
        if (pattern.Image.Width == 0 || pattern.Image.Height == 0)
        {
            return null;
        }

        using var image = ToSkImage(pattern.Image);
        var tileX = pattern.Repeat is TileRepeat.X or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        var tileY = pattern.Repeat is TileRepeat.Y or TileRepeat.Both ? SKShaderTileMode.Repeat : SKShaderTileMode.Decal;
        return image.ToShader(tileX, tileY, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None), ToSk(pattern.Transform));
    }

    // The shadow (HTML, §4.12.5.1.18): offsets and blur are in canvas pixels, not touched by the transform, so they are mapped
    // back through the transform's linear part, as Skia applies image filters in the drawing's local coordinates.
    private static SKImageFilter? Shadow(CanvasDrawState state)
    {
        if (state.ShadowColor.A == 0 || (state.ShadowBlur == 0 && state.ShadowOffsetX == 0 && state.ShadowOffsetY == 0))
        {
            return null;
        }

        var linear = state.Transform with { E = 0, F = 0 };
        if (!linear.TryInvert(out var inverse))
        {
            return null;
        }

        var offset = inverse.Map(new Point(state.ShadowOffsetX, state.ShadowOffsetY));
        var scale = MathF.Sqrt(MathF.Abs(linear.A * linear.D - linear.B * linear.C));
        var sigma = scale > 0 ? state.ShadowBlur / 2 / scale : 0;
        var color = state.ShadowColor;
        var alpha = (byte)MathF.Round(color.A * Math.Clamp(state.GlobalAlpha, 0, 1));
        return SKImageFilter.CreateDropShadow(offset.X, offset.Y, sigma, sigma, new SKColor(color.R, color.G, color.B, alpha));
    }

    private sealed record TextLayout(IReadOnlyList<GlyphRun> Runs, float Width, float SizePx, FontMetrics Metrics, float BaselineShift);

    private TextLayout LayOutText(string text, CanvasDrawState state)
    {
        var font = state.Font;
        var query = new FontQuery(font.Families, font.Weight, font.Slant);
        // Line breaks and tabs become spaces (HTML, text preparation algorithm).
        var prepared = text.Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ').Replace('\f', ' ');
        var shaped = _shaper.Shape(prepared, new ShapeOptions(query, font.SizePx, state.Direction));
        var metrics = _fonts.Match(query).GetMetrics(font.SizePx);

        // How far the text moves down so that the chosen baseline lands on y.
        var shift = state.TextBaseline switch
        {
            CanvasTextBaseline.Top => metrics.Ascent,
            CanvasTextBaseline.Hanging => metrics.Ascent * 0.8f,
            CanvasTextBaseline.Middle => (metrics.Ascent - metrics.Descent) / 2,
            CanvasTextBaseline.Ideographic or CanvasTextBaseline.Bottom => -metrics.Descent,
            _ => 0,
        };
        return new TextLayout(shaped.Runs, shaped.Width, font.SizePx, metrics, shift);
    }

    private static float AlignOffset(CanvasDrawState state, float width)
    {
        var rtl = state.Direction == TextDirection.Rtl;
        return state.TextAlign switch
        {
            CanvasTextAlign.Center => -width / 2,
            CanvasTextAlign.Right => -width,
            CanvasTextAlign.End when !rtl => -width,
            CanvasTextAlign.Start when rtl => -width,
            _ => 0,
        };
    }

    private SKFont? Font(GlyphRun run)
    {
        if (GetTypeface(run.Font) is not { } typeface)
        {
            return null;
        }

        return new SKFont(typeface, run.SizePx)
        {
            Subpixel = true,
            Edging = SKFontEdging.Antialias,
            Embolden = run.Synthesis.HasFlag(FontSynthesis.Bold),
            SkewX = run.Synthesis.HasFlag(FontSynthesis.Oblique) ? -0.25f : 0,
        };
    }

    private SKTextBlob? BuildBlob(GlyphRun run, float pen)
    {
        if (run.GlyphIds.Length == 0 || Font(run) is not { } font)
        {
            return null;
        }

        using (font)
        {
            using var builder = new SKTextBlobBuilder();
            var buffer = builder.AllocatePositionedRun(font, run.GlyphIds.Length);
            var ids = buffer.Glyphs;
            var positions = buffer.Positions;
            var x = pen;
            for (var i = 0; i < run.GlyphIds.Length; i++)
            {
                var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                ids[i] = run.GlyphIds[i];
                positions[i] = new SKPoint(x + offset.X, offset.Y);
                x += i < run.Advances.Length ? run.Advances[i] : 0;
            }

            return builder.Build();
        }
    }

    private SKTypeface? GetTypeface(FontFaceId id)
    {
        if (!_typefaces.TryGetValue(id, out var typeface))
        {
            var face = _fonts.Get(id);
            if (!face.Data.IsEmpty)
            {
                using var data = SKData.CreateCopy(face.Data.Span);
                typeface = SKTypeface.FromData(data, face.CollectionIndex);
            }

            _typefaces.Add(id, typeface);
        }

        return typeface;
    }

    private static unsafe SKImage ToSkImage(Bitmap bitmap)
    {
        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        fixed (byte* pixels = bitmap.Pixels.Span)
        {
            return SKImage.FromPixelCopy(info, (IntPtr)pixels, bitmap.Stride);
        }
    }

    internal static SKPath ToSkPath(CanvasPath path)
    {
        var result = new SKPath();
        AppendTo(result, path);
        return result;
    }

    private static void AppendTo(SKPath result, CanvasPath path)
    {
        foreach (var command in path.Commands)
        {
            switch (command)
            {
                case CanvasMoveTo move:
                    result.MoveTo(move.X, move.Y);
                    break;
                case CanvasLineTo line:
                    EnsureSubpath(result, line.X, line.Y);
                    result.LineTo(line.X, line.Y);
                    break;
                case CanvasQuadraticCurveTo quad:
                    EnsureSubpath(result, quad.Cx, quad.Cy);
                    result.QuadTo(quad.Cx, quad.Cy, quad.X, quad.Y);
                    break;
                case CanvasBezierCurveTo cubic:
                    EnsureSubpath(result, cubic.C1x, cubic.C1y);
                    result.CubicTo(cubic.C1x, cubic.C1y, cubic.C2x, cubic.C2y, cubic.X, cubic.Y);
                    break;
                case CanvasArcTo arcTo:
                    EnsureSubpath(result, arcTo.X1, arcTo.Y1);
                    result.ArcTo(arcTo.X1, arcTo.Y1, arcTo.X2, arcTo.Y2, arcTo.Radius);
                    break;
                case CanvasEllipse ellipse:
                    AppendEllipse(result, ellipse);
                    break;
                case CanvasRectangle rect:
                    result.AddRect(SKRect.Create(rect.X, rect.Y, rect.Width, rect.Height));
                    result.MoveTo(rect.X, rect.Y);
                    break;
                case CanvasRoundRectangle round:
                    using (var rr = SkiaPaintBackend.ToRoundRect(round.Rect, round.Radii))
                    {
                        result.AddRoundRect(rr);
                    }

                    result.MoveTo(round.Rect.X, round.Rect.Y);
                    break;
                case CanvasClosePath:
                    result.Close();
                    break;
                case CanvasAddPath add:
                    using (var other = ToSkPath(add.Path))
                    {
                        var matrix = ToSk(add.Transform);
                        result.AddPath(other, in matrix);
                    }

                    break;
            }
        }
    }

    private static void EnsureSubpath(SKPath path, float x, float y)
    {
        if (path.IsEmpty)
        {
            path.MoveTo(x, y);
        }
    }

    // arc() and ellipse() (HTML, §4.12.5.1.14): a line from the current point to the start of the arc, then the arc.
    private static void AppendEllipse(SKPath path, CanvasEllipse e)
    {
        const float Full = MathF.PI * 2;
        float sweep;
        if (!e.CounterClockwise && e.EndAngle - e.StartAngle >= Full)
        {
            sweep = Full;
        }
        else if (e.CounterClockwise && e.StartAngle - e.EndAngle >= Full)
        {
            sweep = -Full;
        }
        else
        {
            var delta = (e.EndAngle - e.StartAngle) % Full;
            if (e.CounterClockwise)
            {
                sweep = delta > 0 ? delta - Full : delta;
            }
            else
            {
                sweep = delta < 0 ? delta + Full : delta;
            }
        }

        var oval = new SKRect(-e.RadiusX, -e.RadiusY, e.RadiusX, e.RadiusY);
        var start = e.StartAngle * 180 / MathF.PI;
        var degrees = sweep * 180 / MathF.PI;
        using var arc = new SKPath();
        if (MathF.Abs(degrees) >= 359.99f)
        {
            // Skia draws nothing for a sweep of a whole turn: two halves.
            arc.ArcTo(oval, start, degrees / 2, true);
            arc.ArcTo(oval, start + degrees / 2, degrees / 2, false);
        }
        else
        {
            arc.ArcTo(oval, start, degrees, true);
        }

        var matrix = SKMatrix.Concat(SKMatrix.CreateTranslation(e.X, e.Y), SKMatrix.CreateRotation(e.Rotation));
        path.AddPath(arc, in matrix, path.IsEmpty ? SKPathAddMode.Append : SKPathAddMode.Extend);
    }

    private static SKMatrix ToSk(Matrix2D m) => new(m.A, m.C, m.E, m.B, m.D, m.F, 0, 0, 1);

    private static SKPathFillType ToSk(CanvasFillRule rule) => rule == CanvasFillRule.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;

    private static SKBlendMode ToSk(CanvasCompositeOperation operation) => operation switch
    {
        CanvasCompositeOperation.SourceIn => SKBlendMode.SrcIn,
        CanvasCompositeOperation.SourceOut => SKBlendMode.SrcOut,
        CanvasCompositeOperation.SourceAtop => SKBlendMode.SrcATop,
        CanvasCompositeOperation.DestinationOver => SKBlendMode.DstOver,
        CanvasCompositeOperation.DestinationIn => SKBlendMode.DstIn,
        CanvasCompositeOperation.DestinationOut => SKBlendMode.DstOut,
        CanvasCompositeOperation.DestinationAtop => SKBlendMode.DstATop,
        CanvasCompositeOperation.Lighter => SKBlendMode.Plus,
        CanvasCompositeOperation.Copy => SKBlendMode.Src,
        CanvasCompositeOperation.Xor => SKBlendMode.Xor,
        CanvasCompositeOperation.Multiply => SKBlendMode.Multiply,
        CanvasCompositeOperation.Screen => SKBlendMode.Screen,
        CanvasCompositeOperation.Overlay => SKBlendMode.Overlay,
        CanvasCompositeOperation.Darken => SKBlendMode.Darken,
        CanvasCompositeOperation.Lighten => SKBlendMode.Lighten,
        CanvasCompositeOperation.ColorDodge => SKBlendMode.ColorDodge,
        CanvasCompositeOperation.ColorBurn => SKBlendMode.ColorBurn,
        CanvasCompositeOperation.HardLight => SKBlendMode.HardLight,
        CanvasCompositeOperation.SoftLight => SKBlendMode.SoftLight,
        CanvasCompositeOperation.Difference => SKBlendMode.Difference,
        CanvasCompositeOperation.Exclusion => SKBlendMode.Exclusion,
        CanvasCompositeOperation.Hue => SKBlendMode.Hue,
        CanvasCompositeOperation.Saturation => SKBlendMode.Saturation,
        CanvasCompositeOperation.Color => SKBlendMode.Color,
        CanvasCompositeOperation.Luminosity => SKBlendMode.Luminosity,
        _ => SKBlendMode.SrcOver,
    };
}
