using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.HarfBuzz;

namespace ManagedWebEngine.Contracts.Tests.Paint;

/// <summary>The contract of <see cref="ICanvas2DBackend"/> and <see cref="ICanvas2DSurface"/>, checked on read-back pixels (#1200).</summary>
public abstract class Canvas2DContract
{
    private static readonly HarfBuzzFontSystem Fonts = new(useSystemFonts: false);
    private static readonly CanvasDrawState Red = new() { Style = new CanvasColor(new Color(255, 0, 0, 255)) };
    private static readonly CanvasDrawState Blue = new() { Style = new CanvasColor(new Color(0, 0, 255, 255)) };

    protected abstract ICanvas2DBackend CreateBackend();

    private ICanvas2DSurface Create(int width, int height) => CreateBackend().CreateSurface(width, height, Fonts, new HarfBuzzTextShaper(Fonts));

    private static CanvasPath Path(params CanvasPathCommand[] commands) => new(commands);

    // One pixel as RGBA straight alpha.
    private static byte[] Rgba(ICanvas2DSurface surface, int x, int y) => surface.GetImageData(x, y, 1, 1);

    [Fact]
    public void A_new_surface_has_its_size_and_is_transparent_black()
    {
        using var surface = Create(30, 20);

        Assert.Equal(30, surface.Width);
        Assert.Equal(20, surface.Height);
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 15, 10));
    }

    [Fact]
    public void Fill_and_stroke_draw_rectangles_arcs_and_curves_with_the_transform()
    {
        using var surface = Create(100, 100);
        surface.Fill(Path(new CanvasRectangle(0, 0, 10, 10)), CanvasFillRule.NonZero, Red with { Transform = Matrix2D.Translation(20, 20) });
        surface.Fill(Path(new CanvasEllipse(70, 30, 15, 15, 0, 0, MathF.PI * 2, false)), CanvasFillRule.NonZero, Blue);
        surface.Stroke(Path(new CanvasMoveTo(0, 80), new CanvasBezierCurveTo(30, 60, 60, 100, 100, 80)), Red with { LineWidth = 6 });

        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 5, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 25, 25));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 70, 30));
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 70, 50));
        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 1, 80));
    }

    [Fact]
    public void Even_odd_leaves_the_inner_rectangle_empty_and_non_zero_fills_it()
    {
        using var surface = Create(60, 30);
        var rings = Path(new CanvasRectangle(0, 0, 30, 30), new CanvasRectangle(10, 10, 10, 10));
        surface.Fill(rings, CanvasFillRule.EvenOdd, Red);
        surface.Fill(Path(new CanvasRectangle(30, 0, 30, 30), new CanvasRectangle(40, 10, 10, 10)), CanvasFillRule.NonZero, Red);

        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 15, 15));
        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 45, 15));
    }

    [Fact]
    public void Clip_is_saved_and_restored_and_clear_rect_clears()
    {
        using var surface = Create(40, 20);
        surface.Save();
        surface.Clip(Path(new CanvasRectangle(0, 0, 10, 20)), CanvasFillRule.NonZero, Matrix2D.Identity);
        surface.Fill(Path(new CanvasRectangle(0, 0, 20, 20)), CanvasFillRule.NonZero, Red);
        surface.Restore();
        surface.Fill(Path(new CanvasRectangle(20, 0, 20, 20)), CanvasFillRule.NonZero, Blue);
        surface.ClearRect(new Rect(30, 0, 10, 20), Matrix2D.Identity);

        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 15, 5));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 25, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 35, 5));
    }

    [Fact]
    public void Global_alpha_and_gradients_colour_the_fill()
    {
        using var surface = Create(100, 20);
        surface.Fill(Path(new CanvasRectangle(0, 0, 20, 20)), CanvasFillRule.NonZero, Red with { GlobalAlpha = 0.5f });
        var gradient = new CanvasLinearGradient(20, 0, 100, 0,
            [new GradientColorStop(0, new Color(0, 0, 0, 255)), new GradientColorStop(1, new Color(255, 255, 255, 255))]);
        surface.Fill(Path(new CanvasRectangle(20, 0, 80, 20)), CanvasFillRule.NonZero, Red with { Style = gradient });

        var half = Rgba(surface, 10, 10);
        Assert.InRange(half[3], 126, 130);
        Assert.Equal(255, half[0]);
        Assert.InRange(Rgba(surface, 21, 10)[0], 0, 10);
        Assert.InRange(Rgba(surface, 60, 10)[0], 118, 138);
        Assert.InRange(Rgba(surface, 99, 10)[0], 245, 255);
    }

    [Theory]
    [InlineData(CanvasCompositeOperation.SourceOver, 0, 0, 255, 255, 255, 0, 0, 255)]
    [InlineData(CanvasCompositeOperation.DestinationOver, 255, 0, 0, 255, 255, 0, 0, 255)]
    [InlineData(CanvasCompositeOperation.SourceIn, 0, 0, 255, 255, 0, 0, 0, 0)]
    [InlineData(CanvasCompositeOperation.DestinationOut, 0, 0, 0, 0, 255, 0, 0, 255)]
    [InlineData(CanvasCompositeOperation.Copy, 0, 0, 255, 255, 0, 0, 0, 0)]
    [InlineData(CanvasCompositeOperation.Lighter, 255, 0, 255, 255, 255, 0, 0, 255)]
    [InlineData(CanvasCompositeOperation.Xor, 0, 0, 0, 0, 255, 0, 0, 255)]
    public void Composite_operations_combine_with_the_bitmap_and_unbounded_ones_clear_outside_the_shape(CanvasCompositeOperation operation,
        byte r, byte g, byte b, byte a, byte outsideR, byte outsideG, byte outsideB, byte outsideA)
    {
        using var surface = Create(40, 20);
        surface.Fill(Path(new CanvasRectangle(0, 0, 40, 20)), CanvasFillRule.NonZero, Red);
        surface.Fill(Path(new CanvasRectangle(0, 0, 20, 20)), CanvasFillRule.NonZero, Blue with { Composite = operation });

        Assert.Equal((byte[])[r, g, b, a], Rgba(surface, 10, 10));
        Assert.Equal((byte[])[outsideR, outsideG, outsideB, outsideA], Rgba(surface, 30, 10));
    }

    [Fact]
    public void Shadows_are_drawn_offset_under_the_shape()
    {
        using var surface = Create(60, 40);
        surface.Fill(Path(new CanvasRectangle(5, 5, 20, 20)), CanvasFillRule.NonZero,
            Red with { ShadowColor = new Color(0, 0, 255, 255), ShadowOffsetX = 25, ShadowOffsetY = 10 });

        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 10, 10));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 40, 25));
    }

    [Fact]
    public void Text_is_drawn_aligned_and_measured_in_the_engines_font()
    {
        using var surface = Create(200, 60);
        var state = Red with { Font = new CanvasFont(["sans-serif"], 40, 700, FontSlant.Upright) };
        var metrics = surface.MeasureText("HHH", state);
        surface.DrawText("HHH", 0, 45, null, false, state);
        surface.DrawText("HHH", 200, 45, null, false, state with { TextAlign = CanvasTextAlign.Right, Style = Blue.Style });

        Assert.InRange(metrics.Width, 60, 120);
        Assert.True(metrics.ActualBoundingBoxAscent > 20, $"ascent {metrics.ActualBoundingBoxAscent}");
        Assert.InRange(metrics.ActualBoundingBoxDescent, -2, 2);
        Assert.True(metrics.FontBoundingBoxAscent >= metrics.ActualBoundingBoxAscent);
        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 6, 30));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 194, 30));
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 100, 55));
    }

    [Fact]
    public void Images_are_drawn_scaled_from_their_source_rectangle()
    {
        // 2×1: a red and a blue pixel, BGRA premultiplied.
        var image = new Bitmap(2, 1, 8, [0, 0, 255, 255, 255, 0, 0, 255]);
        using var surface = Create(40, 20);
        surface.DrawImage(image, new Rect(0, 0, 2, 1), new Rect(0, 0, 20, 20), Red with { ImageSmoothing = false });
        surface.DrawImage(image, new Rect(1, 0, 1, 1), new Rect(20, 0, 20, 20), Red);

        Assert.Equal((byte[])[255, 0, 0, 255], Rgba(surface, 2, 10));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 18, 10));
        Assert.Equal((byte[])[0, 0, 255, 255], Rgba(surface, 30, 10));
    }

    [Fact]
    public void Image_data_round_trips_in_straight_alpha_and_ignores_the_transform()
    {
        using var surface = Create(10, 10);
        var data = new byte[2 * 2 * 4];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = 200;
            data[i + 1] = 100;
            data[i + 2] = 50;
            data[i + 3] = 255;
        }

        data[3] = 128;
        surface.PutImageData(data, 2, 2, 4, 4, new PixelRect(0, 0, 2, 2));
        var read = surface.GetImageData(4, 4, 2, 2);
        var outside = surface.GetImageData(-1, -1, 2, 2);

        Assert.Equal((byte[])[200, 100, 50, 255], read[4..8]);
        Assert.InRange(read[0], 198, 202);
        Assert.Equal(128, read[3]);
        Assert.Equal(new byte[16], outside);
    }

    [Fact]
    public void Snapshot_and_png_hold_the_pixels_and_reset_clears_them()
    {
        using var surface = Create(4, 3);
        surface.Fill(Path(new CanvasRectangle(0, 0, 4, 3)), CanvasFillRule.NonZero, Blue);
        var snapshot = surface.Snapshot();
        var png = surface.EncodePng();
        surface.Reset();

        Assert.Equal(4, snapshot.Width);
        Assert.Equal(3, snapshot.Height);
        Assert.Equal((byte[])[255, 0, 0, 255], snapshot.Pixels.Span[..4].ToArray());
        Assert.Equal((byte[])[0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);
        Assert.Equal((byte[])[0, 0, 0, 0], Rgba(surface, 1, 1));
    }

    [Fact]
    public void Points_are_hit_inside_paths_and_strokes()
    {
        using var surface = Create(50, 50);
        var circle = Path(new CanvasEllipse(25, 25, 10, 10, 0, 0, MathF.PI * 2, false));

        Assert.True(surface.IsPointInPath(circle, 25, 25, CanvasFillRule.NonZero, Matrix2D.Identity));
        Assert.False(surface.IsPointInPath(circle, 2, 2, CanvasFillRule.NonZero, Matrix2D.Identity));
        Assert.True(surface.IsPointInPath(circle, 35, 25, CanvasFillRule.NonZero, Matrix2D.Translation(10, 0)));
        Assert.True(surface.IsPointInStroke(circle, 35, 25, Red with { LineWidth = 4 }));
        Assert.False(surface.IsPointInStroke(circle, 25, 25, Red with { LineWidth = 4 }));
    }

    [Fact]
    public void A_surface_of_zero_size_draws_nothing_and_does_not_fail()
    {
        using var surface = Create(0, 10);
        surface.Fill(Path(new CanvasRectangle(0, 0, 10, 10)), CanvasFillRule.NonZero, Red);

        Assert.Equal(0, surface.Snapshot().Width);
        Assert.Empty(surface.EncodePng());
        Assert.Equal(new byte[4], surface.GetImageData(0, 0, 1, 1));
    }
}

public sealed class SkiaCanvas2DContract : Canvas2DContract
{
    protected override ICanvas2DBackend CreateBackend() => new ManagedWebEngine.Paint.Skia.SkiaCanvas2DBackend();
}
