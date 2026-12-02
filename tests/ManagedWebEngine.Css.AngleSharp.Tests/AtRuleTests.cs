using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>@supports, @layer and Media Queries 4 (#1146).</summary>
public sealed class AtRuleTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);

    [Theory]
    [InlineData("(display: flex)", true)]
    [InlineData("(display: frob)", false)]
    [InlineData("(display: grid)", false)]
    [InlineData("(frob: 1px)", false)]
    [InlineData("(color: red !important)", false)]
    [InlineData("(margin: 1px 2px)", true)]
    [InlineData("not (display: frob)", true)]
    [InlineData("not (display: flex)", false)]
    [InlineData("(display: flex) and (color: red)", true)]
    [InlineData("(display: flex) and (display: frob)", false)]
    [InlineData("(display: frob) or (color: red)", true)]
    [InlineData("(display: frob) or (frob: 1)", false)]
    [InlineData("(display: flex) and (not (display: frob))", true)]
    [InlineData("((display: frob) or (display: block)) and (color: red)", true)]
    [InlineData("(display: flex) and (color: red) or (width: 1px)", false)]
    [InlineData("selector(a > b)", true)]
    [InlineData("selector(p:frobnicate)", false)]
    [InlineData("not selector(p:frobnicate)", true)]
    [InlineData("frob(display: flex)", false)]
    public void Supports_condition_forms(string condition, bool applies)
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@supports " + condition + " { p { color: red } }");

        Assert.Equal(applies ? Red : Black, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Supports_keeps_its_rules_in_document_order()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("p { color: blue } @supports (display: flex) { p { color: red } } @supports (display: flex) { @media screen { p { background-color: red } } }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
        Assert.Equal(Red, StyledDocument.Of(p).BackgroundColor);
    }

    [Fact]
    public void Later_layer_beats_earlier_layer_whatever_the_specificity()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        page.Style("@layer base { #i { color: blue } } @layer theme { p { color: red } }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Layer_statement_fixes_the_order_before_the_blocks()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@layer theme, base; @layer base { p { color: blue } } @layer theme { p { color: red } }");

        Assert.Equal(Blue, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Unlayered_rules_beat_every_layer()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        page.Style("p { color: red } @layer a { #i { color: blue } } @layer { #i { background-color: blue } } p { background-color: red }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
        Assert.Equal(Red, StyledDocument.Of(p).BackgroundColor);
    }

    [Fact]
    public void Important_reverses_the_layer_order()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@layer a, b; @layer a { p { color: red !important } } @layer b { p { color: blue !important } } p { color: green !important }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Important_in_a_layer_still_beats_normal_unlayered()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@layer a { p { color: red !important } } p { color: blue }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Nested_layers_come_before_the_rules_of_their_parent_layer()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        var q = page.Add("div");
        page.Style("@layer a { p { color: red } @layer inner { p { color: blue } } } @layer a.inner { div { color: red } } @layer b { div { color: green } }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
        Assert.Equal(Green, StyledDocument.Of(q).Color);
    }

    [Fact]
    public void Dotted_name_reopens_the_nested_layer()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@layer a.x, a.y; @layer a { @layer y { p { color: red } } @layer x { p { color: blue } } }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Anonymous_layers_are_separate_and_in_order()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        page.Style("@layer { #i { color: blue } } @layer { p { color: red } }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Style_attribute_beats_layers_and_unlayered_rules()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("style", "color: red"));
        page.Style("@layer a { p { color: blue } } p { color: green }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Layered_import_target_ranks_below_unlayered_rules()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "i"));
        var parser = new AngleSharpCssParser();
        var options = new CssParseOptions(page.Document.Url, CssOrigin.Author);
        var target = parser.ParseStyleSheet("#i { color: blue }", options);
        var importing = parser.ParseStyleSheet("@import url(base.css) layer(base); p { color: red }", options);
        var import = Assert.IsType<ImportRule>(importing.Rules[0]);
        var engine = new AngleSharpStyleEngine(parser);

        // Core does this for a layered @import: the target's rules go into a layer block.
        engine.SetStyleSheets(page.Document, [target with { Rules = [new LayerBlockRule(import.LayerName, target.Rules)] }, importing]);
        engine.UpdateStyles(page.Document, StyledDocument.Environment);

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Theory]
    [InlineData("(width >= 800px)", true)]
    [InlineData("(width > 800px)", false)]
    [InlineData("(width < 801px)", true)]
    [InlineData("(width <= 799px)", false)]
    [InlineData("(width = 800px)", true)]
    [InlineData("(600px < width)", true)]
    [InlineData("(800px < width)", false)]
    [InlineData("(400px <= width <= 800px)", true)]
    [InlineData("(400px <= width < 800px)", false)]
    [InlineData("(500px < height < 700px)", true)]
    [InlineData("(width >= 50em)", true)]
    [InlineData("(width >= 51em)", false)]
    [InlineData("(min-width: 800px)", true)]
    [InlineData("(max-width: 799px)", false)]
    [InlineData("(width)", true)]
    public void Width_and_height_with_ranges(string query, bool applies) => AssertMedia(query, applies);

    [Theory]
    [InlineData("(orientation: landscape)", true)]
    [InlineData("(orientation: portrait)", false)]
    [InlineData("(aspect-ratio: 4/3)", true)]
    [InlineData("(aspect-ratio: 16/9)", false)]
    [InlineData("(min-aspect-ratio: 1/1)", true)]
    [InlineData("(max-aspect-ratio: 1/1)", false)]
    [InlineData("(aspect-ratio > 1)", true)]
    [InlineData("(16/9 <= aspect-ratio)", false)]
    [InlineData("(resolution: 1dppx)", true)]
    [InlineData("(resolution: 1x)", true)]
    [InlineData("(resolution: 96dpi)", true)]
    [InlineData("(min-resolution: 2dppx)", false)]
    [InlineData("(resolution < 1.5x)", true)]
    [InlineData("(prefers-color-scheme: light)", true)]
    [InlineData("(prefers-color-scheme: dark)", false)]
    [InlineData("(prefers-reduced-motion: no-preference)", true)]
    [InlineData("(prefers-reduced-motion: reduce)", false)]
    [InlineData("(prefers-reduced-motion)", false)]
    [InlineData("(hover: hover)", true)]
    [InlineData("(hover: none)", false)]
    [InlineData("(hover)", true)]
    [InlineData("(pointer: fine)", true)]
    [InlineData("(pointer: coarse)", false)]
    [InlineData("(pointer: none)", false)]
    [InlineData("(any-hover: hover)", true)]
    [InlineData("(any-pointer: fine)", true)]
    [InlineData("(any-pointer: coarse)", false)]
    [InlineData("(frob: 1)", false)]
    public void Media_features(string query, bool applies) => AssertMedia(query, applies);

    [Theory]
    [InlineData("screen", true)]
    [InlineData("print", false)]
    [InlineData("only screen and (hover: hover)", true)]
    [InlineData("not print", true)]
    [InlineData("not screen", false)]
    [InlineData("not (hover: none)", true)]
    [InlineData("not all and (pointer: coarse)", true)]
    [InlineData("print, (pointer: fine)", true)]
    [InlineData("print, (pointer: coarse)", false)]
    [InlineData("(width >= calc(1px)), screen", true)]
    [InlineData("screen and (width >= 600px) and (hover: hover)", true)]
    [InlineData("screen and (width >= 600px) and (hover: none)", false)]
    public void Media_types_not_only_and_comma_lists(string query, bool applies) => AssertMedia(query, applies);

    [Fact]
    public void Resolution_follows_the_device_scale()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@media (min-resolution: 2dppx) { p { color: red } }", StyledDocument.Environment with { DevicePixelRatio = 2 });

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Media_features_are_re_evaluated_on_resize()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(
            "@media (width < 600px) { p { color: red } } @media (orientation: portrait) { p { background-color: blue } } @media (aspect-ratio < 1/1) { p { border-top: 1px solid } }",
            new CssParseOptions(page.Document.Url, CssOrigin.Author))]);

        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Black, StyledDocument.Of(p).Color);
        Assert.NotEqual(Blue, StyledDocument.Of(p).BackgroundColor);
        Assert.Equal(0, StyledDocument.Of(p).BorderTopWidth);

        engine.UpdateStyles(page.Document, StyledDocument.Environment with { ViewportCssPx = new Size(400, 700) });
        Assert.Equal(Red, StyledDocument.Of(p).Color);
        Assert.Equal(Blue, StyledDocument.Of(p).BackgroundColor);
        Assert.Equal(1, StyledDocument.Of(p).BorderTopWidth);

        engine.UpdateStyles(page.Document, StyledDocument.Environment);
        Assert.Equal(Black, StyledDocument.Of(p).Color);
    }

    private static void AssertMedia(string query, bool applies)
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@media " + query + " { p { color: red } }");

        Assert.Equal(applies ? Red : Black, StyledDocument.Of(p).Color);
    }
}
