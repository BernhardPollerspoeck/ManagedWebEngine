using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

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

    [Theory]
    [InlineData("padding-inline: 4px; padding-left: 2px", 2)]
    [InlineData("padding-left: 2px; padding-inline: 4px", 4)]
    [InlineData("padding-inline-start: 4px; padding-left: 2px", 2)]
    [InlineData("padding-left: 2px; padding-inline-start: 4px", 4)]
    public void The_later_of_a_flow_relative_and_a_physical_declaration_wins(string declarations, float left)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(new LengthPercentage(left, false), style.PaddingLeft);
        Assert.Equal(new LengthPercentage(declarations.Contains("padding-inline:") ? 4 : 0, false), style.PaddingRight);
    }

    [Fact]
    public void Specificity_and_origin_decide_between_flow_relative_and_physical_properties()
    {
        var page = new StyledDocument();
        var card = page.Add("div", ("id", "card"), ("class", "card"));
        var list = page.Add("ul", ("class", "plain"));
        var paragraph = page.Add("p", ("class", "flat"));
        // Tailwind's order: a utility with padding-inline, then a later or more specific padding-left; the author's physical
        // margin-top beats the user-agent sheet's margin-block-start of p, and padding-left its padding-inline-start of ul.
        page.Style("#card { margin-left: 3px } .card { margin-inline-start: 9px } .plain { padding-left: 0 } .flat { margin-top: 0 }");

        Assert.Equal(Px(3), StyledDocument.Of(card).MarginLeft);
        Assert.Equal(new LengthPercentage(0, false), StyledDocument.Of(list).PaddingLeft);
        Assert.Equal(Px(0), StyledDocument.Of(paragraph).MarginTop);
        Assert.Equal(Px(16), StyledDocument.Of(paragraph).MarginBottom);
    }

    [Fact]
    public void The_user_agent_margins_of_a_paragraph_follow_its_writing_mode()
    {
        var page = new StyledDocument();
        var column = page.Add("div", ("style", "writing-mode: vertical-rl"));
        var paragraph = page.Add(column, "p");
        var list = page.Add(column, "ul");
        page.Style();

        var style = StyledDocument.Of(paragraph);
        Assert.Equal((Px(16), Px(16), Px(0), Px(0)), (style.MarginRight, style.MarginLeft, style.MarginTop, style.MarginBottom));
        Assert.Equal(new LengthPercentage(40, false), StyledDocument.Of(list).PaddingTop);
        Assert.Equal(new LengthPercentage(0, false), StyledDocument.Of(list).PaddingLeft);
    }

    [Fact]
    public void Flow_relative_borders_map_to_the_physical_sides()
    {
        var rl = StyledDocument.Declarations("writing-mode: vertical-rl; border-block-start: 4px solid rgb(0, 0, 255); border-inline-end-width: 3px; border-inline-end-style: dashed");
        var horizontal = StyledDocument.Declarations("border-inline: 2px dotted; border-block-width: 5px 6px; border-block-style: solid");

        Assert.Equal((4f, BorderStyle.Solid, new Color(0, 0, 255, 255)), (rl.BorderRightWidth, rl.BorderRightStyle, rl.BorderRightColor));
        Assert.Equal((3f, BorderStyle.Dashed), (rl.BorderBottomWidth, rl.BorderBottomStyle));
        Assert.Equal(0, rl.BorderLeftWidth);
        Assert.Equal((2f, 2f), (horizontal.BorderLeftWidth, horizontal.BorderRightWidth));
        Assert.Equal(BorderStyle.Dotted, horizontal.BorderLeftStyle);
        Assert.Equal((5f, 6f), (horizontal.BorderTopWidth, horizontal.BorderBottomWidth));
    }

    [Fact]
    public void Flow_relative_shorthands_take_calc_and_var()
    {
        var page = new StyledDocument();
        var element = page.Add("div", ("id", "box"));
        var physical = page.Add("div", ("id", "physical"));
        page.Style(":root { --gap: 12px; --spacing: 0.25rem } #box { padding-inline: calc(1rem + 2px); margin-inline: var(--gap); padding-block: calc(var(--spacing) * 4) }"
            + " #physical { padding-left: calc(1rem + 2px) }");

        var style = StyledDocument.Of(element);
        Assert.Equal(StyledDocument.Of(physical).PaddingLeft, style.PaddingLeft);
        Assert.Equal(style.PaddingLeft, style.PaddingRight);
        Assert.Equal((Px(12), Px(12)), (style.MarginLeft, style.MarginRight));
        Assert.NotEqual(default, style.PaddingTop);
        Assert.Equal(style.PaddingTop, style.PaddingBottom);
    }
}
