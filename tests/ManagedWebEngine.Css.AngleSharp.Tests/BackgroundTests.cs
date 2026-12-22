using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>Gradients, layer lists and the background shorthand: parsed declarations and computed layers.</summary>
public sealed class BackgroundTests
{
    private static readonly Url Base = Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException();
    private static readonly CssColorValue Red = new(new Color(255, 0, 0, 255));
    private static readonly CssColorValue Blue = new(new Color(0, 0, 255, 255));

    [Fact]
    public void Linear_gradient_to_a_side_with_positioned_stop()
    {
        var gradient = Gradient("linear-gradient(to right, red 10%, blue)");

        Assert.Equal(new CssGradient(GradientKind.Linear, false, [new(Red, new CssPercentage(10)), new(Blue, null)]) { Angle = 90 }, gradient);
    }

    [Theory]
    [InlineData("linear-gradient(45deg, red, blue)", 45)]
    [InlineData("linear-gradient(0.5turn, red, blue)", 180)]
    [InlineData("linear-gradient(red, blue)", 180)]
    [InlineData("linear-gradient(to top, red, blue)", 0)]
    public void Linear_gradient_angles(string text, float angle)
    {
        Assert.Equal(angle, Gradient(text).Angle, 3);
    }

    [Fact]
    public void Radial_gradient_with_shape_size_position_and_hint()
    {
        var gradient = Gradient("radial-gradient(circle closest-side at 10px 20px, red, 30%, blue)");

        Assert.Equal(new CssGradient(GradientKind.Radial, false, [new(Red, null), new(null, new CssPercentage(30)), new(Blue, null)])
        {
            Shape = RadialShape.Circle,
            Extent = RadialExtent.ClosestSide,
            CenterX = new CssLength(10, LengthUnit.Px),
            CenterY = new CssLength(20, LengthUnit.Px),
        }, gradient);
    }

    [Fact]
    public void Radial_gradient_with_explicit_ellipse_and_keyword_position()
    {
        var gradient = Gradient("radial-gradient(50px 30px at right top, red, blue)");

        Assert.Equal(RadialShape.Ellipse, gradient.Shape);
        Assert.Equal(RadialExtent.Explicit, gradient.Extent);
        Assert.Equal(new CssLength(50, LengthUnit.Px), gradient.SizeX);
        Assert.Equal(new CssLength(30, LengthUnit.Px), gradient.SizeY);
        Assert.Equal(new CssPercentage(100), gradient.CenterX);
        Assert.Equal(new CssPercentage(0), gradient.CenterY);
    }

    [Fact]
    public void Default_radial_gradient_is_a_farthest_corner_ellipse_in_the_centre()
    {
        var gradient = Gradient("radial-gradient(red, blue)");

        Assert.Equal((RadialShape.Ellipse, RadialExtent.FarthestCorner), (gradient.Shape, gradient.Extent));
        Assert.Equal(new CssPercentage(50), gradient.CenterX);
    }

    [Fact]
    public void Conic_gradient_from_and_at_with_angle_stops_as_percentages()
    {
        var gradient = Gradient("conic-gradient(from 45deg at 30% 40%, red 90deg, blue)");

        Assert.Equal(new CssGradient(GradientKind.Conic, false, [new(Red, new CssPercentage(25)), new(Blue, null)])
        {
            Angle = 45,
            CenterX = new CssPercentage(30),
            CenterY = new CssPercentage(40),
        }, gradient);
    }

    [Theory]
    [InlineData("repeating-linear-gradient(red 0 10px, blue 10px 20px)", GradientKind.Linear)]
    [InlineData("repeating-radial-gradient(circle, red 0 5px, blue 5px 10px)", GradientKind.Radial)]
    [InlineData("repeating-conic-gradient(red 0 25%, blue 0 50%)", GradientKind.Conic)]
    public void Repeating_gradients_split_double_positions_into_two_stops(string text, GradientKind kind)
    {
        var gradient = Gradient(text);

        Assert.True(gradient.Repeating);
        Assert.Equal(kind, gradient.Kind);
        Assert.Equal(4, gradient.Stops.Count);
    }

    [Fact]
    public void Layer_lists_keep_one_value_per_layer()
    {
        var declarations = Parse("background-image: url(a.png), linear-gradient(red, blue); background-clip: padding-box, text; background-attachment: fixed");

        var images = Assert.IsType<CssList>(Value(declarations, PropertyId.BackgroundImage));
        Assert.Equal(ListSeparator.Comma, images.Separator);
        Assert.IsType<CssUrl>(images.Items[0]);
        Assert.IsType<CssGradient>(images.Items[1]);
        Assert.Equal([new CssKeyword(Keyword.PaddingBox), new CssKeyword(Keyword.Text)], Assert.IsType<CssList>(Value(declarations, PropertyId.BackgroundClip)).Items);
        Assert.Equal(new CssKeyword(Keyword.Fixed), Value(declarations, PropertyId.BackgroundAttachment));
    }

    [Fact]
    public void Shorthand_with_all_parts_computes_two_layers()
    {
        var style = StyledDocument.Declarations(
            "background: url(a.png) no-repeat 10px 20px / cover, linear-gradient(45deg, red, blue 50px) padding-box content-box fixed #fff");

        Assert.Equal(new Color(255, 255, 255, 255), style.BackgroundColor);
        Assert.Equal(2, style.BackgroundLayers.Count);
        var top = style.BackgroundLayers[0];
        Assert.IsType<UrlImage>(top.Image);
        Assert.Equal(BackgroundRepeat.NoRepeat, top.Repeat);
        Assert.Equal(new LengthPercentage(10, false), top.PositionX);
        Assert.Equal(new LengthPercentage(20, false), top.PositionY);
        Assert.Equal(BackgroundSizeKind.Cover, top.Size.Kind);
        Assert.Equal((BackgroundBox.BorderBox, BackgroundBox.PaddingBox, BackgroundAttachment.Scroll), (top.Clip, top.Origin, top.Attachment));
        var bottom = style.BackgroundLayers[1];
        var gradient = Assert.IsType<Gradient>(bottom.Image);
        Assert.Equal(45, gradient.Angle);
        Assert.Equal([new GradientStop(new Color(255, 0, 0, 255), null), new GradientStop(new Color(0, 0, 255, 255), new LengthPercentage(50, false))], gradient.Stops);
        Assert.Equal(BackgroundRepeat.Repeat, bottom.Repeat);
        Assert.Equal((new LengthPercentage(0, true), new LengthPercentage(0, true)), (bottom.PositionX, bottom.PositionY));
        Assert.Equal((BackgroundBox.ContentBox, BackgroundBox.PaddingBox, BackgroundAttachment.Fixed), (bottom.Clip, bottom.Origin, bottom.Attachment));
    }

    [Fact]
    public void Shorthand_with_comments_in_the_value_keeps_its_parts()
    {
        // Acid2's chin (#1483): comments between the parts, and a "/*" inside a string or url() that is no comment.
        var style = StyledDocument.Declarations(
            "background: yellow url(a.png) /* a 64x64 red square */ no-repeat fixed /* shouldn't be visible */");

        Assert.Equal(new Color(255, 255, 0, 255), style.BackgroundColor);
        var layer = Assert.Single(style.BackgroundLayers);
        Assert.Equal("https://example.test/a.png", Assert.IsType<UrlImage>(layer.Image).Url.Href);
        Assert.Equal((BackgroundRepeat.NoRepeat, BackgroundAttachment.Fixed), (layer.Repeat, layer.Attachment));

        var quoted = Assert.Single(StyledDocument.Declarations("background: url(\"b/*c*/.png\")").BackgroundLayers);
        Assert.Equal("https://example.test/b/*c*/.png", Assert.IsType<UrlImage>(quoted.Image).Url.Href);
    }

    [Fact]
    public void Shorthand_positions_belong_to_their_own_layer()
    {
        var style = StyledDocument.Declarations("background: url(a.png) left top no-repeat, url(b.png) right bottom / 20px auto no-repeat");

        var (a, b) = (style.BackgroundLayers[0], style.BackgroundLayers[1]);
        Assert.Equal((new LengthPercentage(0, true), new LengthPercentage(0, true)), (a.PositionX, a.PositionY));
        Assert.Equal((new LengthPercentage(100, true), new LengthPercentage(100, true)), (b.PositionX, b.PositionY));
        Assert.Equal(BackgroundSizeKind.Auto, a.Size.Kind);
        Assert.Equal(new BackgroundSize(BackgroundSizeKind.Explicit, new LengthPercentageAuto(20, LengthKind.Length), new LengthPercentageAuto(0, LengthKind.Auto)), b.Size);
    }

    [Theory]
    [InlineData("center", 50, 50)]
    [InlineData("top", 50, 0)]
    [InlineData("bottom 10% right", 100, 90)]
    [InlineData("left 15px top 20%", 15, 20)]
    [InlineData("right 25% bottom 10%", 75, 90)]
    public void Shorthand_positions_of_one_to_four_values(string position, float x, float y)
    {
        var layer = Assert.Single(StyledDocument.Declarations("background: url(a.png) " + position + " no-repeat").BackgroundLayers);

        Assert.Equal(x, layer.PositionX.Value);
        Assert.Equal(y, layer.PositionY.Value);
    }

    [Fact]
    public void One_box_in_the_shorthand_sets_origin_and_clip_two_set_each()
    {
        var style = StyledDocument.Declarations("background: url(a.png) content-box, linear-gradient(red, blue) padding-box border-box");

        Assert.Equal((BackgroundBox.ContentBox, BackgroundBox.ContentBox), (style.BackgroundLayers[0].Origin, style.BackgroundLayers[0].Clip));
        Assert.Equal((BackgroundBox.PaddingBox, BackgroundBox.BorderBox), (style.BackgroundLayers[1].Origin, style.BackgroundLayers[1].Clip));
    }

    [Fact]
    public void Text_clip_and_currentcolor_in_the_shorthand()
    {
        var style = StyledDocument.Declarations("color: rgb(0, 128, 0); background: linear-gradient(currentcolor, hsl(240, 100%, 50%)) text");

        var layer = Assert.Single(style.BackgroundLayers);
        Assert.Equal((BackgroundBox.Text, BackgroundBox.PaddingBox), (layer.Clip, layer.Origin));
        var gradient = Assert.IsType<Gradient>(layer.Image);
        Assert.Equal(new Color(0, 128, 0, 255), gradient.Stops[0].Color);
        Assert.Equal(new Color(0, 0, 255, 255), gradient.Stops[1].Color);
        Assert.Equal(default, style.BackgroundColor);
    }

    [Fact]
    public void Shorthand_resets_omitted_longhands_and_wide_keywords_reach_every_longhand()
    {
        var declarations = Parse("background-repeat: no-repeat; background: red");

        Assert.Equal(new CssKeyword(Keyword.Repeat), declarations.Last(d => d.Property == PropertyId.BackgroundRepeat).Value);
        Assert.Equal(Red, Value(declarations, PropertyId.BackgroundColor));
        Assert.Equal(9, Parse("background: inherit").Count(d => d.Value is CssWideKeyword { Value: WideKeyword.Inherit }));
    }

    [Theory]
    [InlineData("background: url(a.png) red, url(b.png)")]
    [InlineData("background: url(a.png) url(b.png)")]
    [InlineData("background: text padding-box")]
    [InlineData("background: center / cover contain")]
    public void Invalid_shorthands_are_dropped(string text)
    {
        Assert.DoesNotContain(Parse(text), d => d.Property is PropertyId.BackgroundImage or PropertyId.BackgroundColor);
    }

    [Theory]
    [InlineData("linear-gradient(to top right, red, blue)", GradientCorner.TopRight)]
    [InlineData("linear-gradient(to left bottom, red, blue)", GradientCorner.BottomLeft)]
    [InlineData("linear-gradient(to right, red, blue)", GradientCorner.None)]
    public void Corner_directions_are_kept_for_paint_time(string text, GradientCorner corner)
    {
        Assert.Equal(corner, Gradient(text).Corner);
    }

    [Theory]
    [InlineData("conic-gradient(red 25%, blue 0)")]
    [InlineData("repeating-conic-gradient(red 0 25%, blue 0 50%)")]
    [InlineData("conic-gradient(at 10% 20%, red, blue)")]
    public void Conic_gradients_without_from_start_at_the_top(string text)
    {
        Assert.Equal(0, Gradient(text).Angle);
    }

    [Fact]
    public void Shorter_lists_repeat_to_the_number_of_images()
    {
        var style = StyledDocument.Declarations(
            "background-image: url(a.png), url(b.png), url(c.png); background-repeat: no-repeat, repeat-x; background-origin: content-box");

        Assert.Equal([BackgroundRepeat.NoRepeat, BackgroundRepeat.RepeatX, BackgroundRepeat.NoRepeat], style.BackgroundLayers.Select(l => l.Repeat));
        Assert.All(style.BackgroundLayers, layer => Assert.Equal(BackgroundBox.ContentBox, layer.Origin));
    }

    [Fact]
    public void Gradient_lengths_compute_to_px()
    {
        var style = StyledDocument.Declarations("font-size: 10px; background-image: radial-gradient(2em 50% at 1em 0, rgb(0, 128, 0) 2em, blue)");

        var gradient = Assert.IsType<Gradient>(Assert.Single(style.BackgroundLayers).Image);
        Assert.Equal(new GradientStop(new Color(0, 128, 0, 255), new LengthPercentage(20, false)), gradient.Stops[0]);
        Assert.Equal((new LengthPercentage(20, false), new LengthPercentage(50, true)), (gradient.SizeX, gradient.SizeY));
        Assert.Equal((new LengthPercentage(10, false), new LengthPercentage(0, false)), (gradient.CenterX, gradient.CenterY));
    }

    [Fact]
    public void Background_clip_text_and_initial_layer()
    {
        Assert.Equal(BackgroundBox.Text, Assert.Single(StyledDocument.Declarations("background-clip: text").BackgroundLayers).Clip);
        Assert.Equal(BackgroundLayer.Initial, Assert.Single(StyledDocument.Declarations("background: red").BackgroundLayers));
    }

    [Theory]
    [InlineData("linear-gradient(red, 10%)")]
    [InlineData("linear-gradient(10%, red, blue)")]
    [InlineData("radial-gradient(circle 10%, red, blue)")]
    [InlineData("radial-gradient(farthest-corner 10px 20px, red, blue)")]
    [InlineData("radial-gradient(closest-side 10px, red, blue)")]
    [InlineData("linear-gradient(to top bottom, red, blue)")]
    public void Invalid_gradients_drop_the_declaration(string text)
    {
        Assert.DoesNotContain(Parse("background-image: " + text), d => d.Property == PropertyId.BackgroundImage && d.Value is CssGradient or CssList);
    }

    private static CssGradient Gradient(string text) =>
        Assert.IsType<CssGradient>(Value(Parse("background-image: " + text), PropertyId.BackgroundImage));

    private static CssValue Value(IReadOnlyList<Declaration> declarations, PropertyId property) =>
        Assert.Single(declarations, d => d.Property == property).Value;

    private static IReadOnlyList<Declaration> Parse(string text) =>
        new AngleSharpCssParser().ParseDeclarations(text, new CssParseOptions(Base, CssOrigin.Author)).Declarations;
}
