using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>Container queries (#1242): container-type and container-name, @container conditions and the cq units.</summary>
public sealed class ContainerQueryTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    private readonly AngleSharpCssParser _parser = new();

    [Theory]
    [InlineData("container-type: inline-size", ContainerType.InlineSize, "")]
    [InlineData("container-type: size", ContainerType.Size, "")]
    [InlineData("container-type: frob", ContainerType.Normal, "")]
    [InlineData("container-name: card", ContainerType.Normal, "card")]
    [InlineData("container: card / inline-size", ContainerType.InlineSize, "card")]
    [InlineData("container: a b", ContainerType.Normal, "a b")]
    [InlineData("container: none", ContainerType.Normal, "")]
    [InlineData("container: card / size; container-name: none", ContainerType.Size, "")]
    public void Container_properties(string declarations, ContainerType type, string names)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(type, style.ContainerType);
        Assert.Equal(names, string.Join(' ', style.ContainerName));
    }

    [Theory]
    [InlineData("(min-width: 400px)", 500, 300, true)]
    [InlineData("(min-width: 400px)", 300, 300, false)]
    [InlineData("(width > 30em)", 500, 300, true)]
    [InlineData("(400px <= width <= 600px)", 500, 300, true)]
    [InlineData("(400px <= width <= 600px)", 700, 300, false)]
    [InlineData("(inline-size < 200px)", 100, 300, true)]
    [InlineData("(height >= 300px)", 500, 300, true)]
    [InlineData("(block-size < 300px)", 500, 300, false)]
    [InlineData("(aspect-ratio > 1)", 500, 300, true)]
    [InlineData("(orientation: portrait)", 500, 300, false)]
    [InlineData("(orientation: landscape)", 500, 300, true)]
    [InlineData("not (min-width: 400px)", 300, 300, true)]
    [InlineData("(min-width: 400px) and (min-height: 400px)", 500, 300, false)]
    [InlineData("(min-width: 400px) or (min-height: 400px)", 500, 300, true)]
    [InlineData("((min-width: 600px) or (orientation: landscape)) and (not (max-width: 100px))", 500, 300, true)]
    [InlineData("(min-width: 1px) and (min-height: 1px) or (min-width: 1px)", 500, 300, false)]
    [InlineData("(frob: 1px)", 500, 300, false)]
    public void Container_condition_forms(string condition, float width, float height, bool applies)
    {
        var (page, engine, container, child) = Page("@container " + condition + " { p { color: red } }", "size");
        Restyle(page, engine, container, new Size(width, height));

        Assert.Equal(applies ? Red : Black, StyledDocument.Of(child).Color);
    }

    [Fact]
    public void Inline_size_container_does_not_answer_block_axis_queries()
    {
        var (page, engine, container, child) = Page("@container (min-height: 1px) { p { color: red } }", "inline-size");
        Restyle(page, engine, container, new Size(500, 300));

        Assert.Equal(Black, StyledDocument.Of(child).Color);
    }

    [Fact]
    public void Container_rule_applies_only_once_the_size_is_known_and_follows_resizes()
    {
        var (page, engine, container, child) = Page("@container (min-width: 400px) { p { color: red } }", "inline-size");
        Assert.Equal(Black, StyledDocument.Of(child).Color);

        Restyle(page, engine, container, new Size(500, 0));
        Assert.Equal(Red, StyledDocument.Of(child).Color);

        Restyle(page, engine, container, new Size(300, 0));
        Assert.Equal(Black, StyledDocument.Of(child).Color);
    }

    [Fact]
    public void Container_itself_is_not_its_own_query_container()
    {
        var (page, engine, container, _) = Page("@container (min-width: 400px) { .c { color: red } }", "inline-size");
        Restyle(page, engine, container, new Size(500, 0));

        Assert.Equal(Black, StyledDocument.Of(container).Color);
    }

    [Fact]
    public void Named_query_finds_the_nearest_container_with_the_name()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("class", "outer"));
        var inner = page.Add(outer, "div", ("class", "inner"));
        var p = page.Add(inner, "p");
        var engine = new AngleSharpStyleEngine(_parser);
        engine.SetStyleSheets(page.Document, [Sheet(".outer { container: card / inline-size } .inner { container-type: inline-size } @container card (min-width: 400px) { p { color: red } }")]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        engine.SetContainerSizes(page.Document, new Dictionary<Element, Size> { [outer] = new(500, 0), [inner] = new(100, 0) });
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Query_containers_are_reported_and_sizes_restyle_only_when_something_depends_on_them()
    {
        var page = new StyledDocument();
        var c = page.Add("div", ("class", "c"));
        page.Add(c, "p");
        var engine = new AngleSharpStyleEngine(_parser);
        engine.SetStyleSheets(page.Document, [Sheet(".c { container-type: inline-size }")]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal([c], engine.GetQueryContainers(page.Document));
        Assert.False(engine.SetContainerSizes(page.Document, new Dictionary<Element, Size> { [c] = new(300, 0) }));
    }

    [Theory]
    [InlineData("width: 50cqw", 250)]
    [InlineData("width: 10cqi", 50)]
    [InlineData("width: 10cqh", 30)]
    [InlineData("width: 10cqb", 30)]
    [InlineData("width: 10cqmin", 30)]
    [InlineData("width: 10cqmax", 50)]
    [InlineData("width: calc(100cqw - 20px)", 480)]
    [InlineData("font-size: 4cqi; width: 1em", 20)]
    public void Cq_units_resolve_against_the_nearest_container(string declarations, float width)
    {
        var (page, engine, container, child) = Page("p { " + declarations + " }", "size");
        Restyle(page, engine, container, new Size(500, 300));

        Assert.Equal(width, StyledDocument.Of(child).Width.Value, 0.01f);
    }

    [Theory]
    [InlineData("width: 10cqw", 80)]
    [InlineData("width: 10cqh", 60)]
    [InlineData("width: 10cqmax", 80)]
    public void Cq_units_without_a_container_use_the_viewport(string declarations, float width)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(width, style.Width.Value, 0.01f);
    }

    [Fact]
    public void Height_units_skip_an_inline_size_container()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("class", "outer"));
        var inner = page.Add(outer, "div", ("class", "inner"));
        var p = page.Add(inner, "p");
        var engine = new AngleSharpStyleEngine(_parser);
        engine.SetStyleSheets(page.Document, [Sheet(".outer { container-type: size } .inner { container-type: inline-size } p { width: 10cqh; height: 10cqw }")]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.True(engine.SetContainerSizes(page.Document, new Dictionary<Element, Size> { [outer] = new(1000, 400), [inner] = new(200, 0) }));
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(40, StyledDocument.Of(p).Width.Value, 0.01f);
        Assert.Equal(20, StyledDocument.Of(p).Height.Value, 0.01f);
    }

    [Fact]
    public void Real_dynamic_viewport_units_stay_unsupported()
    {
        var style = StyledDocument.Declarations("width: 10px; width: 10dvw");

        Assert.Equal(10, style.Width.Value);
    }

    [Fact]
    public void Container_rule_nested_in_a_style_rule()
    {
        var (page, engine, container, child) = Page("p { @container (min-width: 400px) { color: red } }", "inline-size");
        Restyle(page, engine, container, new Size(500, 0));

        Assert.Equal(Red, StyledDocument.Of(child).Color);
    }

    [Fact]
    public void Parser_keeps_the_container_rule_with_name_and_condition()
    {
        var sheet = Sheet("@container card (min-width: 400px) and (orientation: landscape) { p { color: red } }");

        var rule = Assert.IsType<ContainerRule>(Assert.Single(sheet.Rules));
        Assert.Equal("card", rule.Name);
        var and = Assert.IsType<ContainerAnd>(rule.Condition);
        Assert.Equal(2, and.Conditions.Count);
        Assert.IsType<StyleRule>(Assert.Single(rule.Rules));
    }

    private (StyledDocument Page, AngleSharpStyleEngine Engine, Element Container, Element Child) Page(string css, string type)
    {
        var page = new StyledDocument();
        var container = page.Add("div", ("class", "c"));
        var child = page.Add(container, "p");
        var engine = new AngleSharpStyleEngine(_parser);
        engine.SetStyleSheets(page.Document, [Sheet(".c { container-type: " + type + " } " + css)]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        return (page, engine, container, child);
    }

    private static void Restyle(StyledDocument page, AngleSharpStyleEngine engine, Element container, Size size)
    {
        engine.SetContainerSizes(page.Document, new Dictionary<Element, Size> { [container] = size });
        engine.UpdateStyles(page.Document, StyledDocument.Environment);
    }

    private StyleSheet Sheet(string css) => _parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author));
}
