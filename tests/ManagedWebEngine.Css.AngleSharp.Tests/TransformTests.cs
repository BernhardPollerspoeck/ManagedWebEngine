using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>transform, transform-origin and the individual properties translate, rotate and scale: parsing and computing.</summary>
public sealed class TransformTests
{
    private static readonly Url Base = Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException();

    [Fact]
    public void Transform_parses_into_functions_with_their_arguments()
    {
        var list = Assert.IsType<CssList>(Value("transform: translate(-50%, -50%) rotate(0.25turn) scale(1.5)", PropertyId.Transform));

        var functions = list.Items.Cast<CssFunction>().ToList();
        Assert.Equal(["translate", "rotate", "scale"], functions.Select(f => f.Name));
        Assert.Equal([new CssPercentage(-50), new CssPercentage(-50)], functions[0].Arguments);
        Assert.Equal([new CssAngle(0.25f, AngleUnit.Turn)], functions[1].Arguments);
        Assert.Equal([new CssNumber(1.5f)], functions[2].Arguments);
    }

    [Fact]
    public void Single_function_and_none()
    {
        var function = Assert.IsType<CssFunction>(Value("transform: skewX(10grad)", PropertyId.Transform));
        Assert.Equal("skewx", function.Name);
        Assert.Equal([new CssAngle(10, AngleUnit.Grad)], function.Arguments);
        Assert.Equal(new CssKeyword(Keyword.None), Value("transform: none", PropertyId.Transform));
    }

    [Theory]
    [InlineData("transform: rotate(45)")]
    [InlineData("transform: translate3d(1px, 2px, 3%)")]
    [InlineData("transform: perspective(-100px)")]
    [InlineData("transform: matrix(1, 0, 0, 1, 10)")]
    [InlineData("transform: matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0)")]
    [InlineData("transform: rotate3d(1, 0, 0)")]
    [InlineData("transform: scale(2px)")]
    [InlineData("rotate: w 45deg")]
    [InlineData("translate: 1px 2px 3%")]
    [InlineData("scale: 1 2 3 4")]
    [InlineData("transform-style: preserve")]
    [InlineData("backface-visibility: collapse")]
    [InlineData("perspective: -10px")]
    public void Unsupported_or_invalid_transforms_are_dropped(string declaration)
    {
        Assert.Empty(Parse(declaration));
    }

    [Fact]
    public void Functions_compute_to_px_and_degrees()
    {
        var style = StyledDocument.Declarations(
            "transform: translate(2em, 10%) translateY(0) scale(2) scaleX(0.5) rotate(1rad) skew(10deg, 100grad) skewY(0.5turn) matrix(1, 2, 3, 4, 5, 6)");

        Assert.Equal<TransformFunction>(
        [
            new TranslateTransform(new LengthPercentage(32, false), new LengthPercentage(10, true)),
            new TranslateTransform(new LengthPercentage(0, false), new LengthPercentage(0, false)),
            new ScaleTransform(2, 2),
            new ScaleTransform(0.5f, 1),
            new RotateTransform(180 / MathF.PI),
            new SkewTransform(10, 90),
            new SkewTransform(0, 180),
            new MatrixTransform(1, 2, 3, 4, 5, 6),
        ], style.Transform);
    }

    [Fact]
    public void Transform_is_not_inherited_and_none_is_empty()
    {
        var page = new StyledDocument();
        var parent = page.Add("div", ("id", "p"));
        var child = page.Add(parent, "span");
        page.Style("#p { transform: rotate(10deg) } span { transform: none }");

        Assert.Equal([new RotateTransform(10)], StyledDocument.Of(parent).Transform);
        Assert.Empty(StyledDocument.Of(child).Transform);
        Assert.False(StyledDocument.Of(child).HasTransform);
        Assert.Equal(StyledDocument.Of(parent), StyledDocument.Of(parent) with { Transform = [new RotateTransform(10)] });
    }

    [Theory]
    [InlineData("left top", 0f, true, 0f, true)]
    [InlineData("top left", 0f, true, 0f, true)]
    [InlineData("bottom", 50f, true, 100f, true)]
    [InlineData("right", 100f, true, 50f, true)]
    [InlineData("center", 50f, true, 50f, true)]
    [InlineData("10px 20%", 10f, false, 20f, true)]
    [InlineData("1em bottom", 16f, false, 100f, true)]
    [InlineData("1px 2px 3px", 1f, false, 2f, false)]
    public void Transform_origin_computes_keywords_lengths_and_percentages(string text, float x, bool xPercent, float y, bool yPercent)
    {
        var style = StyledDocument.Declarations("transform-origin: " + text);

        Assert.Equal(new LengthPercentage(x, xPercent), style.TransformOriginX);
        Assert.Equal(new LengthPercentage(y, yPercent), style.TransformOriginY);
    }

    [Fact]
    public void Transform_origin_is_centred_initially()
    {
        Assert.Equal(new LengthPercentage(50, true), ComputedStyle.Initial.TransformOriginX);
        Assert.Equal(new LengthPercentage(50, true), ComputedStyle.Initial.TransformOriginY);
    }

    [Fact]
    public void Individual_translate_rotate_and_scale()
    {
        var style = StyledDocument.Declarations("translate: 10px 50%; rotate: 0.5turn; scale: 2 3");

        Assert.Equal(new TranslateTransform(new LengthPercentage(10, false), new LengthPercentage(50, true)), style.Translate);
        Assert.Equal(new RotateTransform(180), style.Rotate);
        Assert.Equal(new ScaleTransform(2, 3), style.Scale);
        Assert.True(style.HasTransform);

        var single = StyledDocument.Declarations("translate: 1em; scale: 150%; rotate: none");
        Assert.Equal(new TranslateTransform(new LengthPercentage(16, false), new LengthPercentage(0, false)), single.Translate);
        Assert.Equal(new ScaleTransform(1.5f, 1.5f), single.Scale);
        Assert.Null(single.Rotate);
    }

    [Fact]
    public void Functions_3D_compute_to_px_and_degrees()
    {
        var style = StyledDocument.Declarations(
            "transform: translate3d(1em, 10%, 5px) translateZ(0) scale3d(1, 2, 3) scaleZ(4) rotate3d(0, 1, 0, 0.5turn) rotateX(90deg) "
            + "rotateY(1rad) rotateZ(45deg) perspective(400px) matrix3d(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -0.01, 5, 6, 7, 1)");

        Assert.Equal<TransformFunction>(
        [
            new TranslateTransform(new LengthPercentage(16, false), new LengthPercentage(10, true), 5),
            new TranslateTransform(new LengthPercentage(0, false), new LengthPercentage(0, false), 0),
            new ScaleTransform(1, 2, 3),
            new ScaleTransform(1, 1, 4),
            new RotateTransform(180, 0, 1, 0),
            new RotateTransform(90, 1, 0, 0),
            new RotateTransform(180 / MathF.PI, 0, 1, 0),
            new RotateTransform(45),
            new PerspectiveTransform(400),
            new Matrix3DTransform([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -0.01f, 5, 6, 7, 1]),
        ], style.Transform);
    }

    [Fact]
    public void Properties_3D_compute()
    {
        var style = StyledDocument.Declarations(
            "perspective: 50em; perspective-origin: left 25%; transform-style: preserve-3d; backface-visibility: hidden; transform-origin: 1px 2px 3px");

        Assert.Equal(800, style.Perspective);
        Assert.Equal(new LengthPercentage(0, true), style.PerspectiveOriginX);
        Assert.Equal(new LengthPercentage(25, true), style.PerspectiveOriginY);
        Assert.Equal(TransformStyle.Preserve3D, style.TransformStyle);
        Assert.Equal(BackfaceVisibility.Hidden, style.BackfaceVisibility);
        Assert.Equal(3, style.TransformOriginZ);

        var initial = StyledDocument.Declarations("perspective: none");
        Assert.Null(initial.Perspective);
        Assert.Equal(new LengthPercentage(50, true), initial.PerspectiveOriginX);
        Assert.Equal(TransformStyle.Flat, initial.TransformStyle);
        Assert.Equal(BackfaceVisibility.Visible, initial.BackfaceVisibility);
    }

    [Fact]
    public void Individual_properties_with_3D_values()
    {
        var style = StyledDocument.Declarations("translate: 10px 20% 30px; rotate: y 0.25turn; scale: 1 2 3");

        Assert.Equal(new TranslateTransform(new LengthPercentage(10, false), new LengthPercentage(20, true), 30), style.Translate);
        Assert.Equal(new RotateTransform(90, 0, 1, 0), style.Rotate);
        Assert.Equal(new ScaleTransform(1, 2, 3), style.Scale);

        Assert.Equal(new RotateTransform(45, 1, 1, 0), StyledDocument.Declarations("rotate: 45deg 1 1 0").Rotate);
        Assert.Equal(new RotateTransform(30, 1, 0, 0), StyledDocument.Declarations("rotate: x 30deg").Rotate);
    }

    private static IReadOnlyList<Declaration> Parse(string text) =>
        new AngleSharpCssParser().ParseDeclarations(text, new CssParseOptions(Base, CssOrigin.Author)).Declarations;

    private static CssValue Value(string text, PropertyId property) => Parse(text).Last(d => d.Property == property).Value;
}
