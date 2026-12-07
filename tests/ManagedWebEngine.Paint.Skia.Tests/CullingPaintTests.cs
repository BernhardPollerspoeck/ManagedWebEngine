using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using SkiaSharp;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>
/// The raster step draws only what can reach the frame (#1344): items and groups outside the surface are skipped, group
/// layers are bounded, and what reaches into the surface from outside (blur, drop shadow, backdrop) still draws.
/// </summary>
public sealed class CullingPaintTests
{
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    [Fact]
    public void Items_outside_the_surface_are_not_drawn()
    {
        var glyphs = GlyphIds("far");
        var positions = Enumerable.Range(0, glyphs.Length).Select(i => new Point(i * 10, 0)).ToArray();
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 100, 100), White),
            new FillRect(new Rect(0, 5000, 100, 100), Red),
            new DrawGlyphs(TestFont.Id, 16, new Point(10, 3000), glyphs, positions, Black),
            new DrawLine(new Point(-500, 50), new Point(-200, 50), 2, Black, LineStyle.Wavy),
            // Scrolled into view by a transform: drawn.
            new PushTransform(new Matrix2D(1, 0, 0, 1, 0, -5000)),
            new FillRect(new Rect(10, 5010, 20, 20), Blue),
            new PopTransform(),
        ], new Size(100, 100));

        var (pixels, counts) = Render(list, new Size(100, 100));

        Assert.Equal(2, counts.ItemsDrawn);
        AssertColor(pixels, 50, 50, White);
        AssertColor(pixels, 20, 20, Blue);
    }

    [Fact]
    public void An_opacity_group_outside_the_surface_costs_no_layer()
    {
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 100, 100), White),
            new PushOpacity(0.5f),
            new FillRect(new Rect(0, 4000, 100, 100), Red),
            new PushOpacity(0.5f),
            new FillRect(new Rect(0, 4100, 100, 100), Blue),
            new PopOpacity(),
            new PopOpacity(),
            // Away from the origin, so its bounded layer does not start where the surface does.
            new PushOpacity(0.5f),
            new FillRect(new Rect(50, 50, 40, 40), Black),
            new PopOpacity(),
        ], new Size(100, 100));

        var (pixels, counts) = Render(list, new Size(100, 100));

        Assert.Equal(1, counts.LayersSaved);
        Assert.Equal(2, counts.ItemsDrawn);
        AssertColor(pixels, 70, 70, new Color(128, 128, 128, 255));
        AssertColor(pixels, 30, 30, White);
    }

    [Fact]
    public void Shadows_from_just_outside_the_surface_draw_their_visible_part()
    {
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 200, 100), White),

            // A blurred box shadow (blur 20) of a box right of the surface's edge at x = 100.
            new DrawBoxShadow(new Rect(110, 10, 40, 30), default, default, 20, 0, Black, false),

            // A drop-shadow filter moved 30 px left out of a box right of the edge.
            new PushFilter([new FilterOperation(FilterOperationKind.DropShadow, 6) { Offset = new Point(-30, 0), Color = Blue }]),
            new FillRect(new Rect(120, 60, 30, 30), Red),
            new PopFilter(),

            // A blurred group below the surface's bottom edge.
            new PushFilter([new FilterOperation(FilterOperationKind.Blur, 4)]),
            new FillRect(new Rect(10, 105, 40, 20), Black),
            new PopFilter(),
        ], new Size(100, 100));

        // The same list on a surface wide and high enough to hold every source box draws the same pixels in the first 100 x 100.
        var (cut, _) = Render(list, new Size(100, 100));
        var (whole, _) = Render(list, new Size(200, 140));

        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                Assert.Equal(whole.GetPixel(x, y), cut.GetPixel(x, y));
            }
        }

        // And the shadows do show there.
        Assert.NotEqual(new SKColor(255, 255, 255, 255), cut.GetPixel(99, 25));
        Assert.NotEqual(new SKColor(255, 255, 255, 255), cut.GetPixel(99, 75));
        Assert.NotEqual(new SKColor(255, 255, 255, 255), cut.GetPixel(30, 99));
    }

    [Fact]
    public void A_backdrop_filter_still_reads_the_pixels_below_it()
    {
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 50, 100), Red),
            new FillRect(new Rect(50, 0, 50, 100), Blue),
            // A group with a backdrop is its backdrop root: invert what the group drew below it.
            new PushOpacity(1),
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new DrawBackdrop(new Rect(10, 10, 80, 30), default, [new FilterOperation(FilterOperationKind.Invert, 1)]),
            new FillRect(new Rect(0, 5000, 10, 10), Black),
            new PopOpacity(),
            // The whole list's backdrop: blurred across the red and blue halves.
            new DrawBackdrop(new Rect(30, 60, 40, 30), default, [new FilterOperation(FilterOperationKind.Blur, 6)]),
        ], new Size(100, 100));

        var (pixels, _) = Render(list, new Size(100, 100));

        AssertColor(pixels, 30, 25, new Color(0, 255, 255, 255));
        AssertColor(pixels, 5, 5, Red);
        var mixed = pixels.GetPixel(50, 75);
        Assert.True(mixed.Red is > 40 and < 215 && mixed.Blue is > 40 and < 215, $"pixel (50, 75) is {mixed}, expected red and blue mixed");
        AssertColor(pixels, 10, 75, Red);
    }

    /// <summary>Renders without writing a screenshot; returns the pixels and the backend's counts of drawn items and saved layers.</summary>
    private static (SKBitmap Pixels, Counts Counts) Render(DisplayList list, Size size)
    {
        using var backend = new SkiaPaintBackend();
        using var surface = (SkiaRenderSurface)backend.CreateSurface(new PixelSize((int)size.Width, (int)size.Height));
        backend.Render(list with { ViewportCssPx = size }, surface, 1, new TestImages(Fonts));
        var bitmap = SKBitmap.Decode(surface.EncodePng()) ?? throw new InvalidOperationException("The PNG does not decode.");
        return (bitmap, new Counts(backend.ItemsDrawn, backend.LayersSaved));
    }

    private readonly record struct Counts(int ItemsDrawn, int LayersSaved);
}
