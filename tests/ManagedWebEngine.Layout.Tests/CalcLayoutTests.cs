using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>calc(), min() and clamp() with percentages, resolved by layout against the right basis (#1145).</summary>
public sealed class CalcLayoutTests
{
    private static readonly ComputedStyle Flex = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) };
    private static readonly ComputedStyle Table = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Table, false) };
    private static readonly ComputedStyle Row = BlockStyle with { Display = new(DisplayOutside.TableRow, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Cell = BlockStyle with { Display = new(DisplayOutside.TableCell, DisplayInside.Flow, false) };

    // calc(percent% + px)
    private static CalcNode Sum(float percent, float px) => new CalcSum(new CalcPercentage(percent), new CalcLength(px, LengthUnit.Px));

    private static LengthPercentageAuto Calc(float percent, float px) => new(0, LengthKind.Percentage) { Calc = Sum(percent, px) };

    [Fact]
    public void Calc_width_margin_and_padding_in_block_layout()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Calc(100, -100),
            MarginLeft = Calc(10, 4),
            PaddingTop = new LengthPercentage(0, true) { Calc = Sum(1, 2) },
            Height = Px(10),
        });

        var placed = page.Layout().BoxOf(box);

        Assert.Equal(700, placed.Width);
        Assert.Equal(84, placed.X);
        Assert.Equal(20, placed.Height);
    }

    [Fact]
    public void Calc_height_against_a_definite_and_an_indefinite_containing_block()
    {
        var page = new LayoutHarness();
        var definite = page.Add(page.Body, "div", BlockStyle with { Height = Px(200) });
        var sized = page.Add(definite, "div", BlockStyle with { Height = Calc(50, 20) });
        var indefinite = page.Add(page.Body, "div", BlockStyle);
        var auto = page.Add(indefinite, "div", BlockStyle with { Height = Calc(50, 20) });
        page.Add(auto, "div", BlockStyle with { Height = Px(7) });

        var tree = page.Layout();

        Assert.Equal(120, tree.BoxOf(sized).Height);
        Assert.Equal(7, tree.BoxOf(auto).Height);
    }

    [Fact]
    public void Min_for_max_width_follows_the_containing_block()
    {
        // max-width: min(600px, 100%)
        var maxWidth = new MaxSize(0, LengthKind.Percentage) { Calc = new CalcMin(new CalcLength(600, LengthUnit.Px), new CalcPercentage(100)) };
        var page = new LayoutHarness();
        var wide = page.Add(page.Body, "div", BlockStyle with { Width = Px(1000), MaxWidth = maxWidth, Height = Px(10) });
        var narrow = page.Add(page.Body, "div", BlockStyle with { Width = Px(300) });
        var inner = page.Add(narrow, "div", BlockStyle with { Width = Px(1000), MaxWidth = maxWidth, Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(600, tree.BoxOf(wide).Width);
        Assert.Equal(300, tree.BoxOf(inner).Width);
    }

    [Fact]
    public void Clamp_width_switches_between_its_bounds()
    {
        // width: clamp(200px, 50%, 300px)
        var clamp = new LengthPercentageAuto(0, LengthKind.Percentage)
        {
            Calc = new CalcMax(new CalcLength(200, LengthUnit.Px), new CalcMin(new CalcPercentage(50), new CalcLength(300, LengthUnit.Px))),
        };
        var page = new LayoutHarness();
        var small = page.Add(page.Add(page.Body, "div", BlockStyle with { Width = Px(300) }), "div", BlockStyle with { Width = clamp });
        var middle = page.Add(page.Add(page.Body, "div", BlockStyle with { Width = Px(500) }), "div", BlockStyle with { Width = clamp });
        var large = page.Add(page.Body, "div", BlockStyle with { Width = clamp });

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(small).Width);
        Assert.Equal(250, tree.BoxOf(middle).Width);
        Assert.Equal(300, tree.BoxOf(large).Width);
    }

    [Fact]
    public void Calc_flex_basis_and_gap_in_flex_layout()
    {
        var page = new LayoutHarness();
        var container = page.Add(page.Body, "div", Flex with { ColumnGap = new LengthPercentage(0, true) { Calc = Sum(2, 4) } });
        var first = page.Add(container, "div", BlockStyle with { FlexBasis = Calc(50, -10), FlexShrink = 0, Height = Px(10) });
        var second = page.Add(container, "div", BlockStyle with { Width = Calc(25, 0), FlexShrink = 0, Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(390, tree.BoxOf(first).Width);
        Assert.Equal(200, tree.BoxOf(second).Width);
        Assert.Equal(390 + 20, tree.BoxOf(second).X);
    }

    [Fact]
    public void Calc_width_of_a_table()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { Width = Calc(100, -200) });
        var row = page.Add(table, "tr", Row);
        var cell = page.Add(row, "td", Cell);
        page.AddText(cell, "a");

        var tree = page.Layout();

        Assert.Equal(600, tree.BoxesOf(table).Max(p => p.Width));
        Assert.Equal(600, tree.BoxOf(cell).Width);
    }
}
