using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>clip-path with the basic shapes and the mask properties (CSS Masking 1): parsing and computing.</summary>
public sealed class MaskingTests
{
    private static readonly LengthPercentage Zero = new(0, false);

    private static LengthPercentage Px(float value) => new(value, false);

    private static LengthPercentage Percent(float value) => new(value, true);

    [Fact]
    public void Clip_path_shapes_compute_with_their_reference_box()
    {
        var circle = StyledDocument.Declarations("clip-path: circle(2em at right 20% top) padding-box").ClipPath!;
        Assert.Equal(ShapeBox.PaddingBox, circle.Box);
        Assert.Equal(new CircleShape(new ShapeRadius(ShapeRadiusKind.Length, Px(32)), Percent(80), Percent(0)), circle.Shape);

        var ellipse = StyledDocument.Declarations("clip-path: ellipse()").ClipPath!;
        Assert.Equal(ShapeBox.BorderBox, ellipse.Box);
        Assert.Equal(new EllipseShape(new ShapeRadius(ShapeRadiusKind.ClosestSide, default), new ShapeRadius(ShapeRadiusKind.ClosestSide, default),
            Percent(50), Percent(50)), ellipse.Shape);

        var polygon = Assert.IsType<PolygonShape>(StyledDocument.Declarations("clip-path: polygon(evenodd, 0 0, 100% 0, 50% 10px)").ClipPath!.Shape);
        Assert.Equal(ShapeFillRule.EvenOdd, polygon.FillRule);
        Assert.Equal([new ShapePoint(Zero, Zero), new ShapePoint(Percent(100), Zero), new ShapePoint(Percent(50), Px(10))], polygon.Points);

        Assert.Equal(new PathShape(ShapeFillRule.NonZero, "M0 0 L10 0 L5 8 Z"),
            StyledDocument.Declarations("-webkit-clip-path: path('M0 0 L10 0 L5 8 Z')").ClipPath!.Shape);
        Assert.Equal(new ClipPath(null, ShapeBox.ContentBox), StyledDocument.Declarations("clip-path: content-box").ClipPath);
        Assert.Equal(new ClipPath(null, ShapeBox.BorderBox), StyledDocument.Declarations("clip-path: fill-box").ClipPath);
        Assert.Null(StyledDocument.Declarations("clip-path: none").ClipPath);
    }

    [Fact]
    public void Inset_rect_and_xywh_compute_to_inset_with_radii()
    {
        var inset = Assert.IsType<InsetShape>(StyledDocument.Declarations("clip-path: inset(10px 5% round 4px / 8px)").ClipPath!.Shape);
        Assert.Equal((Px(10), Percent(5), Px(10), Percent(5)), (inset.Top, inset.Right, inset.Bottom, inset.Left));
        Assert.Equal(new CornerRadius(Px(4), Px(8)), inset.TopLeft);
        Assert.Equal(new CornerRadius(Px(4), Px(8)), inset.BottomRight);

        // rect(top right bottom left): right and bottom from the far edges; auto is the edge itself.
        var rect = Assert.IsType<InsetShape>(StyledDocument.Declarations("clip-path: rect(10% 80% auto auto)").ClipPath!.Shape);
        Assert.Equal((Percent(10), Percent(20), Percent(0), Percent(0)), (rect.Top, rect.Right, rect.Bottom, rect.Left));

        // xywh(x y w h): right = 100% - x - w as a calc(), resolved at layout.
        var xywh = Assert.IsType<InsetShape>(StyledDocument.Declarations("clip-path: xywh(10px 20px 50% 30px round 5px)").ClipPath!.Shape);
        Assert.Equal(Px(20), xywh.Top);
        Assert.Equal(Px(10), xywh.Left);
        Assert.Equal(200 - 10 - 100, xywh.Right.Resolve(200));
        Assert.Equal(100 - 20 - 30, xywh.Bottom.Resolve(100));
        Assert.Equal(new CornerRadius(Px(5), Px(5)), xywh.TopRight);
    }

    [Theory]
    [InlineData("clip-path: circle(-10px)")]
    [InlineData("clip-path: ellipse(10px)")]
    [InlineData("clip-path: polygon(10px)")]
    [InlineData("clip-path: inset(1px 2px 3px 4px 5px)")]
    [InlineData("clip-path: xywh(0 0 -1px 10px)")]
    [InlineData("clip-path: star(10px)")]
    [InlineData("clip-path: url(#clip)")]
    [InlineData("clip-path: circle() circle()")]
    public void Invalid_clip_paths_are_dropped(string declaration)
    {
        Assert.Null(StyledDocument.Declarations(declaration).ClipPath);
    }

    [Fact]
    public void Mask_shorthand_sets_every_longhand_of_every_layer()
    {
        var layers = StyledDocument.Declarations(
            "mask: url(icon.svg) no-repeat center / contain luminance, linear-gradient(black, transparent) content-box no-clip subtract").MaskLayers;

        Assert.Equal(2, layers.Count);
        var icon = layers[0];
        Assert.Equal("https://example.test/icon.svg", Assert.IsType<UrlImage>(icon.Image).Url.ToString());
        Assert.Equal(BackgroundRepeat.NoRepeat, icon.Repeat);
        Assert.Equal((Percent(50), Percent(50)), (icon.PositionX, icon.PositionY));
        Assert.Equal(BackgroundSizeKind.Contain, icon.Size.Kind);
        Assert.Equal(MaskMode.Luminance, icon.Mode);
        Assert.Equal((MaskBox.BorderBox, MaskBox.BorderBox), (icon.Origin, icon.Clip));
        Assert.Equal(MaskComposite.Add, icon.Composite);

        var fade = layers[1];
        Assert.IsType<Gradient>(fade.Image);
        Assert.Equal((MaskBox.ContentBox, MaskBox.NoClip), (fade.Origin, fade.Clip));
        Assert.Equal(MaskComposite.Subtract, fade.Composite);
        Assert.Equal(MaskMode.MatchSource, fade.Mode);
        Assert.Equal(BackgroundRepeat.Repeat, fade.Repeat);
    }

    [Fact]
    public void Mask_longhands_and_webkit_aliases_repeat_their_lists()
    {
        var style = StyledDocument.Declarations(
            "-webkit-mask-image: url(a.png), url(b.png), url(c.png); -webkit-mask-size: 10px 20px, cover; mask-repeat: repeat-x;"
            + " mask-position: right 10% bottom, 5px 6px; -webkit-mask-composite: source-in; mask-mode: alpha; -webkit-mask-clip: padding-box;"
            + " mask-origin: content-box");

        Assert.True(style.HasMask);
        var layers = style.MaskLayers;
        Assert.Equal(3, layers.Count);
        Assert.Equal(new BackgroundSize(BackgroundSizeKind.Explicit, new LengthPercentageAuto(10, LengthKind.Length), new LengthPercentageAuto(20, LengthKind.Length)),
            layers[0].Size);
        Assert.Equal(BackgroundSizeKind.Cover, layers[1].Size.Kind);
        Assert.Equal(layers[0].Size, layers[2].Size);
        Assert.All(layers, layer => Assert.Equal(BackgroundRepeat.RepeatX, layer.Repeat));
        Assert.Equal((Percent(90), Percent(100)), (layers[0].PositionX, layers[0].PositionY));
        Assert.Equal((Px(5), Px(6)), (layers[1].PositionX, layers[1].PositionY));
        Assert.Equal((Percent(90), Percent(100)), (layers[2].PositionX, layers[2].PositionY));
        Assert.All(layers, layer => Assert.Equal(MaskComposite.Intersect, layer.Composite));
        Assert.All(layers, layer => Assert.Equal(MaskMode.Alpha, layer.Mode));
        Assert.All(layers, layer => Assert.Equal(MaskBox.PaddingBox, layer.Clip));
        Assert.All(layers, layer => Assert.Equal(MaskBox.ContentBox, layer.Origin));
    }

    [Fact]
    public void Without_a_mask_image_the_element_is_not_masked()
    {
        Assert.False(ComputedStyle.Initial.HasMask);
        Assert.False(StyledDocument.Declarations("mask-size: 10px; mask-repeat: no-repeat").HasMask);
        Assert.False(StyledDocument.Declarations("mask: none").HasMask);
        // The unprefixed composite does not take the old WebKit names.
        Assert.Equal(MaskComposite.Add, StyledDocument.Declarations("mask-image: url(a.png); mask-composite: xor").MaskLayers[0].Composite);
    }
}
