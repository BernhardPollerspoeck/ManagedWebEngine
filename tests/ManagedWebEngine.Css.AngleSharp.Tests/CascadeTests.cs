using ManagedWebEngine.Dom;
using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class CascadeTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Black = new(0, 0, 0, 255);

    [Theory]
    [InlineData("div p", true)]
    [InlineData("body > p", false)]
    [InlineData("div > p", true)]
    [InlineData("h2 + p", true)]
    [InlineData("h1 ~ p", true)]
    [InlineData("h1 + p", false)]
    [InlineData("p:first-child", false)]
    [InlineData("p:last-child", true)]
    [InlineData("p:nth-child(3)", true)]
    [InlineData("p:nth-child(2n+1)", true)]
    [InlineData("p:nth-child(even)", false)]
    [InlineData("p:not(.other)", true)]
    [InlineData("p:not(.x)", false)]
    [InlineData("[data-v]", true)]
    [InlineData("[data-v=one]", true)]
    [InlineData("[data-v^=o]", true)]
    [InlineData("[lang|=en]", true)]
    [InlineData("[class~=x]", true)]
    [InlineData("P.X", false)]
    [InlineData("P.x", true)]
    [InlineData(":root p", true)]
    [InlineData("p:hover", false)]
    public void Selector_matching_on_the_own_dom(string selector, bool matches)
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        page.Add(div, "h1");
        page.Add(div, "h2");
        var p = page.Add(div, "p", ("class", "x"), ("data-v", "one"), ("lang", "en-GB"));
        page.Style(selector + " { color: red }");

        Assert.Equal(matches ? Red : Black, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Visited_never_matches_and_link_does()
    {
        var page = new StyledDocument();
        var a = page.Add("a", ("href", "https://example.test/"));
        page.Style("a:visited { color: red } a:link { background-color: red }");

        Assert.NotEqual(Red, StyledDocument.Of(a).Color);
        Assert.Equal(Red, StyledDocument.Of(a).BackgroundColor);
    }

    [Fact]
    public void Specificity_ids_over_classes_over_types()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"), ("class", "a b"));
        page.Style("#i { color: red } .a.b.a { color: blue } body p { color: green }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Important_author_declaration_beats_a_normal_author_declaration_of_higher_specificity()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        page.Style("p { color: red !important } #i { color: blue }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Important_user_agent_declaration_beats_important_author_declaration()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document,
        [
            parser.ParseStyleSheet("p { color: red !important; background-color: red }", new CssParseOptions(page.Document.Url, CssOrigin.UserAgent)),
            parser.ParseStyleSheet("#i { color: blue !important; background-color: blue }", new CssParseOptions(page.Document.Url, CssOrigin.Author)),
        ]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Red, StyledDocument.Of(p).Color);
        Assert.Equal(new Color(0, 0, 255, 255), StyledDocument.Of(p).BackgroundColor);
    }

    [Fact]
    public void Background_currentcolor_uses_the_computed_color_whatever_the_declaration_order()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("class", "x"));
        var q = page.Add("div", ("class", "x"));
        page.Style("p { background-color: currentcolor; color: red } .x { color: red } div { background-color: currentcolor }");

        Assert.Equal(Red, StyledDocument.Of(p).BackgroundColor);
        Assert.Equal(Red, StyledDocument.Of(q).BackgroundColor);
    }

    [Fact]
    public void Quirks_mode_matches_ids_and_classes_case_insensitively()
    {
        var page = new StyledDocument();
        page.Document.Mode = DocumentMode.Quirks;
        var byId = page.Add("p", ("id", "foo"));
        var byClass = page.Add("p", ("class", "Foo"));
        page.Style("#Foo { color: red } .foo { background-color: red }");

        Assert.Equal(Red, StyledDocument.Of(byId).Color);
        Assert.Equal(Red, StyledDocument.Of(byClass).BackgroundColor);
    }

    [Fact]
    public void Standards_mode_matches_ids_and_classes_case_sensitively()
    {
        var page = new StyledDocument();
        var byId = page.Add("p", ("id", "foo"));
        page.Style("#Foo { color: red }");

        Assert.Equal(Black, StyledDocument.Of(byId).Color);
    }

    [Fact]
    public void Inheritance_through_several_levels_and_explicit_inherit_of_a_non_inherited_property()
    {
        var page = new StyledDocument();
        var outer = page.Add("div");
        var middle = page.Add(outer, "div");
        var inner = page.Add(middle, "span");
        page.Style("div { border: 2px solid red } body { font-size: 20px; color: red } span { border-top-width: inherit; border-top-style: solid }");

        Assert.Equal(Red, StyledDocument.Of(inner).Color);
        Assert.Equal(20, StyledDocument.Of(inner).FontSize);
        Assert.Equal(2, StyledDocument.Of(inner).BorderTopWidth);
    }

    [Fact]
    public void Style_change_of_a_parent_reaches_children_through_inheritance()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var span = page.Add(div, "span");
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, []);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        div.SetAttribute("style", "color: red");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Red, StyledDocument.Of(span).Color);
    }
}
