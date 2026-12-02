using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using SkiaSharp;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>box-shadow and text-shadow rendered to PNG: offset, blur falloff, spread, inset, a rounded corner and glyph shadows.</summary>
public sealed class ShadowPaintTests
{
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Red = new(220, 20, 60, 255);
    private static readonly Color Blue = new(30, 90, 200, 255);
    private static readonly Color Green = new(40, 160, 80, 255);
    private static readonly Color Orange = new(250, 150, 20, 255);

    [Fact]
    public void Box_and_text_shadows()
    {
        var round = new Size(20, 20);
        var rounded = new CornerRadii(round, round, round, round);
        const string text = "Shadow";
        var glyphs = GlyphIds(text);
        var positions = Enumerable.Range(0, glyphs.Length).Select(i => new Point(i * 19.2f, 0)).ToArray();
        var font = TestFont.Id;
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 400, 240), White),

            // Offset, no blur, no background: the shadow shows only outside the box.
            new DrawBoxShadow(new Rect(20, 20, 60, 60), default, new Point(10, 10), 0, 0, Blue, false),

            // Blur 20 (sigma 10) around a red box.
            new DrawBoxShadow(new Rect(120, 20, 60, 60), default, default, 20, 0, Black, false),
            new FillRect(new Rect(120, 20, 60, 60), Red),

            // Spread 10, no offset, no blur.
            new DrawBoxShadow(new Rect(230, 30, 40, 40), default, default, 0, 10, Green, false),
            new FillRect(new Rect(230, 30, 40, 40), Red),

            // Inset, offset 10/10, above the orange background.
            new FillRect(new Rect(310, 20, 60, 60), Orange),
            new DrawBoxShadow(new Rect(310, 20, 60, 60), default, new Point(10, 10), 0, 0, Blue, true),

            // Rounded corners grow with the spread (radius 20 + 8).
            new DrawBoxShadow(new Rect(40, 130, 60, 60), rounded, default, 0, 8, Green, false),
            new FillRoundedRect(new Rect(40, 130, 60, 60), rounded, Red),

            // Text shadows: a sharp one offset by 3/3 below black text, and a blurred one alone.
            new DrawTextShadow(font, 32, new Point(143, 173), glyphs, positions, Blue, 0),
            new DrawLineShadow(new Point(143, 179), new Point(258, 179), 2, Blue, LineStyle.Solid, 0),
            new DrawGlyphs(font, 32, new Point(140, 170), glyphs, positions, Black),
            new DrawLine(new Point(140, 176), new Point(255, 176), 2, Black, LineStyle.Solid),
            new DrawTextShadow(font, 32, new Point(140, 210), glyphs, positions, Red, 8),
        ], new Size(400, 240));

        using var png = RenderToPng("shadows", list, 1, new TestImages(Fonts));

        // Offset: shadow at the bottom right, nothing at the top left, nothing under the transparent box.
        AssertColor(png, 85, 85, Blue);
        AssertColor(png, 50, 50, White, tolerance: 0);
        AssertColor(png, 15, 50, White, tolerance: 0);
        AssertColor(png, 50, 15, White, tolerance: 0);

        // Blur: about half strength at the edge, fading out over two to three sigma.
        AssertColor(png, 150, 50, Red);
        var falloff = new[] { 181, 186, 191, 196, 201, 206 }.Select(x => (int)png.GetPixel(x, 50).Red).ToArray();
        Assert.True(falloff.Zip(falloff.Skip(1)).All(pair => pair.First < pair.Second), $"falloff {string.Join(", ", falloff)}");
        Assert.InRange(falloff[0], 100, 160);
        Assert.InRange(falloff[^1], 235, 255);

        // Spread: 10 px around the box on every side, nothing beyond.
        AssertColor(png, 225, 50, Green);
        AssertColor(png, 275, 50, Green);
        AssertColor(png, 250, 25, Green);
        AssertColor(png, 250, 75, Green);
        AssertColor(png, 250, 50, Red);
        AssertColor(png, 218, 50, White, tolerance: 0);
        AssertColor(png, 282, 50, White, tolerance: 0);

        // Inset: a 10 px band on the top and left edges inside the box, background elsewhere, nothing outside.
        AssertColor(png, 314, 50, Blue);
        AssertColor(png, 340, 24, Blue);
        AssertColor(png, 345, 55, Orange);
        AssertColor(png, 366, 76, Orange);
        AssertColor(png, 305, 50, White, tolerance: 0);

        // Rounded corner: inside the grown corner but outside the box's corner is shadow; the square corner stays empty.
        AssertColor(png, 43, 113 + 20, Green);
        AssertColor(png, 34, 160, Green);
        AssertColor(png, 70, 160, Red);
        AssertColor(png, 34, 124, White, tolerance: 0);

        // The underline's shadow sits 3 px below and right of the underline.
        AssertColor(png, 200, 176, Black);
        AssertColor(png, 200, 179, Blue);
        AssertColor(png, 257, 179, Blue);

        // Text shadows: blue pixels only where the shadow peeks out; the blurred red one has no full-strength pixel.
        Assert.True(Count(png, new SKRectI(140, 140, 400, 182), c => Near(c, Blue)) > 20, "sharp text shadow");
        Assert.True(Count(png, new SKRectI(140, 184, 400, 240), c => c.Green < 230) > 50, "blurred text shadow");
        Assert.Equal(0, Count(png, new SKRectI(140, 184, 400, 240), c => Near(c, Red)));
    }

    private static int Count(SKBitmap bitmap, SKRectI area, Func<SKColor, bool> predicate)
    {
        var count = 0;
        for (var y = area.Top; y < area.Bottom; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                count += predicate(bitmap.GetPixel(x, y)) ? 1 : 0;
            }
        }

        return count;
    }

    private static bool Near(SKColor actual, Color expected) =>
        Math.Abs(actual.Red - expected.R) <= 3 && Math.Abs(actual.Green - expected.G) <= 3 && Math.Abs(actual.Blue - expected.B) <= 3;
}
