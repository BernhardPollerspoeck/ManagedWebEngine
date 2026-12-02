using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>Gradient display items rendered to PNG, probed at chosen pixels.</summary>
public sealed class GradientPaintTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Green = new(0, 160, 0, 255);
    private static readonly Color Orange = new(250, 150, 20, 255);

    [Fact]
    public void Linear_radial_conic_hard_stops_repeating_and_premultiplied()
    {
        var list = new DisplayList(
        [
            Gradient(0, new GradientPaint(GradientPaintKind.Linear, [new(0, Red), new(1, Blue)], false) { Start = new Point(0, 0), End = new Point(100, 0) }),
            Gradient(100, new GradientPaint(GradientPaintKind.Radial, [new(0, White), new(1, Black)], false) { Start = new Point(50, 50), Radii = new Size(50, 50) }),
            Gradient(200, new GradientPaint(GradientPaintKind.Conic, [new(0, Red), new(0.25f, Red), new(0.25f, Blue), new(1, Blue)], false)
            {
                Start = new Point(50, 50), From = 0, To = 360,
            }),
            Gradient(300, new GradientPaint(GradientPaintKind.Linear, [new(0, Green), new(0.5f, Green), new(0.5f, Orange), new(1, Orange)], true)
            {
                Start = new Point(0, 0), End = new Point(20, 0),
            }),
            Gradient(400, new GradientPaint(GradientPaintKind.Linear, [new(0, new Color(0, 0, 0, 0)), new(1, Red)], false) { Start = new Point(0, 0), End = new Point(100, 0) }),
        ], new Size(500, 100));

        using var png = RenderToPng("gradients", list, 1, new TestImages(Fonts));

        // Linear: red to blue, the middle half and half.
        AssertColor(png, 0, 50, Red, tolerance: 4);
        AssertColor(png, 99, 50, Blue, tolerance: 4);
        AssertColor(png, 50, 50, new Color(126, 0, 129, 255), tolerance: 6);

        // Radial: white in the centre, grey half way, the end colour beyond the radius.
        AssertColor(png, 150, 50, White, tolerance: 6);
        AssertColor(png, 175, 50, new Color(128, 128, 128, 255), tolerance: 8);
        AssertColor(png, 101, 1, Black, tolerance: 2);

        // Conic with a hard stop at 90deg: the top-right quarter red, the rest blue.
        AssertColor(png, 275, 25, Red, tolerance: 2);
        AssertColor(png, 225, 25, Blue, tolerance: 2);
        AssertColor(png, 275, 75, Blue, tolerance: 2);

        // Repeating hard stops: 10 px green, 10 px orange, again.
        AssertColor(png, 305, 50, Green, tolerance: 2);
        AssertColor(png, 315, 50, Orange, tolerance: 2);
        AssertColor(png, 345, 50, Green, tolerance: 2);
        AssertColor(png, 355, 50, Orange, tolerance: 2);

        // Premultiplied interpolation: transparent to red stays red while fading in, never dark.
        AssertColor(png, 450, 50, new Color(255, 0, 0, 128), tolerance: 8);
    }

    [Fact]
    public void Tiles_repeat_and_stay_in_the_area()
    {
        var stripes = new GradientPaint(GradientPaintKind.Linear, [new(0, Red), new(0.5f, Red), new(0.5f, Blue), new(1, Blue)], false)
        {
            Start = new Point(0, 0), End = new Point(20, 0),
        };
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 200, 60), White),
            new DrawGradient(new Rect(0, 0, 100, 60), new Rect(0, 0, 20, 20), TileRepeat.Both, stripes),
            new DrawGradient(new Rect(100, 0, 100, 60), new Rect(100, 0, 20, 20), TileRepeat.None, stripes),
        ], new Size(200, 60));

        using var png = RenderToPng("gradient-tiles", list, 1, new TestImages(Fonts));

        AssertColor(png, 45, 45, Red, tolerance: 2);
        AssertColor(png, 55, 45, Blue, tolerance: 2);
        AssertColor(png, 105, 5, Red, tolerance: 2);
        AssertColor(png, 115, 5, Blue, tolerance: 2);
        AssertColor(png, 125, 5, White, tolerance: 0);
        AssertColor(png, 105, 25, White, tolerance: 0);
    }

    [Fact]
    public void Conic_pie_keeps_the_first_colour_before_its_first_stop()
    {
        var pie = new GradientPaint(GradientPaintKind.Conic,
            [new(0.3f, Red), new(0.3f, Green), new(0.6f, Green), new(0.6f, Blue)], false) { Start = new Point(50, 50), From = 0, To = 360 };
        var list = new DisplayList([Gradient(0, pie)], new Size(100, 100));

        using var png = RenderToPng("gradient-conic-pie", list, 1, new TestImages(Fonts));

        AssertColor(png, 70, 20, Red, tolerance: 2);    // about 35deg: before the first stop at 108deg
        AssertColor(png, 70, 85, Green, tolerance: 2);  // about 150deg
        AssertColor(png, 20, 50, Blue, tolerance: 2);   // 270deg
    }

    private static DrawGradient Gradient(float x, GradientPaint paint) =>
        new(new Rect(x, 0, 100, 100), new Rect(x, 0, 100, 100), TileRepeat.None, paint);
}
