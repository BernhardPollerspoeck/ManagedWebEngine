using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Multicol;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

public sealed class MulticolLayoutTests
{
    private static ComputedStyle Height(float px) => BlockStyle with { Height = Px(px) };

    // column-count with a zero gap: on the 800px body every column of two is 400px wide.
    private static ComputedStyle Columns(int count, float gap = 0) =>
        BlockStyle with { ColumnCount = count, ColumnGap = new LengthPercentage(gap, false), ColumnGapIsNormal = false };

    [Theory]
    [InlineData(3, null, 0f, 600f, 3, 200f)]
    [InlineData(3, null, 30f, 600f, 3, 180f)]
    [InlineData(null, 200f, 0f, 650f, 3, 216.67f)]
    [InlineData(null, 200f, 20f, 650f, 3, 203.33f)]
    [InlineData(2, 100f, 0f, 650f, 2, 325f)]
    [InlineData(8, 200f, 0f, 650f, 3, 216.67f)]
    [InlineData(null, 400f, 0f, 300f, 1, 300f)]
    public void Column_count_and_width_resolve_as_in_multicol_1(int? count, float? width, float gap, float available, int usedCount, float usedWidth)
    {
        var style = ComputedStyle.Initial with { ColumnCount = count, ColumnWidth = width };

        var (resolvedCount, resolvedWidth) = MulticolFormattingContext.ResolveColumns(style, available, gap);

        Assert.Equal(usedCount, resolvedCount);
        Assert.Equal(usedWidth, resolvedWidth, 0.01f);
    }

    [Fact]
    public void Balance_splits_blocks_into_columns_of_equal_height()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        var blocks = Enumerable.Range(0, 4).Select(_ => page.Add(multicol, "div", Height(50))).ToList();

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(multicol).Height);
        Assert.Equal([(0f, 0f), (0f, 50f), (400f, 0f), (400f, 50f)], blocks.Select(b => (tree.BoxOf(b).X, tree.BoxOf(b).Y)));
        Assert.All(blocks, b => Assert.Equal(400, tree.BoxOf(b).Width));
    }

    [Fact]
    public void A_block_cut_by_a_column_break_has_one_sliced_fragment_per_column()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        var article = page.Add(multicol, "div", BlockStyle with { BorderTopWidth = 2, BorderBottomWidth = 2, BorderTopStyle = BorderStyle.Solid, BorderBottomStyle = BorderStyle.Solid });
        for (var i = 0; i < 4; i++)
        {
            page.Add(article, "p", Height(25));
        }

        var tree = page.Layout();
        var pieces = tree.BoxesOf(article);

        Assert.Equal(2, pieces.Count);
        Assert.Equal((0f, 0f, 2f, 0f), (pieces[0].X, pieces[0].Y, ((BoxFragment)pieces[0].Fragment).Border.Top, ((BoxFragment)pieces[0].Fragment).Border.Bottom));
        Assert.Equal((400f, 0f, 0f, 2f), (pieces[1].X, pieces[1].Y, ((BoxFragment)pieces[1].Fragment).Border.Top, ((BoxFragment)pieces[1].Fragment).Border.Bottom));
        Assert.Equal(pieces[0].Height, tree.BoxOf(multicol).Height);
    }

    [Fact]
    public void Lines_of_a_paragraph_split_between_columns()
    {
        var page = new LayoutHarness();
        // Columns of 50px: each 40px word takes a line of 16px.
        var multicol = page.Add(page.Body, "div", Columns(2) with { Width = Px(100) });
        page.AddText(multicol, "aaaaa bbbbb ccccc ddddd");

        var tree = page.Layout();
        var lines = tree.All().Where(p => p.Fragment is LineFragment).ToList();

        Assert.Equal(32, tree.BoxOf(multicol).Height);
        Assert.Equal([(0f, 0f), (0f, 16f), (50f, 0f), (50f, 16f)], lines.Select(l => (l.X, l.Y)));
    }

    [Fact]
    public void Column_fill_auto_fills_the_columns_one_after_the_other_up_to_the_height()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(3) with { Height = Px(100), ColumnFill = ColumnFill.Auto, Width = Px(600) });
        var blocks = Enumerable.Range(0, 4).Select(_ => page.Add(multicol, "div", Height(50))).ToList();

        var tree = page.Layout();

        Assert.Equal([(0f, 0f), (0f, 50f), (200f, 0f), (200f, 50f)], blocks.Select(b => (tree.BoxOf(b).X, tree.BoxOf(b).Y)));
        Assert.Equal(100, tree.BoxOf(multicol).Height);
    }

    [Fact]
    public void Column_span_all_splits_the_multicol_into_balanced_segments()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        var first = page.Add(multicol, "div", Height(30));
        var second = page.Add(multicol, "div", Height(30));
        var spanner = page.Add(multicol, "h2", Height(20) with { ColumnSpanAll = true, MarginTop = Px(5), MarginBottom = Px(5) });
        var third = page.Add(multicol, "div", Height(50));
        var fourth = page.Add(multicol, "div", Height(50));

        var tree = page.Layout();

        Assert.Equal((400f, 0f), (tree.BoxOf(second).X, tree.BoxOf(second).Y));
        Assert.Equal((0f, 35f, 800f), (tree.BoxOf(spanner).X, tree.BoxOf(spanner).Y, tree.BoxOf(spanner).Width));
        Assert.Equal((0f, 60f), (tree.BoxOf(third).X, tree.BoxOf(third).Y));
        Assert.Equal((400f, 60f), (tree.BoxOf(fourth).X, tree.BoxOf(fourth).Y));
        Assert.Equal(30 + 5 + 20 + 5 + 50, tree.BoxOf(multicol).Height);
        Assert.Equal(0, tree.BoxOf(first).X);
    }

    [Fact]
    public void Column_rules_lie_in_the_middle_of_the_gaps_between_filled_columns()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(3, gap: 20) with
        {
            Width = Px(640), ColumnRuleWidth = 2, ColumnRuleStyle = BorderStyle.Solid,
        });
        for (var i = 0; i < 3; i++)
        {
            page.Add(multicol, "div", Height(40));
        }

        var fragment = (BoxFragment)page.Layout().BoxOf(multicol).Fragment;

        // Columns of 200px: the gaps are 200-220 and 420-440.
        Assert.Equal([new Rect(209, 0, 2, 40), new Rect(429, 0, 2, 40)], fragment.ColumnRules);
    }

    [Fact]
    public void Break_inside_avoid_moves_a_block_whole_into_the_next_column()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        var first = page.Add(multicol, "div", BlockStyle);
        var kept = page.Add(multicol, "div", BlockStyle with { BreakInside = BreakInside.Avoid });
        foreach (var parent in (Element[])[first, kept])
        {
            for (var i = 0; i < 3; i++)
            {
                page.Add(parent, "p", Height(20));
            }
        }

        page.Add(multicol, "div", Height(20));

        var tree = page.Layout();

        var placed = tree.BoxOf(kept);
        Assert.Equal((400f, 0f, 60f), (placed.X, placed.Y, placed.Height));
        Assert.Equal(80, tree.BoxOf(multicol).Height);
    }

    [Fact]
    public void Break_before_column_forces_a_column_break()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        page.Add(multicol, "div", Height(10));
        // Without the break the four blocks balance two by two.
        var second = page.Add(multicol, "div", Height(10) with { BreakBefore = BreakBetween.Column });
        page.Add(multicol, "div", Height(10));
        var fourth = page.Add(multicol, "div", Height(10));

        var tree = page.Layout();

        Assert.Equal((400f, 0f), (tree.BoxOf(second).X, tree.BoxOf(second).Y));
        Assert.Equal((400f, 20f), (tree.BoxOf(fourth).X, tree.BoxOf(fourth).Y));
        Assert.Equal(30, tree.BoxOf(multicol).Height);
    }

    [Fact]
    public void Floats_and_positioned_descendants_stay_in_their_column()
    {
        var page = new LayoutHarness();
        var multicol = page.Add(page.Body, "div", Columns(2));
        page.Add(multicol, "div", Height(50));
        var second = page.Add(multicol, "div", Height(50) with { Position = Position.Relative });
        var floated = page.Add(second, "span", BlockStyle with { Float = Float.Left, Width = Px(20), Height = Px(20) });
        var positioned = page.Add(second, "span", BlockStyle with
        {
            Position = Position.Absolute, Top = Px(10), Left = Px(30), Width = Px(10), Height = Px(10),
        });

        var tree = page.Layout();

        Assert.Equal((400f, 0f), (tree.BoxOf(floated).X, tree.BoxOf(floated).Y));
        Assert.Equal((430f, 10f), (tree.BoxOf(positioned).X, tree.BoxOf(positioned).Y));
    }
}
