using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>writing-mode, text-orientation and the flow-relative properties (ticket #1294).</summary>
public sealed class WritingModeTests
{
    private static LengthPercentageAuto Px(float value) => new(value, LengthKind.Length);

    [Theory]
    [InlineData("", WritingMode.HorizontalTb)]
    [InlineData("writing-mode: horizontal-tb", WritingMode.HorizontalTb)]
    [InlineData("writing-mode: vertical-rl", WritingMode.VerticalRl)]
    [InlineData("writing-mode: vertical-lr", WritingMode.VerticalLr)]
    [InlineData("writing-mode: sideways-rl", WritingMode.SidewaysRl)]
    [InlineData("writing-mode: sideways-lr", WritingMode.SidewaysLr)]
    [InlineData("writing-mode: diagonal", WritingMode.HorizontalTb)]
    public void Writing_mode_keywords_compute(string declarations, WritingMode expected)
    {
        Assert.Equal(expected, StyledDocument.Declarations(declarations).WritingMode);
    }

    [Theory]
    [InlineData("", TextOrientation.Mixed)]
    [InlineData("text-orientation: upright", TextOrientation.Upright)]
    [InlineData("text-orientation: sideways", TextOrientation.Sideways)]
    public void Text_orientation_keywords_compute(string declarations, TextOrientation expected)
    {
        Assert.Equal(expected, StyledDocument.Declarations(declarations).TextOrientation);
    }

    [Fact]
    public void Writing_mode_and_text_orientation_are_inherited()
    {
        var page = new StyledDocument();
        var outer = page.Add("div", ("id", "outer"));
        var inner = page.Add(outer, "span");
        page.Style("#outer { writing-mode: vertical-lr; text-orientation: upright }");

        Assert.Equal(WritingMode.VerticalLr, StyledDocument.Of(inner).WritingMode);
        Assert.Equal(TextOrientation.Upright, StyledDocument.Of(inner).TextOrientation);
    }

    [Fact]
    public void Flow_relative_margins_and_sizes_map_to_horizontal_sides()
    {
        var style = StyledDocument.Declarations("margin-inline-start: 1px; margin-block-end: 2px; inline-size: 30px; max-block-size: 40px");

        Assert.Equal(Px(1), style.MarginLeft);
        Assert.Equal(Px(2), style.MarginBottom);
        Assert.Equal(Px(30), style.Width);
        Assert.Equal(new MaxSize(40, LengthKind.Length), style.MaxHeight);
    }

    [Fact]
    public void Flow_relative_properties_follow_a_vertical_writing_mode_and_the_direction()
    {
        var rl = StyledDocument.Declarations("writing-mode: vertical-rl; margin-block-start: 1px; padding-inline: 2px 3px; inline-size: 50px; block-size: 20px");
        var lrRtl = StyledDocument.Declarations("writing-mode: vertical-lr; direction: rtl; margin-inline-start: 4px; inset-block-start: 5px");

        Assert.Equal(Px(1), rl.MarginRight);
        Assert.Equal(new LengthPercentage(2, false), rl.PaddingTop);
        Assert.Equal(new LengthPercentage(3, false), rl.PaddingBottom);
        Assert.Equal(Px(50), rl.Height);
        Assert.Equal(Px(20), rl.Width);
        Assert.Equal(Px(4), lrRtl.MarginBottom);
        Assert.Equal(Px(5), lrRtl.Left);
    }

    [Fact]
    public void A_flow_relative_shorthand_with_one_value_sets_both_sides()
    {
        var style = StyledDocument.Declarations("direction: rtl; margin-inline: 7px; padding-block: 8px");

        Assert.Equal(Px(7), style.MarginLeft);
        Assert.Equal(Px(7), style.MarginRight);
        Assert.Equal(new LengthPercentage(8, false), style.PaddingTop);
        Assert.Equal(new LengthPercentage(8, false), style.PaddingBottom);
    }
}
