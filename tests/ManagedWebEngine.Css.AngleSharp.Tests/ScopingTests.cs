using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>The scoping cascade (CSS Scoping 3): shadow tree sheets, :host, :host(), :host-context(), ::slotted(), inheritance along the flat tree.</summary>
public sealed class ScopingTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    private static (StyledDocument Page, Element Host, ShadowRoot Root, Element Inner, Element Slotted, SlotElement Slot) Card()
    {
        var page = new StyledDocument();
        var wrapper = page.Add("section", ("class", "theme"));
        var host = page.Add(wrapper, "x-card", ("id", "card"));
        var slotted = page.Add(host, "p", ("class", "note"));
        var root = host.AttachShadow(ShadowRootMode.Open);
        var inner = page.Document.CreateElement("h2");
        root.AppendChild(inner);
        var slot = (SlotElement)page.Document.CreateElement("slot");
        root.AppendChild(slot);
        return (page, host, root, inner, slotted, slot);
    }

    private static void Style(StyledDocument page, ShadowRoot root, string documentCss, string shadowCss)
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        Url.TryParse("https://example.test/page.html", null, out var url);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(documentCss, new CssParseOptions(url!, CssOrigin.Author))]);
        engine.SetShadowStyleSheets(root, [parser.ParseStyleSheet(shadowCss, new CssParseOptions(url!, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
    }

    [Fact]
    public void Document_rules_stay_out_of_the_shadow_tree_and_shadow_rules_stay_in_it()
    {
        var (page, host, root, inner, slotted, _) = Card();
        Style(page, root, "h2 { color: red } p { color: green }", "h2 { color: blue } p { color: red }");

        Assert.Equal(Blue, StyledDocument.Of(inner).Color);
        // The slotted p is in the document's tree: the shadow tree's p rule does not reach it.
        Assert.Equal(Green, StyledDocument.Of(slotted).Color);
        Assert.Equal(DisplayOutside.Contents, StyledDocument.Of((Element)root.LastChild!).Display.Outside);
        Assert.Equal(DisplayOutside.Inline, StyledDocument.Of(host).Display.Outside);
    }

    [Fact]
    public void Every_change_inside_a_shadow_tree_restyles_not_only_the_first()
    {
        var (page, _, root, inner, _, _) = Card();
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        Url.TryParse("https://example.test/page.html", null, out var url);
        engine.SetShadowStyleSheets(root, [parser.ParseStyleSheet(".a { color: green } .b { color: blue } .c span { color: red }",
            new CssParseOptions(url!, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        inner.SetAttribute("class", "a");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(inner).Color);

        inner.SetAttribute("class", "b");
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Blue, StyledDocument.Of(inner).Color);

        // A child inserted into a nested element of the shadow tree (a re-render) gets its style too.
        inner.SetAttribute("class", "c");
        var span = page.Document.CreateElement("span");
        inner.AppendChild(span);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Red, StyledDocument.Of(span).Color);
    }

    [Theory]
    [InlineData(":host { color: green }", true)]
    [InlineData(":host(#card) { color: green }", true)]
    [InlineData(":host(.other) { color: green }", false)]
    [InlineData(":host-context(.theme) { color: green }", true)]
    [InlineData(":host-context(.dark) { color: green }", false)]
    [InlineData("x-card { color: green }", false)]
    public void Host_selectors_match_the_host_from_its_shadow_tree(string shadowCss, bool matches)
    {
        var (page, host, root, _, _, _) = Card();
        Style(page, root, string.Empty, shadowCss);
        Assert.Equal(matches, StyledDocument.Of(host).Color == Green);
    }

    [Fact]
    public void Host_and_descendant_rules_combine_across_the_shadow_boundary()
    {
        var (page, _, root, inner, _, _) = Card();
        Style(page, root, string.Empty, ":host(#card) h2 { color: green } :host(.x) h2 { color: red }");
        Assert.Equal(Green, StyledDocument.Of(inner).Color);
    }

    [Fact]
    public void Slotted_rules_style_slotted_elements_and_inheritance_follows_the_flat_tree()
    {
        var (page, _, root, _, slotted, _) = Card();
        Style(page, root, string.Empty, "slot { color: blue; font-size: 30px } ::slotted(.note) { font-weight: 700 }");
        var style = StyledDocument.Of(slotted);
        Assert.Equal(Blue, style.Color);
        Assert.Equal(30, style.FontSize);
        Assert.Equal(700, style.FontWeight);
    }

    [Fact]
    public void Outer_normal_rules_win_over_host_and_slotted_rules_and_inner_important_rules_win_over_outer_ones()
    {
        var (page, host, root, _, slotted, _) = Card();
        Style(page, root, "x-card { color: green } .note { color: green } x-card { background-color: red !important }",
            ":host { color: red; background-color: blue !important } ::slotted(*) { color: red }");
        Assert.Equal(Green, StyledDocument.Of(host).Color);
        Assert.Equal(Green, StyledDocument.Of(slotted).Color);
        Assert.Equal(Blue, StyledDocument.Of(host).BackgroundColor);
    }

    [Fact]
    public void The_slotted_selector_text_is_kept_for_the_inspector()
    {
        var sheet = new AngleSharpCssParser().ParseStyleSheet("slot::slotted(p.note) { color: red }",
            new CssParseOptions(Url.TryParse("https://example.test/", null, out var url) ? url! : null!, CssOrigin.Author));
        var rule = Assert.IsType<StyleRule>(Assert.Single(sheet.Rules));
        Assert.Equal("slot::slotted(p.note)", rule.SelectorText);
        Assert.NotNull(Assert.Single(rule.Selectors.Selectors).Slotted);
    }
}
