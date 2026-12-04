using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>CSS Nesting 1 (#1242): nested rules match and weigh like their expanded equivalents.</summary>
public sealed class NestingTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);

    [Theory]
    [InlineData("& .b", ":is(.a) .b")]
    [InlineData(".b", ":is(.a) .b")]
    [InlineData("> .b", ":is(.a) > .b")]
    [InlineData("~ .b, + .c", ":is(.a) ~ .b, :is(.a) + .c")]
    [InlineData(".x &", ".x :is(.a)")]
    [InlineData("&.y", ":is(.a).y")]
    [InlineData("& + &", ":is(.a) + :is(.a)")]
    [InlineData("div &", "div :is(.a)")]
    [InlineData("p", ":is(.a) p")]
    public void Resolve_replaces_the_nesting_selector_with_is_of_the_parent(string nested, string expected) =>
        Assert.Equal(expected, CssNesting.Resolve(nested, ".a"));

    [Fact]
    public void Flatten_returns_a_sheet_without_nesting_unchanged()
    {
        const string css = "p { color: red }\n@media (min-width: 1px) { .a { color: blue } }\n@font-face { font-family: x; src: url(a.woff) }";

        Assert.Same(css, CssNesting.Flatten(css));
    }

    [Fact]
    public void Flatten_keeps_rules_on_their_source_lines()
    {
        var flat = CssNesting.Flatten(".a {\n  color: red;\n  .b {\n    color: blue;\n  }\n}\n");
        var lines = flat.Split('\n');

        Assert.Contains(".a {", lines[0], StringComparison.Ordinal);
        Assert.Contains(":is(.a) .b", lines[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("&")]
    [InlineData("implicit")]
    [InlineData("combinator")]
    [InlineData("type")]
    public void Nested_rules_match_like_their_expanded_equivalents(string form)
    {
        var css = form switch
        {
            "&" => ".a { & .b { color: red } }",
            "implicit" => ".a { .b { color: red } }",
            "combinator" => ".a { > .b { color: red } }",
            _ => ".a { p { color: red } }",
        };
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        var b = page.Add(a, "p", ("class", "b"));
        var outside = page.Add("p", ("class", "b"));
        page.Style(css);

        Assert.Equal(Red, StyledDocument.Of(b).Color);
        Assert.Equal(Black, StyledDocument.Of(outside).Color);
        Assert.Equal(Black, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void Child_combinator_of_a_relative_selector_is_kept()
    {
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        var child = page.Add(a, "span", ("class", "b"));
        var wrapper = page.Add(a, "div");
        var grandchild = page.Add(wrapper, "span", ("class", "b"));
        page.Style(".a { > .b { color: red } }");

        Assert.Equal(Red, StyledDocument.Of(child).Color);
        Assert.Equal(Black, StyledDocument.Of(grandchild).Color);
    }

    [Fact]
    public void Nesting_selector_in_any_position_and_compound()
    {
        var page = new StyledDocument();
        var x = page.Add("section", ("class", "x"));
        var a = page.Add(x, "div", ("class", "a y"));
        var plain = page.Add("div", ("class", "a y"));
        page.Style(".a { .x &.y { color: red } }");

        Assert.Equal(Red, StyledDocument.Of(a).Color);
        Assert.Equal(Black, StyledDocument.Of(plain).Color);
    }

    [Fact]
    public void Declarations_keep_their_order_around_nested_rules()
    {
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        page.Style(".a { color: red; & { color: blue } color: green; }");

        Assert.Equal(Green, StyledDocument.Of(a).Color);
    }

    [Fact]
    public void Declarations_after_a_nested_rule_weigh_as_the_nesting_selector()
    {
        // The trailing declaration is a nested declarations rule, "& { color: red }": :is(#i, .a) weighs (1,0,0) and beats
        // div.a (0,1,1); so does the bare declaration inside the nested @media.
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        page.Style("#i, .a { .x { color: blue } color: red; @media screen { background-color: red } } div.a { color: blue; background-color: blue }");

        Assert.Equal(Red, StyledDocument.Of(a).Color);
        Assert.Equal(Red, StyledDocument.Of(a).BackgroundColor);
    }

    [Theory]
    [InlineData("p { color: red } @media screen { .a { color: blue } }", false)]
    [InlineData("@keyframes k { from { opacity: 0 } to { opacity: 1 } } @font-face { font-family: x }", false)]
    [InlineData("@supports (display: grid) { @media screen { a { b: c } } }", false)]
    [InlineData("a { content: '{'; } /* { */", false)]
    [InlineData("a { b { color: red } }", true)]
    [InlineData("@media screen { a { &:hover { color: red } } }", true)]
    [InlineData("a { @media screen { color: red } }", true)]
    public void Has_nesting_needs_one_pass_without_output(string css, bool nested) =>
        Assert.Equal(nested, CssNesting.HasNesting(css));

    [Fact]
    public void Flatten_of_a_large_sheet_without_nesting_returns_it_unchanged()
    {
        var css = string.Concat(Enumerable.Range(0, 20000).Select(i => $".r{i} {{ color: red; margin: {i}px }}\n"));

        Assert.Same(css, CssNesting.Flatten(css));
    }

    [Fact]
    public void Nested_at_rules_wrap_the_parent_selector()
    {
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        var b = page.Add(a, "p", ("class", "b"));
        page.Style("""
            .a {
              @media (min-width: 100px) { color: red; .b { background-color: blue } }
              @media (max-width: 100px) { color: blue }
              @supports (display: grid) { .b { color: green } }
              @layer base { border-top-width: 3px; border-top-style: solid }
            }
            """);

        Assert.Equal(Red, StyledDocument.Of(a).Color);
        Assert.Equal(Blue, StyledDocument.Of(b).BackgroundColor);
        Assert.Equal(Green, StyledDocument.Of(b).Color);
        Assert.Equal(3, StyledDocument.Of(a).BorderTopWidth);
    }

    [Fact]
    public void Nesting_selector_weighs_as_is_of_the_parent_list()
    {
        // & stands for :is(#i, .a): specificity (1,0,0) for every element the list matches, so "& p" (1,0,1) beats
        // "div.a p.b" (0,2,2) even on the element matched by .a.
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        var p = page.Add(a, "p", ("class", "b"));
        page.Style("#i, .a { & p { color: red } } div.a p.b { color: blue }");

        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Deep_nesting_resolves_against_every_parent()
    {
        var page = new StyledDocument();
        var a = page.Add("div", ("class", "a"));
        var b = page.Add(a, "div", ("class", "b"));
        var c = page.Add(b, "p", ("class", "c"));
        var loose = page.Add(a, "p", ("class", "c"));
        page.Style(".a { .b { .c { color: red } } }");

        Assert.Equal(Red, StyledDocument.Of(c).Color);
        Assert.Equal(Black, StyledDocument.Of(loose).Color);
    }
}
