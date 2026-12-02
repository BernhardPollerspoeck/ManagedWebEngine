using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>Custom properties and var() (#1144): cascade, inheritance, substitution, fallbacks, cycles and invalid values.</summary>
public sealed class CustomPropertyTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Black = new(0, 0, 0, 255);
    private static readonly Color Brand = new(0x0a, 0x66, 0xc2, 255);

    [Fact]
    public void Custom_property_is_inherited_and_substituted_in_descendants()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var p = page.Add(div, "p");
        var span = page.Add(p, "span");

        page.Style(":root { --brand: #0a66c2 } span { color: var(--brand) }");

        Assert.Equal("#0a66c2", StyledDocument.Of(page.Html).CustomProperties["--brand"]);
        Assert.Equal("#0a66c2", StyledDocument.Of(div).CustomProperties["--brand"]);
        Assert.Equal(Brand, StyledDocument.Of(span).Color);
    }

    [Fact]
    public void Child_overrides_the_custom_property_for_its_subtree()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("class", "outer"));
        var inner = page.Add(outer, "div", ("class", "inner"));
        var leaf = page.Add(inner, "p");

        page.Style(".outer { --c: red } .inner { --c: blue } div, p { color: var(--c) }");

        Assert.Equal(Red, StyledDocument.Of(outer).Color);
        Assert.Equal(Blue, StyledDocument.Of(inner).Color);
        Assert.Equal(Blue, StyledDocument.Of(leaf).Color);
    }

    [Fact]
    public void Fallback_is_used_when_the_property_is_not_set()
    {
        var style = StyledDocument.Declarations("color: var(--missing, green); width: var(--w, 120px)");

        Assert.Equal(Green, style.Color);
        Assert.Equal(new LengthPercentageAuto(120, LengthKind.Length), style.Width);
    }

    [Fact]
    public void Nested_var_in_the_fallback()
    {
        var style = StyledDocument.Declarations("--second: blue; color: var(--first, var(--second, red)); background-color: var(--a, var(--b, green))");

        Assert.Equal(Blue, style.Color);
        Assert.Equal(Green, style.BackgroundColor);
    }

    [Fact]
    public void Custom_property_referring_to_another_one()
    {
        var page = new StyledDocument();
        var div = page.Add("div");

        page.Style(":root { --base: 10px; --double: calc(var(--base) * 2) } div { width: var(--double); --base: 30px }");

        // --double is computed on the root, so the child's --base does not change it.
        Assert.Equal("calc(10px * 2)", StyledDocument.Of(div).CustomProperties["--double"]);
        Assert.Equal(new LengthPercentageAuto(20, LengthKind.Length), StyledDocument.Of(div).Width);
    }

    [Fact]
    public void A_cycle_makes_its_properties_invalid_and_the_fallback_applies()
    {
        var page = new StyledDocument();
        var div = page.Add("div");

        page.Style("div { --a: var(--b); --b: var(--a, red); --self: var(--self); --ok: 5px; color: var(--a, green); width: var(--b, 40px) }");

        var style = StyledDocument.Of(div);
        Assert.False(style.CustomProperties.ContainsKey("--a"));
        Assert.False(style.CustomProperties.ContainsKey("--b"));
        Assert.False(style.CustomProperties.ContainsKey("--self"));
        Assert.Equal("5px", style.CustomProperties["--ok"]);
        Assert.Equal(Green, style.Color);
        Assert.Equal(new LengthPercentageAuto(40, LengthKind.Length), style.Width);
    }

    [Fact]
    public void Var_in_a_shorthand_sets_its_longhands()
    {
        var style = StyledDocument.Declarations("--pad: 4px 8px; --edge: 2px solid red; padding: var(--pad); margin: var(--pad) 3px; border: var(--edge)");

        Assert.Equal(new LengthPercentage(4, false), style.PaddingTop);
        Assert.Equal(new LengthPercentage(8, false), style.PaddingRight);
        Assert.Equal(new LengthPercentage(4, false), style.PaddingBottom);
        Assert.Equal(new LengthPercentage(8, false), style.PaddingLeft);
        Assert.Equal(new LengthPercentageAuto(4, LengthKind.Length), style.MarginTop);
        Assert.Equal(new LengthPercentageAuto(8, LengthKind.Length), style.MarginRight);
        Assert.Equal(new LengthPercentageAuto(3, LengthKind.Length), style.MarginBottom);
        Assert.Equal(2, style.BorderLeftWidth);
        Assert.Equal(BorderStyle.Solid, style.BorderTopStyle);
        Assert.Equal(Red, style.BorderBottomColor);
    }

    [Fact]
    public void Var_in_the_background_and_font_shorthands()
    {
        var style = StyledDocument.Declarations("--bg: #0a66c2; --size: 20px; background: var(--bg); font: bold var(--size) monospace");

        Assert.Equal(Brand, style.BackgroundColor);
        Assert.Equal(20, style.FontSize);
        Assert.Equal(700, style.FontWeight);
        Assert.Equal(["monospace"], style.FontFamily);
    }

    [Fact]
    public void Important_custom_property_wins_the_cascade()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("id", "x"));

        page.Style("p { --c: blue !important } #x { --c: red } p { color: var(--c) }");

        Assert.Equal("blue", StyledDocument.Of(p).CustomProperties["--c"]);
        Assert.Equal(Blue, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Style_attribute_sets_and_uses_custom_properties()
    {
        var page = new StyledDocument();
        var p = page.Add("p", ("style", "--c: green; color: var(--c)"));

        page.Style("p { --c: red }");

        Assert.Equal(Green, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Invalid_substitution_is_unset_inherited_or_initial()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var p = page.Add(div, "p");

        page.Style("div { color: blue; padding-left: 7px } p { --len: 10px; --no: red; color: var(--len); padding-left: var(--no); width: var(--missing); background-color: var(--missing) }");

        var style = StyledDocument.Of(p);
        Assert.Equal(Blue, style.Color);
        Assert.Equal(new LengthPercentage(0, false), style.PaddingLeft);
        Assert.Equal(LengthKind.Auto, style.Width.Kind);
        Assert.Equal(default, style.BackgroundColor);
    }

    [Fact]
    public void Initial_inherit_and_unset_on_custom_properties()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var a = page.Add(div, "p", ("class", "a"));
        var b = page.Add(div, "p", ("class", "b"));
        var c = page.Add(div, "p", ("class", "c"));

        page.Style("div { --c: red } .a { --c: initial; color: var(--c, green) } .b { --c: inherit; color: var(--c) } .c { --c: unset; color: var(--c) }");

        Assert.False(StyledDocument.Of(a).CustomProperties.ContainsKey("--c"));
        Assert.Equal(Green, StyledDocument.Of(a).Color);
        Assert.Equal(Red, StyledDocument.Of(b).Color);
        Assert.Equal(Red, StyledDocument.Of(c).Color);
    }

    [Fact]
    public void Custom_property_names_are_case_sensitive()
    {
        var style = StyledDocument.Declarations("--Brand: red; color: var(--brand, green)");

        Assert.Equal(Green, style.Color);
    }

    [Fact]
    public void Var_inside_calc_and_pseudo_elements()
    {
        var page = new StyledDocument();
        var p = page.Add("p");

        page.Style("p { --n: 3; --gap: 4px; margin-left: calc(var(--gap) * var(--n)) } p::before { content: \"x\"; --c: blue; color: var(--c) }");

        Assert.Equal(new LengthPercentageAuto(12, LengthKind.Length), StyledDocument.Of(p).MarginLeft);
        Assert.Equal(Blue, ElementStyle.Of(p)!.Before!.Color);
        Assert.False(StyledDocument.Of(p).CustomProperties.ContainsKey("--c"));
    }

    [Fact]
    public void Style_without_custom_properties_shares_the_empty_map()
    {
        var page = new StyledDocument();
        var div = page.Add("div");

        page.Style("div { color: red }");

        Assert.Same(ComputedStyle.Initial.CustomProperties, StyledDocument.Of(div).CustomProperties);
        Assert.Equal(Black, StyledDocument.Of(page.Body).Color);
    }

    [Fact]
    public void Substitution_helper_handles_strings_and_unbalanced_text()
    {
        Assert.Equal("a 1 b", VarSubstitution.Substitute("a var(--x) b", n => n == "--x" ? "1" : null));
        Assert.Equal("\"var(--x)\"", VarSubstitution.Substitute("\"var(--x)\"", _ => "1"));
        Assert.Equal("f(1, 2)", VarSubstitution.Substitute("var(--none, f(1, 2))", _ => null));
        Assert.Null(VarSubstitution.Substitute("var(--x", _ => "1"));
        Assert.Null(VarSubstitution.Substitute("var(x)", _ => "1"));
    }
}
