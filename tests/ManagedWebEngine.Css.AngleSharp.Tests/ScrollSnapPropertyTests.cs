using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>scroll-behavior and the properties of CSS Scroll Snap 1 (#1292).</summary>
public sealed class ScrollSnapPropertyTests
{
    [Theory]
    [InlineData("scroll-behavior: smooth", ScrollBehavior.Smooth)]
    [InlineData("scroll-behavior: auto", ScrollBehavior.Auto)]
    [InlineData("scroll-behavior: bogus", ScrollBehavior.Auto)]
    [InlineData("", ScrollBehavior.Auto)]
    public void Scroll_behavior_computes(string declarations, ScrollBehavior expected) =>
        Assert.Equal(expected, StyledDocument.Declarations(declarations).ScrollBehavior);

    [Theory]
    [InlineData("scroll-snap-type: x mandatory", ScrollSnapAxis.X, ScrollSnapStrictness.Mandatory)]
    [InlineData("scroll-snap-type: y proximity", ScrollSnapAxis.Y, ScrollSnapStrictness.Proximity)]
    [InlineData("scroll-snap-type: block", ScrollSnapAxis.Block, ScrollSnapStrictness.Proximity)]
    [InlineData("scroll-snap-type: inline mandatory", ScrollSnapAxis.Inline, ScrollSnapStrictness.Mandatory)]
    [InlineData("scroll-snap-type: BOTH mandatory", ScrollSnapAxis.Both, ScrollSnapStrictness.Mandatory)]
    [InlineData("scroll-snap-type: none", ScrollSnapAxis.None, ScrollSnapStrictness.Proximity)]
    [InlineData("scroll-snap-type: mandatory x", ScrollSnapAxis.None, ScrollSnapStrictness.Proximity)]
    [InlineData("scroll-snap-type: x mandatory; scroll-snap-type: z", ScrollSnapAxis.X, ScrollSnapStrictness.Mandatory)]
    public void Scroll_snap_type_computes(string declarations, ScrollSnapAxis axis, ScrollSnapStrictness strictness)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(axis, style.ScrollSnapAxis);
        Assert.Equal(strictness, style.ScrollSnapStrictness);
    }

    [Theory]
    [InlineData("scroll-snap-align: center", ScrollSnapAlign.Center, ScrollSnapAlign.Center)]
    [InlineData("scroll-snap-align: start end", ScrollSnapAlign.Start, ScrollSnapAlign.End)]
    [InlineData("scroll-snap-align: none start", ScrollSnapAlign.None, ScrollSnapAlign.Start)]
    [InlineData("scroll-snap-align: middle", ScrollSnapAlign.None, ScrollSnapAlign.None)]
    public void Scroll_snap_align_computes(string declarations, ScrollSnapAlign block, ScrollSnapAlign inline)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(block, style.ScrollSnapAlignBlock);
        Assert.Equal(inline, style.ScrollSnapAlignInline);
    }

    [Theory]
    [InlineData("scroll-snap-stop: always", ScrollSnapStop.Always)]
    [InlineData("scroll-snap-stop: normal", ScrollSnapStop.Normal)]
    [InlineData("", ScrollSnapStop.Normal)]
    public void Scroll_snap_stop_computes(string declarations, ScrollSnapStop expected) =>
        Assert.Equal(expected, StyledDocument.Declarations(declarations).ScrollSnapStop);

    [Fact]
    public void Scroll_padding_expands_like_padding_and_keeps_percentages()
    {
        var style = StyledDocument.Declarations("scroll-padding: 10px 20%");

        Assert.Equal(new LengthPercentage(10, false), style.ScrollPaddingTop);
        Assert.Equal(new LengthPercentage(20, true), style.ScrollPaddingRight);
        Assert.Equal(new LengthPercentage(10, false), style.ScrollPaddingBottom);
        Assert.Equal(new LengthPercentage(20, true), style.ScrollPaddingLeft);
    }

    [Fact]
    public void Scroll_padding_longhands_and_logical_sides_set_one_side()
    {
        var style = StyledDocument.Declarations(
            "scroll-padding-top: 5px; scroll-padding-inline-start: 7px; scroll-padding-block: 1px 2px; scroll-padding-right: auto");

        Assert.Equal(1, style.ScrollPaddingTop.Value);
        Assert.Equal(2, style.ScrollPaddingBottom.Value);
        Assert.Equal(7, style.ScrollPaddingLeft.Value);
        Assert.Equal(0, style.ScrollPaddingRight.Value);
    }

    [Fact]
    public void Scroll_padding_keeps_a_calc_with_spaces_whole()
    {
        var style = StyledDocument.Declarations("font-size: 10px; scroll-padding-top: calc(4em + 10px); scroll-padding: 0 calc(10% - 2px) 0 0");

        Assert.Equal(0, style.ScrollPaddingTop.Resolve(100));
        Assert.Equal(8, style.ScrollPaddingRight.Resolve(100));

        var longhand = StyledDocument.Declarations("font-size: 10px; scroll-padding-top: calc(4em + 10px)");
        Assert.Equal(50, longhand.ScrollPaddingTop.Resolve(100));
    }

    [Fact]
    public void Scroll_margin_expands_and_resolves_lengths()
    {
        var style = StyledDocument.Declarations("font-size: 10px; scroll-margin: 1px 2em 3px; scroll-margin-inline-end: 4px");

        Assert.Equal(1, style.ScrollMarginTop);
        Assert.Equal(4, style.ScrollMarginRight);
        Assert.Equal(3, style.ScrollMarginBottom);
        Assert.Equal(20, style.ScrollMarginLeft);
    }

    [Fact]
    public void Scroll_properties_are_not_inherited()
    {
        var page = new StyledDocument();
        var parent = page.Add("div", ("id", "p"));
        var child = page.Add(parent, "div");
        page.Style("#p { scroll-behavior: smooth; scroll-snap-type: x mandatory; scroll-snap-align: start; scroll-padding: 5px }");

        Assert.Equal(ScrollBehavior.Smooth, StyledDocument.Of(parent).ScrollBehavior);
        Assert.Equal(ScrollBehavior.Auto, StyledDocument.Of(child).ScrollBehavior);
        Assert.Equal(ScrollSnapAxis.None, StyledDocument.Of(child).ScrollSnapAxis);
        Assert.Equal(ScrollSnapAlign.None, StyledDocument.Of(child).ScrollSnapAlignInline);
        Assert.Equal(0, StyledDocument.Of(child).ScrollPaddingTop.Value);
    }
}
