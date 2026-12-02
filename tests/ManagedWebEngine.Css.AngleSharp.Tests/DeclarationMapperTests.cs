using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class DeclarationMapperTests
{
    private static readonly Url Base = Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException();

    [Theory]
    [InlineData("repeat", Keyword.Repeat)]
    [InlineData("no-repeat", Keyword.NoRepeat)]
    [InlineData("repeat-x", Keyword.RepeatX)]
    [InlineData("repeat-y", Keyword.RepeatY)]
    public void Background_repeat_is_one_declaration(string text, Keyword keyword)
    {
        Assert.Equal(new CssKeyword(keyword), Value("background-repeat: " + text, PropertyId.BackgroundRepeat));
    }

    [Fact]
    public void Overflow_with_two_values_sets_x_and_y()
    {
        var declarations = Parse("overflow: hidden visible");

        Assert.Equal(new CssKeyword(Keyword.Hidden), declarations.Single(d => d.Property == PropertyId.OverflowX).Value);
        Assert.Equal(new CssKeyword(Keyword.Visible), declarations.Single(d => d.Property == PropertyId.OverflowY).Value);
    }

    [Fact]
    public void Content_string_and_none()
    {
        Assert.Equal(new CssString("» "), Value("content: \"» \"", PropertyId.Content));
        Assert.Equal(new CssKeyword(Keyword.None), Value("content: none", PropertyId.Content));
    }

    [Fact]
    public void Z_index_is_an_integer_or_auto()
    {
        Assert.Equal(new CssInteger(5), Value("z-index: 5", PropertyId.ZIndex));
        Assert.Equal(new CssKeyword(Keyword.Auto), Value("z-index: auto", PropertyId.ZIndex));
    }

    [Fact]
    public void Unitless_non_zero_length_is_dropped()
    {
        Assert.DoesNotContain(Parse("width: 10"), d => d.Property == PropertyId.Width);
    }

    [Fact]
    public void Font_shorthand_expands_to_size_family_and_line_height()
    {
        var declarations = Parse("font: italic bold 12pt/20px Georgia, serif");

        Assert.Equal(new CssKeyword(Keyword.Italic), declarations.Single(d => d.Property == PropertyId.FontStyle).Value);
        Assert.Equal(new CssKeyword(Keyword.Bold), declarations.Single(d => d.Property == PropertyId.FontWeight).Value);
        Assert.Equal(new CssLength(12, LengthUnit.Pt), declarations.Single(d => d.Property == PropertyId.FontSize).Value);
        Assert.Equal(new CssLength(20, LengthUnit.Px), declarations.Single(d => d.Property == PropertyId.LineHeight).Value);
        Assert.IsType<CssList>(declarations.Single(d => d.Property == PropertyId.FontFamily).Value);
    }

    [Fact]
    public void Numeric_font_weight_and_text_decoration_color()
    {
        var declarations = Parse("font-weight: 700; text-decoration: underline dotted red");

        Assert.Equal(new CssNumber(700), declarations.Single(d => d.Property == PropertyId.FontWeight).Value);
        Assert.Equal(new CssKeyword(Keyword.Dotted), declarations.Single(d => d.Property == PropertyId.TextDecorationStyle).Value);
        Assert.Equal(new CssColorValue(new Color(255, 0, 0, 255)), declarations.Single(d => d.Property == PropertyId.TextDecorationColor).Value);
    }

    [Fact]
    public void Gradient_background_image_is_kept()
    {
        Assert.IsType<CssGradient>(Assert.Single(Parse("background-image: linear-gradient(red, blue)"), d => d.Property == PropertyId.BackgroundImage).Value);
    }

    private static IReadOnlyList<Declaration> Parse(string text) =>
        new AngleSharpCssParser().ParseDeclarations(text, new CssParseOptions(Base, CssOrigin.Author)).Declarations;

    private static CssValue Value(string text, PropertyId property) => Parse(text).Last(d => d.Property == property).Value;
}
