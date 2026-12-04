using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>filter, mix-blend-mode, isolation and backdrop-filter rendered to PNG (#1238).</summary>
public sealed class EffectPaintTests
{
    private static readonly Color White = new(255, 255, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Yellow = new(255, 255, 0, 255);

    private static FilterOperation Op(FilterOperationKind kind, float amount) => new(kind, amount);

    [Fact]
    public void Filters_blend_modes_and_backdrop()
    {
        var list = new DisplayList(
        [
            new FillRect(new Rect(0, 0, 480, 200), White),

            // grayscale(1): red becomes its luminance.
            new PushFilter([Op(FilterOperationKind.Grayscale, 1)]),
            new FillRect(new Rect(10, 10, 60, 60), Red),
            new PopFilter(),

            // invert(1) then opacity(0.5), in order: blue becomes yellow at half alpha over white.
            new PushFilter([Op(FilterOperationKind.Invert, 1), Op(FilterOperationKind.Opacity, 0.5f)]),
            new FillRect(new Rect(90, 10, 60, 60), Blue),
            new PopFilter(),

            // blur(5): the edge grows beyond the box, nothing is clipped.
            new PushFilter([Op(FilterOperationKind.Blur, 5)]),
            new FillRect(new Rect(180, 20, 40, 40), Black),
            new PopFilter(),

            // drop-shadow(10px 10px 0 blue) below a red box.
            new PushFilter([new FilterOperation(FilterOperationKind.DropShadow, 0) { Offset = new Point(10, 10), Color = Blue }]),
            new FillRect(new Rect(250, 10, 40, 40), Red),
            new PopFilter(),

            // brightness(0.5), hue-rotate(180deg) of red, sepia(1), saturate(0), contrast(0): the colour matrices.
            new PushFilter([Op(FilterOperationKind.Brightness, 0.5f)]),
            new FillRect(new Rect(320, 10, 20, 20), White),
            new PopFilter(),
            new PushFilter([Op(FilterOperationKind.Saturate, 0)]),
            new FillRect(new Rect(350, 10, 20, 20), Red),
            new PopFilter(),
            new PushFilter([Op(FilterOperationKind.Contrast, 0)]),
            new FillRect(new Rect(380, 10, 20, 20), Red),
            new PopFilter(),
            new PushFilter([Op(FilterOperationKind.HueRotate, 180)]),
            new FillRect(new Rect(410, 10, 20, 20), Red),
            new PopFilter(),
            new PushFilter([Op(FilterOperationKind.Sepia, 1)]),
            new FillRect(new Rect(440, 10, 20, 20), White),
            new PopFilter(),

            // multiply: yellow over blue is black where they overlap.
            new FillRect(new Rect(10, 100, 60, 60), Blue),
            new PushBlend(PaintBlendMode.Multiply),
            new FillRect(new Rect(40, 100, 60, 60), Yellow),
            new PopBlend(),

            // An isolated group: the multiply blends only with the group (transparent), so yellow stays yellow over blue.
            new FillRect(new Rect(130, 100, 60, 60), Blue),
            new PushBlend(PaintBlendMode.Normal),
            new PushBlend(PaintBlendMode.Multiply),
            new FillRect(new Rect(160, 100, 60, 60), Yellow),
            new PopBlend(),
            new PopBlend(),

            // difference, a non-separable mode (luminosity) of white over red.
            new FillRect(new Rect(250, 100, 40, 40), Red),
            new PushBlend(PaintBlendMode.Difference),
            new FillRect(new Rect(250, 100, 40, 40), White),
            new PopBlend(),
            new FillRect(new Rect(300, 100, 40, 40), Red),
            new PushBlend(PaintBlendMode.Luminosity),
            new FillRect(new Rect(300, 100, 40, 40), White),
            new PopBlend(),

            // backdrop-filter: invert(1) of the red and white below, in the backdrop's rectangle only.
            new FillRect(new Rect(360, 100, 40, 80), Red),
            new DrawBackdrop(new Rect(380, 120, 60, 40), default, [Op(FilterOperationKind.Invert, 1)]),
        ], new Size(480, 200));

        using var png = RenderToPng("effects", list, 1, new TestImages(Fonts));

        // grayscale(1) of red: 0.2126 * 255 = 54.
        AssertColor(png, 40, 40, new Color(54, 54, 54, 255));

        // Yellow at half alpha over white.
        AssertColor(png, 120, 40, new Color(255, 255, 128, 255), 4);

        // The blur reaches 8 px beyond the box and softens its edge.
        var outside = png.GetPixel(174, 40);
        Assert.True(outside.Red < 250, $"the blur reaches beyond the box: {outside}");
        AssertColor(png, 200, 40, Black, 10);

        // The drop shadow shows at the bottom right, the box above it.
        AssertColor(png, 295, 55, Blue);
        AssertColor(png, 270, 30, Red);

        AssertColor(png, 330, 20, new Color(128, 128, 128, 255), 4);
        AssertColor(png, 360, 20, new Color(54, 54, 54, 255), 4);
        AssertColor(png, 390, 20, new Color(128, 128, 128, 255), 4);
        var rotated = png.GetPixel(420, 20);
        Assert.True(rotated.Red < 100 && rotated.Green > 50 && rotated.Blue > 50, $"hue-rotate(180deg) of red is cyan-ish: {rotated}");
        var sepia = png.GetPixel(450, 20);
        Assert.True(sepia.Red > sepia.Green && sepia.Green > sepia.Blue, $"sepia of white is warm: {sepia}");

        // multiply, and the isolated group.
        AssertColor(png, 55, 130, Black);
        AssertColor(png, 85, 130, Yellow);
        AssertColor(png, 175, 130, Yellow);

        // difference of white over red is cyan; luminosity of white over red is white.
        AssertColor(png, 270, 120, new Color(0, 255, 255, 255));
        AssertColor(png, 320, 120, White);

        // backdrop: red inverted to cyan, white to black, untouched outside the rectangle.
        AssertColor(png, 390, 140, new Color(0, 255, 255, 255));
        AssertColor(png, 420, 140, Black);
        AssertColor(png, 420, 110, White);
        AssertColor(png, 370, 140, Red);
    }
}
