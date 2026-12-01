using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>box-shadow and text-shadow: parsing into specified values and computing them to px and resolved colours.</summary>
public sealed class ShadowTests
{
    private static readonly Url Base = Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException();
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    [Fact]
    public void Box_shadow_list_with_inset_and_colours_is_one_declaration()
    {
        var value = Value("box-shadow: inset 0 0 0 2px red, 1px 2px rgba(0, 0, 0, 0.5)", PropertyId.BoxShadow);

        Assert.Equal(new CssList(
        [
            new CssList([new CssKeyword(Keyword.Inset), Px(0), Px(0), Px(0), Px(2), new CssColorValue(Red)], ListSeparator.Space),
            new CssList([Px(1), Px(2), new CssColorValue(new Color(0, 0, 0, 128))], ListSeparator.Space),
        ], ListSeparator.Comma), value, new CssListComparer());
    }

    [Fact]
    public void Missing_colour_is_currentcolor_and_none_is_a_keyword()
    {
        var shadow = Assert.IsType<CssList>(Assert.Single(Assert.IsType<CssList>(Value("text-shadow: 1px 1em", PropertyId.TextShadow)).Items));

        Assert.Equal(new CssKeyword(Keyword.CurrentColor), shadow.Items[^1]);
        Assert.Equal(new CssLength(1, LengthUnit.Em), shadow.Items[1]);
        Assert.Equal(new CssKeyword(Keyword.None), Value("box-shadow: none", PropertyId.BoxShadow));
    }

    [Theory]
    [InlineData("box-shadow: 1px")]
    [InlineData("box-shadow: red")]
    [InlineData("box-shadow: 1px 1px 1px 1px 1px")]
    [InlineData("text-shadow: 1px 1px 1px 1px")]
    [InlineData("text-shadow: inset 1px 1px")]
    public void Invalid_shadows_are_dropped(string declaration)
    {
        Assert.DoesNotContain(Parse(declaration), d => d.Property is PropertyId.BoxShadow or PropertyId.TextShadow);
    }

    [Fact]
    public void Several_box_shadows_compute_to_px_in_order()
    {
        var style = StyledDocument.Declarations("font-size: 20px; color: blue; box-shadow: 1px 2px 3px 4px red, inset -1em 0.5em, 0 0 2px");

        Assert.Equal(
        [
            new Shadow(1, 2, 3, 4, Red, false),
            new Shadow(-20, 10, 0, 0, Blue, true, true),
            new Shadow(0, 0, 2, 0, Blue, false, true),
        ], style.BoxShadow);
    }

    [Fact]
    public void Initial_shadows_are_empty_and_none_resets_them()
    {
        Assert.Empty(ComputedStyle.Initial.BoxShadow);
        Assert.Empty(ComputedStyle.Initial.TextShadow);
        Assert.Empty(StyledDocument.Declarations("box-shadow: 1px 1px red; box-shadow: none").BoxShadow);
    }

    [Fact]
    public void Text_shadow_is_inherited_box_shadow_is_not()
    {
        var page = new StyledDocument();
        var outer = page.Add("div");
        var inner = page.Add(outer, "span");
        page.Style("div { color: red; text-shadow: 2px 2px 4px, 1px 1px green; box-shadow: 1px 1px black } span { color: blue }");

        Assert.Equal([new Shadow(2, 2, 4, 0, Red, false, true), new Shadow(1, 1, 0, 0, new Color(0, 128, 0, 255), false)],
            StyledDocument.Of(outer).TextShadow);
        Assert.Empty(StyledDocument.Of(inner).BoxShadow);
        Assert.Equal([new Shadow(1, 1, 0, 0, Black, false)], StyledDocument.Of(outer).BoxShadow);
    }

    [Theory]
    [InlineData("text-shadow: 1px 1px")]
    [InlineData("text-shadow: 1px 1px currentcolor")]
    public void Currentcolor_in_an_inherited_text_shadow_is_the_child_colour(string shadow)
    {
        var page = new StyledDocument();
        var heading = page.Add("h1");
        var link = page.Add(heading, "a");
        page.Style("h1 { color: red; " + shadow + " } a { color: blue }");

        // currentcolor computes to itself and inherits as the keyword (CSS Color 4, §6.4); a given colour inherits as it is.
        Assert.Equal([new Shadow(1, 1, 0, 0, Red, false, true)], StyledDocument.Of(heading).TextShadow);
        Assert.Equal([new Shadow(1, 1, 0, 0, Blue, false, true)], StyledDocument.Of(link).TextShadow);
    }

    [Fact]
    public void Box_shadow_inherit_copies_the_parent()
    {
        var page = new StyledDocument();
        var outer = page.Add("div");
        var inner = page.Add(outer, "p");
        page.Style("div { color: red; box-shadow: 0 1px 2px blue, inset 3px 3px } p { color: black; box-shadow: inherit }");

        Assert.Equal([new Shadow(0, 1, 2, 0, Blue, false), new Shadow(3, 3, 0, 0, Black, true, true)], StyledDocument.Of(inner).BoxShadow);
    }

    [Fact]
    public void Equal_shadow_lists_make_equal_styles()
    {
        var first = ComputedStyle.Initial with { BoxShadow = [new Shadow(1, 1, 0, 0, Red, false)] };
        var second = ComputedStyle.Initial with { BoxShadow = [new Shadow(1, 1, 0, 0, Red, false)] };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, ComputedStyle.Initial);
    }

    private static CssLength Px(float value) => new(value, LengthUnit.Px);

    private static IReadOnlyList<Declaration> Parse(string text) =>
        new AngleSharpCssParser().ParseDeclarations(text, new CssParseOptions(Base, CssOrigin.Author)).Declarations;

    private static CssValue Value(string text, PropertyId property) => Parse(text).Last(d => d.Property == property).Value;

    /// <summary>CssList compares its items by reference; this compares them by value, nested lists included.</summary>
    private sealed class CssListComparer : IEqualityComparer<CssValue>
    {
        public bool Equals(CssValue? x, CssValue? y) => (x, y) switch
        {
            (CssList a, CssList b) => a.Separator == b.Separator && a.Items.Count == b.Items.Count
                && a.Items.Zip(b.Items).All(pair => Equals(pair.First, pair.Second)),
            _ => Equals<CssValue>(x, y),
        };

        public int GetHashCode(CssValue obj) => 0;

        private static bool Equals<T>(T? x, T? y) => EqualityComparer<T>.Default.Equals(x, y);
    }
}
