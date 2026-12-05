using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>CSS Shadow Parts (#1306): ::part() from outside a shadow tree, exportparts across nested hosts, the cascade.</summary>
public sealed class PartTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    // document > x-toolbar#bar (shadow: x-button#button exportparts=... (shadow: span part=label icon, b part=badge)).
    private sealed record Page(StyledDocument Styled, Element Toolbar, ShadowRoot ToolbarRoot, Element Button, ShadowRoot ButtonRoot,
        Element Label, Element Badge, AngleSharpStyleEngine Engine, AngleSharpCssParser Parser);

    private static Page Build(string? exportParts)
    {
        var styled = new StyledDocument();
        var toolbar = styled.Add("x-toolbar", ("id", "bar"));
        var toolbarRoot = toolbar.AttachShadow(ShadowRootMode.Open);
        var button = styled.Document.CreateElement("x-button");
        button.SetAttribute("id", "button");
        if (exportParts is not null)
        {
            button.SetAttribute("exportparts", exportParts);
        }

        toolbarRoot.AppendChild(button);
        var buttonRoot = button.AttachShadow(ShadowRootMode.Open);
        var label = styled.Document.CreateElement("span");
        label.SetAttribute("part", "label icon");
        buttonRoot.AppendChild(label);
        var badge = styled.Document.CreateElement("b");
        badge.SetAttribute("part", "badge");
        buttonRoot.AppendChild(badge);
        var parser = new AngleSharpCssParser();
        return new Page(styled, toolbar, toolbarRoot, button, buttonRoot, label, badge, new AngleSharpStyleEngine(parser), parser);
    }

    private static StyleSheet Sheet(Page page, string css)
    {
        Url.TryParse("https://example.test/page.html", null, out var url);
        return page.Parser.ParseStyleSheet(css, new CssParseOptions(url!, CssOrigin.Author));
    }

    private static void Style(Page page, string documentCss, string toolbarCss = "", string buttonCss = "")
    {
        page.Engine.SetStyleSheets(page.Styled.Document, [Sheet(page, documentCss)]);
        page.Engine.SetShadowStyleSheets(page.ToolbarRoot, [Sheet(page, toolbarCss)]);
        page.Engine.SetShadowStyleSheets(page.ButtonRoot, [Sheet(page, buttonCss)]);
        page.Engine.UpdateStyles(page.Styled.Document, StyledDocument.Environment);
    }

    [Fact]
    public void Part_parses_its_names_and_the_pseudo_classes_and_pseudo_element_after_it()
    {
        var selector = Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse("x-button::part(label icon):hover::before")).Selectors);

        Assert.Equal(["label", "icon"], Assert.IsType<PartSelector>(selector.Part).Names);
        Assert.Equal(PseudoClass.Hover, Assert.Single(selector.Part.PseudoClasses).Kind);
        Assert.Equal(PseudoElement.Before, selector.PseudoElement);
        Assert.Equal([new TypeSelector(null, "x-button")], Assert.Single(selector.Compounds).Simple);
        // ::part() counts as a pseudo-element, :hover as a pseudo-class, ::before as another pseudo-element.
        Assert.Equal(new Specificity(0, 1, 3), selector.Specificity);
    }

    [Theory]
    [InlineData("::part(label)")]
    [InlineData("x-toolbar x-button::part(Label)")]
    [InlineData("#button::part(label):nth-child(1)")]
    public void Valid_part_selectors_parse(string text) =>
        Assert.NotNull(Assert.Single(Assert.IsType<SelectorList>(SelectorMapper.Parse(text)).Selectors).Part);

    [Theory]
    [InlineData("::part()")]
    [InlineData("::part(label) span")]
    [InlineData("::part(label).x")]
    [InlineData("::part(label)::part(icon)")]
    [InlineData("::part(label, icon)")]
    public void Invalid_part_selectors_drop_the_selector(string text) => Assert.Null(SelectorMapper.Parse(text));

    [Fact]
    public void The_part_selector_text_is_kept_for_the_inspector()
    {
        var page = Build(null);
        var rule = Assert.IsType<StyleRule>(Assert.Single(Sheet(page, "x-button::part(label):hover { color: red }").Rules));
        Assert.Equal("x-button::part(label):hover", rule.SelectorText);
    }

    [Fact]
    public void Part_rules_of_the_host_tree_match_elements_with_all_named_parts()
    {
        var page = Build(null);
        Style(page, string.Empty, "x-button::part(label) { color: green } #button::part(icon label) { font-weight: 700 } x-button::part(label badge) { color: red }");

        Assert.Equal(Green, StyledDocument.Of(page.Label).Color);
        Assert.Equal(700, StyledDocument.Of(page.Label).FontWeight);
        Assert.NotEqual(Red, StyledDocument.Of(page.Badge).Color);
        // Part names are case-sensitive, and a normal selector never reaches into the shadow tree.
        Style(page, string.Empty, "x-button::part(Label) { color: red } x-button span { color: red }");
        Assert.NotEqual(Red, StyledDocument.Of(page.Label).Color);
    }

    [Fact]
    public void Parts_reach_only_one_tree_out_without_exportparts()
    {
        var page = Build(null);
        Style(page, "x-toolbar::part(label) { color: red } ::part(label) { color: red }");
        Assert.NotEqual(Red, StyledDocument.Of(page.Label).Color);
    }

    [Theory]
    [InlineData("label", "x-toolbar::part(label) { color: green }")]
    [InlineData("label: button-label", "x-toolbar::part(button-label) { color: green } x-toolbar::part(label) { background-color: red }")]
    [InlineData("badge, label : text", "#bar::part(text) { color: green }")]
    public void Exportparts_forwards_parts_across_two_levels_with_and_without_renaming(string exportParts, string documentCss)
    {
        var page = Build(exportParts);
        Style(page, documentCss);

        Assert.Equal(Green, StyledDocument.Of(page.Label).Color);
        Assert.NotEqual(Red, StyledDocument.Of(page.Label).BackgroundColor);
    }

    [Fact]
    public void A_changed_exportparts_attribute_restyles_the_parts()
    {
        var page = Build(null);
        Style(page, "x-toolbar::part(label) { color: green }");
        Assert.NotEqual(Green, StyledDocument.Of(page.Label).Color);

        page.Button.SetAttribute("exportparts", "label");
        page.Engine.UpdateStyles(page.Styled.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(page.Label).Color);
    }

    [Fact]
    public void Outer_part_rules_win_over_inner_rules_and_inner_important_rules_win_over_outer_important_ones()
    {
        var page = Build("label");
        Style(page,
            "x-toolbar::part(label) { color: green; background-color: red !important }",
            "x-button::part(label) { color: red }",
            "#x, span[part] { color: red; background-color: blue !important } :host::part(label) { color: red }");

        // The document beats the toolbar's tree and the button's own tree although its selector is less specific.
        Assert.Equal(Green, StyledDocument.Of(page.Label).Color);
        Assert.Equal(Blue, StyledDocument.Of(page.Label).BackgroundColor);
    }

    [Fact]
    public void Host_part_matches_the_parts_of_the_own_shadow_tree()
    {
        var page = Build(null);
        Style(page, string.Empty, buttonCss: ":host::part(badge) { color: green }");
        Assert.Equal(Green, StyledDocument.Of(page.Badge).Color);
    }

    [Fact]
    public void Pseudo_classes_after_part_test_the_part_and_structural_ones_never_match()
    {
        var page = Build(null);
        Style(page, string.Empty,
            "x-button::part(label):hover { color: green } x-button::part(label):first-child { background-color: red } "
            + "x-button::part(badge):not(:hover) { color: blue } x-button::part(label)::before { content: 'x'; color: blue }");

        Assert.NotEqual(Green, StyledDocument.Of(page.Label).Color);
        Assert.Equal(Blue, StyledDocument.Of(page.Badge).Color);
        Assert.NotEqual(Red, StyledDocument.Of(page.Label).BackgroundColor);
        Assert.Equal(Blue, ElementStyle.Of(page.Label)!.Before!.Color);

        page.Label.SetState(ElementState.Hover, on: true);
        page.Engine.UpdateStyles(page.Styled.Document, StyledDocument.Environment);
        Assert.Equal(Green, StyledDocument.Of(page.Label).Color);
    }

    [Fact]
    public void Exportparts_exposes_a_pseudo_element_as_a_part()
    {
        var page = Build(null);
        page.Badge.SetAttribute("exportparts", "::before: badge-before");
        Style(page, string.Empty, "x-button::part(badge-before) { content: 'new'; color: green }");

        Assert.Equal(Green, ElementStyle.Of(page.Badge)!.Before!.Color);
        Assert.NotEqual(Green, StyledDocument.Of(page.Badge).Color);
    }

    [Fact]
    public void Exportparts_mappings_skip_invalid_entries()
    {
        Assert.Equal([("a", "a"), ("b", "c"), ("::before", "d")],
            AngleSharpStyleEngine.PartMappings("a, b : c, , e:, f g, ::before: d, ::after"));
    }
}
