using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text;
using SkiaSharp;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>Small hand-built display lists rendered to PNG; pixels compared at chosen points with a tolerance.</summary>
public sealed class SkiaPaintBackendTests
{
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Red = new(220, 20, 60, 255);
    private static readonly Color Blue = new(30, 90, 200, 255);
    private static readonly Color Green = new(40, 160, 80, 255);
    private static readonly Color Orange = new(250, 150, 20, 255);

    [Fact]
    public void Backgrounds_and_borders()
    {
        var radius = new Size(12, 12);
        var radii = new CornerRadii(radius, radius, radius, radius);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 320, 120), White),
            new FillRect(new Rect(10, 10, 80, 80), Blue),
            new DrawBorder(new Rect(10, 10, 80, 80), new Edges(6, 6, 6, 6), Side(Red), Side(Red), Side(Red), Side(Red), default),
            new FillRoundedRect(new Rect(110, 10, 80, 80), radii, Green),
            new DrawBorder(new Rect(110, 10, 80, 80), new Edges(4, 4, 4, 4), Side(Black, BorderLineStyle.Dashed),
                Side(Black, BorderLineStyle.Dotted), Side(Black, BorderLineStyle.Dashed), Side(Black, BorderLineStyle.Dotted), radii),
            new DrawBorder(new Rect(210, 10, 80, 80), new Edges(9, 9, 9, 9), Side(Orange, BorderLineStyle.Double),
                Side(Orange, BorderLineStyle.Double), Side(Orange, BorderLineStyle.Double), Side(Orange, BorderLineStyle.Double), default),
        ], new Size(320, 120));

        using var png = RenderToPng("backgrounds-and-borders", list, 1, new TestImages(Fonts));

        AssertColor(png, 50, 50, Blue);
        AssertColor(png, 12, 50, Red);
        AssertColor(png, 50, 87, Red);
        AssertColor(png, 150, 50, Green);
        AssertColor(png, 111, 11, White, tolerance: 0);
        AssertColor(png, 211, 50, Orange);
        AssertColor(png, 214, 50, White);
        AssertColor(png, 217, 50, Orange);
        AssertColor(png, 250, 50, White);
    }

    [Fact]
    public void Sides_of_one_colour_meet_without_a_seam_at_their_corner()
    {
        // Acid2's nose (#1483): black left, bottom and right sides under a transparent top; the bottom corners' diagonal
        // joins must be solid black, not the grey of two half-covered pixels.
        var transparent = new Color(0, 0, 0, 0);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 60, 60), White),
            new DrawBorder(new Rect(10, 10, 40, 40), new Edges(12, 12, 12, 12), Side(transparent), Side(Black), Side(Black), Side(Black), default),
        ], new Size(60, 60));

        using var png = RenderToPng("border-corner-seams", list, 1, new TestImages(Fonts));

        for (var i = 0; i < 12; i++)
        {
            AssertColor(png, 10 + i, 49 - i, Black, tolerance: 0);
            AssertColor(png, 49 - i, 49 - i, Black, tolerance: 0);
        }

        AssertColor(png, 30, 12, White, tolerance: 0);
    }

    [Fact]
    public void A_pixel_on_the_diagonal_join_of_two_colours_takes_the_colour_of_the_side_above()
    {
        // Acid2's nose (#1483): yellow left and right sides over a black bottom, then a black top over yellow sides, each
        // 12 px wide around an empty content box. The joins run through pixel corners; Acid2's reference gives each such
        // pixel wholly to the side above it, never a blend.
        var yellow = new Color(255, 255, 0, 255);
        var transparent = new Color(0, 0, 0, 0);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 44, 44), White),
            new DrawBorder(new Rect(10, 10, 24, 12), new Edges(0, 12, 12, 12), Side(transparent), Side(yellow), Side(Black), Side(yellow), default),
            new DrawBorder(new Rect(10, 22, 24, 12), new Edges(12, 12, 0, 12), Side(Black), Side(yellow), Side(transparent), Side(yellow), default),
        ], new Size(44, 44));

        using var png = RenderToPng("border-diagonal-joins", list, 1, new TestImages(Fonts));

        for (var i = 0; i < 12; i++)
        {
            AssertColor(png, 21 - i, 10 + i, yellow, tolerance: 0);
            AssertColor(png, 22 + i, 10 + i, yellow, tolerance: 0);
            AssertColor(png, 10 + i, 22 + i, Black, tolerance: 0);
            AssertColor(png, 33 - i, 22 + i, Black, tolerance: 0);
        }
    }

    [Fact]
    public void A_crisp_border_keeps_its_full_width_at_a_large_scale()
    {
        // At scale 10 a 2px bottom side next to a yellow left side is 20 device rows high, from the first to the last (#1483).
        var yellow = new Color(255, 255, 0, 255);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 6, 6), White),
            new DrawBorder(new Rect(1, 1, 4, 4), new Edges(0, 0, 2, 2), Side(Black), Side(Black), Side(Black), Side(yellow), default),
        ], new Size(6, 6));

        using var png = RenderToPng("border-crisp-scale-10", list, 10, new TestImages(Fonts));

        AssertColor(png, 45, 29, White, tolerance: 0);
        AssertColor(png, 45, 30, Black, tolerance: 0);
        AssertColor(png, 45, 49, Black, tolerance: 0);
        AssertColor(png, 45, 50, White, tolerance: 0);
    }

    [Fact]
    public void A_side_next_to_sides_that_paint_nothing_keeps_its_anti_aliased_slopes()
    {
        // A disclosure triangle (#1483): a black bottom between transparent left and right sides; its slopes stay smooth.
        var transparent = new Color(0, 0, 0, 0);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 44, 32), White),
            new DrawBorder(new Rect(10, 10, 24, 12), new Edges(0, 12, 12, 12), Side(transparent), Side(transparent), Side(Black), Side(transparent), default),
        ], new Size(44, 32));

        using var png = RenderToPng("border-triangle-slopes", list, 1, new TestImages(Fonts));

        Assert.InRange(png.GetPixel(15, 16).Red, 1, 254);
        Assert.InRange(png.GetPixel(28, 16).Red, 1, 254);
        AssertColor(png, 22, 20, Black, tolerance: 0);
    }

    [Fact]
    public void Clip_and_opacity()
    {
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 200, 100), White),
            new PushClip(new Rect(10, 10, 50, 50), new CornerRadii(new Size(25, 25), new Size(25, 25), new Size(25, 25), new Size(25, 25))),
            new FillRect(new Rect(0, 0, 100, 100), Blue),
            new PopClip(),
            new FillRect(new Rect(110, 10, 80, 80), Red),
            new PushOpacity(0.5f),
            new FillRect(new Rect(130, 30, 40, 40), Blue),
            new FillRect(new Rect(130, 30, 40, 40), Blue),
            new PopOpacity(),
        ], new Size(200, 100));

        using var png = RenderToPng("clip-and-opacity", list, 1, new TestImages(Fonts));

        AssertColor(png, 35, 35, Blue);
        AssertColor(png, 12, 12, White);
        AssertColor(png, 80, 80, White);
        AssertColor(png, 120, 20, Red);
        AssertColor(png, 150, 50, new Color((byte)((Red.R + Blue.R) / 2), (byte)((Red.G + Blue.G) / 2), (byte)((Red.B + Blue.B) / 2), 255));
    }

    [Fact]
    public void Glyphs_decorations_and_images()
    {
        var resources = new TestImages(Fonts);
        var image = resources.Add(4, 4, Green);
        var tile = resources.Add(10, 10, Orange);
        const string text = "Hello paint";
        var glyphs = GlyphIds(text);
        var positions = Enumerable.Range(0, glyphs.Length).Select(i => new Point(i * 14.4f, 0)).ToArray();
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 240, 140), White),
            new DrawGlyphs(TestFont.Id, 24, new Point(10, 34), glyphs, positions, Black),
            new DrawLine(new Point(10, 40), new Point(170, 40), 2, Red, LineStyle.Solid),
            new DrawLine(new Point(10, 26), new Point(170, 26), 2, Blue, LineStyle.Wavy),
            new DrawImage(image, new Rect(0, 0, 4, 4), new Rect(10, 60, 60, 60), ImageSampling.Pixelated),
            new DrawImageTiled(tile, new Rect(90, 60, 140, 60), new Rect(90, 60, 20, 20), TileRepeat.X),
        ], new Size(240, 140));

        using var png = RenderToPng("glyphs-decorations-images", list, 1, resources);

        // The "H" stem at the start of the run is drawn in the text colour.
        var darkest = Enumerable.Range(10, 6).SelectMany(x => Enumerable.Range(18, 14).Select(y => png.GetPixel(x, y).Red)).Min();
        Assert.True(darkest < 60, $"no dark text pixel in the H, darkest red channel {darkest}");
        AssertColor(png, 100, 40, Red);
        AssertColor(png, 40, 90, Green);
        AssertColor(png, 200, 70, Orange);
        AssertColor(png, 200, 100, White);
    }

    [Fact]
    public void An_image_keeps_its_copy_only_while_renders_draw_it()
    {
        var resources = new TestImages(Fonts);
        var first = resources.Add(4, 4, Green);
        var second = resources.Add(4, 4, Orange);
        using var backend = new SkiaPaintBackend();
        using var surface = backend.CreateSurface(new PixelSize(40, 20));
        DisplayList Draw(params ManagedWebEngine.Images.ImageId[] images) =>
            new([.. images.Select((image, i) => new DrawImage(image, new Rect(0, 0, 4, 4), new Rect(i * 20, 0, 20, 20), ImageSampling.Pixelated))],
                new Size(40, 20));

        backend.Render(Draw(first, second), surface, 1, resources);
        Assert.Equal(2, backend.ImagesKept);

        // The first is no longer drawn (removed, or its pixels dropped by the page's image cache): its copy goes.
        backend.Render(Draw(second), surface, 1, resources);
        Assert.Equal(1, backend.ImagesKept);
        backend.Render(Draw(), surface, 1, resources);
        Assert.Equal(0, backend.ImagesKept);

        // Drawn again, it is copied again and drawn as before.
        backend.Render(Draw(first), surface, 1, resources);
        Assert.Equal(1, backend.ImagesKept);
    }

    [Fact]
    public void Glyph_clip_paints_only_inside_the_letters()
    {
        var glyphs = GlyphIds("HH");
        var run = new DrawGlyphs(TestFont.Id, 48, new Point(10, 50), glyphs, [new Point(0, 0), new Point(28.8f, 0)], Black);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 90, 70), White),
            new PushGlyphClip([run]),
            new FillRect(new Rect(0, 0, 90, 70), Red),
            new PopClip(),
        ], new Size(90, 70));

        using var png = RenderToPng("glyph-clip", list, 1, new TestImages(Fonts));

        // Red fills the stems of the H; around and between the letters the white stays.
        var red = Enumerable.Range(10, 58).SelectMany(x => Enumerable.Range(18, 30).Select(y => png.GetPixel(x, y)))
            .Count(pixel => pixel.Red > 200 && pixel.Green < 60);
        Assert.True(red > 100, $"only {red} red pixels inside the letters");
        AssertColor(png, 5, 60, White, tolerance: 0);
        AssertColor(png, 24, 30, White, tolerance: 0);
        AssertColor(png, 80, 10, White, tolerance: 0);
    }

    [Fact]
    public void Rotated_and_scaled_boxes()
    {
        var (sin, cos) = MathF.SinCos(MathF.PI / 4);
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 220, 100), White),

            // A 40x40 square rotated by 45deg around its centre (80, 50): a diamond reaching 28 px from the centre.
            new PushTransform(Around(80, 50, new Matrix2D(cos, sin, -sin, cos, 0, 0))),
            new FillRect(new Rect(60, 30, 40, 40), Red),
            new PopTransform(),

            // A 20x20 square scaled by 2 around its centre (160, 50): 140..180 by 30..70.
            new PushTransform(Around(160, 50, new Matrix2D(2, 0, 0, 2, 0, 0))),
            new FillRect(new Rect(150, 40, 20, 20), Blue),
            new PopTransform(),
        ], new Size(220, 100));

        using var png = RenderToPng("rotated-and-scaled", list, 1, new TestImages(Fonts));

        AssertColor(png, 80, 50, Red);
        AssertColor(png, 80, 25, Red);
        AssertColor(png, 105, 50, Red);
        AssertColor(png, 62, 32, White);
        AssertColor(png, 98, 68, White);
        AssertColor(png, 143, 33, Blue);
        AssertColor(png, 177, 67, Blue);
        AssertColor(png, 185, 50, White);
        AssertColor(png, 160, 25, White);
    }

    private static Matrix2D Around(float x, float y, Matrix2D matrix) =>
        Matrix2D.Then(Matrix2D.Then(Matrix2D.Translation(-x, -y), matrix), Matrix2D.Translation(x, y));

    [Fact]
    public void Synthetic_bold_is_wider_and_synthetic_oblique_is_skewed()
    {
        var bar = GlyphIds("|");
        Point[] origin = [new(0, 0)];
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 180, 80), White),
            new DrawGlyphs(TestFont.Id, 48, new Point(10, 60), bar, origin, Black),
            new DrawGlyphs(TestFont.Id, 48, new Point(70, 60), bar, origin, Black) { Synthesis = FontSynthesis.Bold },
            new DrawGlyphs(TestFont.Id, 48, new Point(130, 60), bar, origin, Black) { Synthesis = FontSynthesis.Oblique },
        ], new Size(180, 80));

        using var png = RenderToPng("synthetic-bold-oblique", list, 1, new TestImages(Fonts));

        // The vertical bar's ink at mid height: wider when emboldened.
        var regular = InkSpan(png, 0, 60, 45);
        var bold = InkSpan(png, 60, 120, 45);
        Assert.True(bold.Width > regular.Width + 1, $"regular {regular.Width} px, synthetic bold {bold.Width} px");

        // Skewed: the bar's ink leans to the right, higher up it starts further right.
        var top = InkSpan(png, 120, 180, 30);
        var bottom = InkSpan(png, 120, 180, 55);
        var upright = InkSpan(png, 0, 60, 30).Start - InkSpan(png, 0, 60, 55).Start;
        Assert.Equal(0, upright);
        Assert.True(top.Start - bottom.Start >= 4, $"oblique bar starts at {top.Start} px at the top and {bottom.Start} px at the bottom");
    }

    /// <summary>First dark pixel and the number of dark pixels in the row between the two columns.</summary>
    private static (int Start, int Width) InkSpan(SKBitmap png, int from, int to, int y)
    {
        var dark = Enumerable.Range(from, to - from).Where(x => png.GetPixel(x, y).Red < 128).ToList();
        Assert.NotEmpty(dark);
        return (dark[0], dark.Count);
    }

    private static BorderSide Side(Color color, BorderLineStyle style = BorderLineStyle.Solid) => new(color, style);
}
