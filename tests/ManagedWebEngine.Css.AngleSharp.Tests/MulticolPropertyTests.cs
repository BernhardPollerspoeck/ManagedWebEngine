using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class MulticolPropertyTests
{
    [Fact]
    public void Initial_values_make_no_multicol_container()
    {
        var style = StyledDocument.Declarations("color: rgb(0, 0, 255)");

        Assert.Null(style.ColumnCount);
        Assert.Null(style.ColumnWidth);
        Assert.False(style.IsMulticolContainer);
        Assert.Equal(ColumnFill.Balance, style.ColumnFill);
        Assert.False(style.ColumnSpanAll);
        Assert.Equal(0f, style.ColumnRuleWidth);
        Assert.True(style.ColumnGapIsNormal);
        Assert.Equal(BreakInside.Auto, style.BreakInside);
    }

    [Theory]
    [InlineData("columns: 3", 3, null)]
    [InlineData("columns: 12em", null, 192f)]
    [InlineData("columns: 2 100px", 2, 100f)]
    [InlineData("columns: 100px 2", 2, 100f)]
    [InlineData("column-count: 4", 4, null)]
    [InlineData("column-width: 10rem", null, 160f)]
    [InlineData("column-count: 3; column-count: auto", null, null)]
    public void Columns_and_its_longhands_compute_count_and_width(string declarations, int? count, float? width)
    {
        var style = StyledDocument.Declarations(declarations);

        Assert.Equal(count, style.ColumnCount);
        Assert.Equal(width, style.ColumnWidth);
        Assert.Equal(count is not null || width is not null, style.IsMulticolContainer);
    }

    [Theory]
    [InlineData("column-count: 0")]
    [InlineData("column-count: -2")]
    [InlineData("column-width: -10px")]
    [InlineData("column-width: 20%")]
    public void Invalid_count_or_width_is_dropped(string declarations)
    {
        Assert.False(StyledDocument.Declarations(declarations).IsMulticolContainer);
    }

    [Fact]
    public void Column_rule_shorthand_sets_width_style_and_color()
    {
        var style = StyledDocument.Declarations("column-rule: 2px dashed rgb(255, 0, 0)");

        Assert.Equal(2f, style.ColumnRuleWidth);
        Assert.Equal(BorderStyle.Dashed, style.ColumnRuleStyle);
        Assert.Equal(new Color(255, 0, 0, 255), style.ColumnRuleColor);
    }

    [Fact]
    public void Column_rule_without_style_has_no_width_and_defaults_to_currentcolor_and_medium()
    {
        Assert.Equal(0f, StyledDocument.Declarations("column-rule-width: 4px").ColumnRuleWidth);

        var style = StyledDocument.Declarations("color: rgb(0, 128, 0); column-rule-style: solid");
        Assert.Equal(3f, style.ColumnRuleWidth);
        Assert.Equal(new Color(0, 128, 0, 255), style.ColumnRuleColor);
    }

    [Fact]
    public void Fill_span_gap_and_breaks()
    {
        var style = StyledDocument.Declarations(
            "column-fill: auto; column-span: all; column-gap: 2em; break-before: column; break-after: avoid-column; break-inside: avoid");

        Assert.Equal(ColumnFill.Auto, style.ColumnFill);
        Assert.True(style.ColumnSpanAll);
        Assert.Equal(new LengthPercentage(32, false), style.ColumnGap);
        Assert.False(style.ColumnGapIsNormal);
        Assert.Equal(BreakBetween.Column, style.BreakBefore);
        Assert.Equal(BreakBetween.AvoidColumn, style.BreakAfter);
        Assert.Equal(BreakInside.Avoid, style.BreakInside);
    }
}
