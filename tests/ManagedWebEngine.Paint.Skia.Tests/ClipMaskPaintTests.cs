using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using static ManagedWebEngine.Paint.Skia.Tests.PaintFixture;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>Path clips and masks (clip-path, mask-image) rendered to PNG, probed at chosen pixels.</summary>
public sealed class ClipMaskPaintTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Clear = new(0, 0, 0, 0);

    [Fact]
    public void Path_clip_is_anti_aliased_and_masks_fade_tile_and_use_alpha_images()
    {
        // A 4x1 image with alpha (as a decoded PNG): the left two pixels opaque, the right two transparent, tiled as 20x20 mask tiles.
        var halfImage = new ImageId(99);
        var images = new HalfTransparentImage(halfImage, new Bitmap(4, 1, 16, [255, 0, 0, 255, 255, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0]));
        var circle = new PaintPath(
        [
            new PathMoveTo(new Point(90, 50)),
            new PathArcTo(new Size(40, 40), 0, false, true, new Point(10, 50)),
            new PathArcTo(new Size(40, 40), 0, false, true, new Point(90, 50)),
            new PathClose(),
        ], PaintFillRule.NonZero);
        var fade = new MaskLayerPaint(new DrawGradient(new Rect(100, 0, 100, 100), new Rect(100, 0, 100, 100), TileRepeat.None,
            new GradientPaint(GradientPaintKind.Linear, [new(0, Blue), new(1, Clear)], false) { Start = new Point(0, 0), End = new Point(0, 100) }),
            MaskLayerMode.Alpha, MaskCompositeMode.Add);
        var tiles = new MaskLayerPaint(new DrawImageTiled(halfImage, new Rect(200, 0, 100, 100), new Rect(200, 0, 20, 20), TileRepeat.Both),
            MaskLayerMode.Alpha, MaskCompositeMode.Add);
        var list = new DisplayList(
        [
            new PushPathClip(circle), new FillRect(new Rect(0, 0, 100, 100), Red), new PopClip(),
            new PushMask([fade]), new FillRect(new Rect(100, 0, 100, 100), Red), new PopMask(),
            new PushMask([tiles]), new FillRect(new Rect(200, 0, 100, 100), Red), new PopMask(),
        ], new Size(300, 100));

        using var png = RenderToPng("clip-and-mask", list, 1, images);

        // The circle: filled inside, empty in the corners, a partly covered pixel on its edge.
        AssertColor(png, 50, 50, Red);
        AssertColor(png, 5, 5, Clear, tolerance: 0);
        var edge = png.GetPixel(50, 10);
        Assert.InRange(edge.Alpha, 1, 254);

        // The fade: opaque at the top, half way in the middle, gone at the bottom.
        AssertColor(png, 150, 1, Red, tolerance: 8);
        Assert.InRange(png.GetPixel(150, 50).Alpha, 110, 145);
        Assert.InRange(png.GetPixel(150, 98).Alpha, 0, 8);

        // The tiled alpha image: the left half of each 20 px tile kept, the right half masked away.
        AssertColor(png, 203, 50, Red);
        AssertColor(png, 213, 50, Clear, tolerance: 0);
        AssertColor(png, 223, 50, Red);
    }

    private sealed class HalfTransparentImage(ImageId id, Bitmap bitmap) : IPaintResources
    {
        public FontFace GetFont(FontFaceId font) => Fonts.Face;

        public Bitmap GetImage(ImageId image) => image == id ? bitmap : throw new KeyNotFoundException();
    }
}
