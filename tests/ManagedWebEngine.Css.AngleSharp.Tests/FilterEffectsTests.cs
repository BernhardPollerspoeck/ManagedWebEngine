using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>filter, backdrop-filter, mix-blend-mode and isolation (#1238): parsing and computed values.</summary>
public sealed class FilterEffectsTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    [Fact]
    public void Filter_functions_compute_in_order()
    {
        var style = StyledDocument.Declarations(
            "font-size: 10px; filter: blur(0.5em) brightness(150%) contrast(2) grayscale(2) hue-rotate(0.5turn) invert(50%) opacity(0.25) saturate(3) sepia()");

        Assert.Equal(
        [
            new FilterFunction(FilterKind.Blur, 5),
            new FilterFunction(FilterKind.Brightness, 1.5f),
            new FilterFunction(FilterKind.Contrast, 2),
            new FilterFunction(FilterKind.Grayscale, 1),
            new FilterFunction(FilterKind.HueRotate, 180),
            new FilterFunction(FilterKind.Invert, 0.5f),
            new FilterFunction(FilterKind.Opacity, 0.25f),
            new FilterFunction(FilterKind.Saturate, 3),
            new FilterFunction(FilterKind.Sepia, 1),
        ], style.Filter);
    }

    [Fact]
    public void Drop_shadow_takes_lengths_and_a_colour_or_currentcolor()
    {
        var given = StyledDocument.Declarations("filter: drop-shadow(red 2px 3px 4px)");
        var current = StyledDocument.Declarations("color: blue; backdrop-filter: drop-shadow(1px 1px)");

        Assert.Equal(new Shadow(2, 3, 4, 0, Red, false), Assert.Single(given.Filter).Shadow);
        Assert.Equal(FilterKind.DropShadow, Assert.Single(current.BackdropFilter).Kind);
        Assert.Equal(new Shadow(1, 1, 0, 0, Blue, false, true), current.BackdropFilter[0].Shadow);
    }

    [Theory]
    [InlineData("filter: blur(-1px)")]
    [InlineData("filter: blur(2)")]
    [InlineData("filter: brightness(-1)")]
    [InlineData("filter: hue-rotate(10px)")]
    [InlineData("filter: drop-shadow(1px)")]
    [InlineData("filter: drop-shadow(1px red 2px)")]
    [InlineData("filter: sparkle(1)")]
    [InlineData("filter: grayscale(1) 2px")]
    [InlineData("mix-blend-mode: sparkle")]
    [InlineData("isolation: none")]
    public void Invalid_values_are_dropped(string declaration)
    {
        // In a style sheet rule, so the earlier valid declarations of the same names stay (in a style attribute AngleSharp
        // keeps only the last declaration of a name it does not know).
        var page = new StyledDocument();
        var element = page.Add("div");
        page.Style("div { filter: invert(1); mix-blend-mode: screen; isolation: isolate } div { " + declaration + " }");
        var style = StyledDocument.Of(element);

        Assert.Equal([new FilterFunction(FilterKind.Invert, 1)], style.Filter);
        Assert.Equal(BlendMode.Screen, style.MixBlendMode);
        Assert.Equal(Isolation.Isolate, style.Isolation);
    }

    [Fact]
    public void A_url_reference_is_no_filter_and_none_resets()
    {
        Assert.Empty(StyledDocument.Declarations("filter: url(#shadow) blur(2px)").Filter);
        Assert.Empty(StyledDocument.Declarations("filter: blur(2px); filter: none").Filter);
        Assert.Empty(ComputedStyle.Initial.Filter);
        Assert.Empty(ComputedStyle.Initial.BackdropFilter);
    }

    [Theory]
    [InlineData("normal", BlendMode.Normal)]
    [InlineData("multiply", BlendMode.Multiply)]
    [InlineData("color-dodge", BlendMode.ColorDodge)]
    [InlineData("hard-light", BlendMode.HardLight)]
    [InlineData("exclusion", BlendMode.Exclusion)]
    [InlineData("hue", BlendMode.Hue)]
    [InlineData("saturation", BlendMode.Saturation)]
    [InlineData("color", BlendMode.Color)]
    [InlineData("luminosity", BlendMode.Luminosity)]
    public void Blend_modes_compute(string text, BlendMode mode) =>
        Assert.Equal(mode, StyledDocument.Declarations($"mix-blend-mode: {text}").MixBlendMode);

    [Fact]
    public void Isolation_computes_and_the_properties_reset_per_element()
    {
        var page = new StyledDocument();
        var outer = page.Add("div");
        var inner = page.Add(outer, "div");
        page.Style("div { isolation: isolate; mix-blend-mode: multiply; filter: blur(1px); backdrop-filter: blur(1px) } div div { isolation: auto; mix-blend-mode: normal; filter: none; backdrop-filter: none }");

        Assert.Equal(Isolation.Isolate, StyledDocument.Of(outer).Isolation);
        Assert.Equal(Isolation.Auto, StyledDocument.Of(inner).Isolation);
        Assert.Equal(BlendMode.Normal, StyledDocument.Of(inner).MixBlendMode);
        Assert.Empty(StyledDocument.Of(inner).Filter);
        Assert.Empty(StyledDocument.Of(inner).BackdropFilter);
    }
}
