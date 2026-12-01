using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

public sealed class FlexLayoutTests
{
    private static readonly ComputedStyle Flex = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) };
    private static readonly ComputedStyle InlineFlex = BlockStyle with { Display = new(DisplayOutside.Inline, DisplayInside.Flex, false) };

    private static ComputedStyle Item(float width, float height) => BlockStyle with { Width = Px(width), Height = Px(height) };

    private static ComputedStyle Basis(float basis) => BlockStyle with { FlexBasis = Px(basis), Height = Px(10) };

    [Fact]
    public void Row_places_items_side_by_side_and_stretches_them_to_the_line()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", BlockStyle with { Width = Px(100), Height = Px(40) });
        var b = page.Add(flex, "div", BlockStyle with { Width = Px(50) });

        var tree = page.Layout();

        Assert.Equal((0f, 0f, 100f, 40f), Rect(tree, a));
        Assert.Equal((100f, 0f, 50f, 40f), Rect(tree, b));
        Assert.Equal(40, tree.BoxOf(flex).Height);
        Assert.Equal(800, tree.BoxOf(flex).Width);
    }

    [Fact]
    public void Row_reverse_starts_at_the_right_edge()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.RowReverse });
        var a = page.Add(flex, "div", Item(100, 10) with { MarginRight = Px(5) });
        var b = page.Add(flex, "div", Item(50, 10));

        var tree = page.Layout();

        Assert.Equal(695, tree.BoxOf(a).X);
        Assert.Equal(645, tree.BoxOf(b).X);
    }

    [Fact]
    public void Column_stacks_items_and_stretches_their_width()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.Column, PaddingLeft = new(10, false) });
        var a = page.Add(flex, "div", BlockStyle with { Height = Px(30), MarginBottom = Px(5) });
        var b = page.Add(flex, "div", BlockStyle with { Height = Px(20), MarginTop = Px(5) });
        var c = page.Add(flex, "div", Item(100, 10) with { AlignSelf = AlignSelf.Center });

        var tree = page.Layout();

        Assert.Equal((10f, 0f, 790f, 30f), Rect(tree, a));
        // Margins of flex items never collapse.
        Assert.Equal((10f, 40f, 790f, 20f), Rect(tree, b));
        Assert.Equal((10f + 345f, 60f, 100f, 10f), Rect(tree, c));
        Assert.Equal(70, tree.BoxOf(flex).Height);
    }

    [Fact]
    public void Column_reverse_starts_at_the_bottom_of_a_definite_height()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.ColumnReverse, Height = Px(200) });
        var a = page.Add(flex, "div", BlockStyle with { Height = Px(30) });
        var b = page.Add(flex, "div", BlockStyle with { Height = Px(20) });

        var tree = page.Layout();

        Assert.Equal(170, tree.BoxOf(a).Y);
        Assert.Equal(150, tree.BoxOf(b).Y);
    }

    [Fact]
    public void Column_items_grow_into_a_definite_height()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.Column, Height = Px(300) });
        var header = page.Add(flex, "div", BlockStyle with { Height = Px(50) });
        var main = page.Add(flex, "div", BlockStyle with { FlexGrow = 1 });
        var footer = page.Add(flex, "div", BlockStyle with { Height = Px(30) });

        var tree = page.Layout();

        Assert.Equal((0f, 50f, 800f, 220f), Rect(tree, main));
        Assert.Equal(270, tree.BoxOf(footer).Y);
        Assert.Equal(0, tree.BoxOf(header).Y);
    }

    [Fact]
    public void Order_changes_the_placement_but_not_the_tree()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", Item(100, 10) with { Order = 2 });
        var b = page.Add(flex, "div", Item(100, 10) with { Order = -1 });
        var c = page.Add(flex, "div", Item(100, 10));

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(a).X);
        Assert.Equal(0, tree.BoxOf(b).X);
        Assert.Equal(100, tree.BoxOf(c).X);
    }

    [Fact]
    public void Flex_grow_shares_the_free_space_by_factor()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", Basis(100) with { FlexGrow = 1 });
        var b = page.Add(flex, "div", Basis(100) with { FlexGrow = 3 });

        var tree = page.Layout();

        Assert.Equal(250, tree.BoxOf(a).Width);
        Assert.Equal((250f, 550f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void Flex_grow_factors_below_one_take_only_their_share()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", Basis(200) with { FlexGrow = 0.25f });

        Assert.Equal(200 + 600 * 0.25f, page.Layout().BoxOf(a).Width);
    }

    [Fact]
    public void Flex_shrink_is_weighted_by_the_base_size()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(300) });
        var a = page.Add(flex, "div", Basis(200));
        var b = page.Add(flex, "div", Basis(400));

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(a).Width);
        Assert.Equal((100f, 200f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void Max_width_freezes_a_growing_item_and_the_rest_takes_the_space()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", Basis(0) with { FlexGrow = 1, MaxWidth = new MaxSize(100, LengthKind.Length) });
        var b = page.Add(flex, "div", Basis(0) with { FlexGrow = 1 });

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(a).Width);
        Assert.Equal(700, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Min_width_freezes_a_shrinking_item_and_the_rest_shrinks_more()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(300) });
        var a = page.Add(flex, "div", Basis(200) with { MinWidth = Px(180) });
        var b = page.Add(flex, "div", Basis(200));

        var tree = page.Layout();

        Assert.Equal(180, tree.BoxOf(a).Width);
        Assert.Equal(120, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Flex_shrink_zero_keeps_the_base_size()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(300) });
        var a = page.Add(flex, "div", Basis(200) with { FlexShrink = 0 });
        var b = page.Add(flex, "div", Basis(200));

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(a).Width);
        Assert.Equal(100, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Flex_basis_auto_takes_the_width_and_a_percentage_the_container()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", Item(120, 10) with { FlexShrink = 0 });
        var b = page.Add(flex, "div", BlockStyle with { FlexBasis = Percent(25), Width = Px(10), Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(120, tree.BoxOf(a).Width);
        Assert.Equal(200, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Flex_basis_auto_without_a_width_is_the_content_size()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var a = page.Add(flex, "div", BlockStyle);
        page.AddText(a, "hello");

        Assert.Equal(40, page.Layout().BoxOf(a).Width);
    }

    [Fact]
    public void Automatic_minimum_size_keeps_an_item_from_shrinking_below_its_longest_word()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(100) });
        var a = page.Add(flex, "div", BlockStyle);
        page.AddText(a, "aaaaaaaaaa bb");
        var b = page.Add(flex, "div", Basis(100));

        var tree = page.Layout();

        // a: base 104 (max-content), minimum 80 ("aaaaaaaaaa"); it freezes at 80 and b takes the rest of the overflow.
        Assert.Equal(80, tree.BoxOf(a).Width);
        Assert.Equal(20, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Overflow_hidden_drops_the_automatic_minimum_size()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(100) });
        var a = page.Add(flex, "div", BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden, FlexBasis = Px(100) });
        page.AddText(a, "aaaaaaaaaa");
        var b = page.Add(flex, "div", Basis(100));

        var tree = page.Layout();

        Assert.Equal(50, tree.BoxOf(a).Width);
        Assert.Equal(50, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Items_with_a_fixed_width_shrink_below_it()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(300) });
        var a = page.Add(flex, "div", Item(200, 10));
        var b = page.Add(flex, "div", Item(200, 10));

        var tree = page.Layout();

        Assert.Equal(150, tree.BoxOf(a).Width);
        Assert.Equal((150f, 150f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void A_fixed_width_sidebar_shrinks_next_to_a_growing_main_area()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(150) });
        var aside = page.Add(flex, "div", BlockStyle with { Width = Px(180) });
        page.AddText(aside, "aaaa");
        var main = page.Add(flex, "div", BlockStyle with { FlexGrow = 1, FlexBasis = Px(0) });
        page.AddText(main, "bbbbbbbbbb");

        var tree = page.Layout();

        // main keeps its automatic minimum (80, the longest word); the sidebar shrinks from 180 to the remaining 70.
        Assert.Equal(70, tree.BoxOf(aside).Width);
        Assert.Equal((70f, 80f), (tree.BoxOf(main).X, tree.BoxOf(main).Width));
    }

    [Fact]
    public void A_fixed_width_item_does_not_shrink_below_its_longest_word()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(100) });
        var a = page.Add(flex, "div", BlockStyle with { Width = Px(200) });
        page.AddText(a, "aaaaaaaaaa");
        var b = page.Add(flex, "div", Basis(100));

        var tree = page.Layout();

        // The automatic minimum is the smaller of the width (200) and the min-content size (80).
        Assert.Equal(80, tree.BoxOf(a).Width);
        Assert.Equal(20, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Column_items_with_a_fixed_height_shrink_below_it()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.Column, Height = Px(100) });
        var a = page.Add(flex, "div", BlockStyle with { Height = Px(80) });
        var b = page.Add(flex, "div", BlockStyle with { Height = Px(80) });
        page.AddText(b, "x");

        var tree = page.Layout();

        Assert.Equal((0f, 50f), (tree.BoxOf(a).Y, tree.BoxOf(a).Height));
        Assert.Equal((50f, 50f), (tree.BoxOf(b).Y, tree.BoxOf(b).Height));
    }

    [Fact]
    public void Flex_basis_content_uses_the_content_size_instead_of_the_width()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var content = page.Add(flex, "div", BlockStyle with { Width = Px(200), FlexBasis = new(0, LengthKind.Content), PaddingLeft = new(4, false) });
        page.AddText(content, "hello");
        var auto = page.Add(flex, "div", BlockStyle with { Width = Px(200) });
        page.AddText(auto, "hello");

        var tree = page.Layout();

        Assert.Equal(4 + 40, tree.BoxOf(content).Width);
        Assert.Equal(200, tree.BoxOf(auto).Width);
    }

    [Fact]
    public void Flex_basis_content_in_a_column_uses_the_content_height()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = FlexDirection.Column });
        var a = page.Add(flex, "div", BlockStyle with { Height = Px(100), FlexBasis = new(0, LengthKind.Content) });
        page.AddText(a, "hi");

        var tree = page.Layout();

        Assert.Equal(16, tree.BoxOf(a).Height);
        Assert.Equal(16, tree.BoxOf(flex).Height);
    }

    [Fact]
    public void Overflow_clip_keeps_the_automatic_minimum_size()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(100) });
        var a = page.Add(flex, "div", BlockStyle with { OverflowX = Overflow.Clip, OverflowY = Overflow.Clip, FlexBasis = Px(100) });
        page.AddText(a, "aaaaaaaaaa");
        var b = page.Add(flex, "div", Basis(100));

        var tree = page.Layout();

        Assert.Equal(80, tree.BoxOf(a).Width);
        Assert.Equal(20, tree.BoxOf(b).Width);
    }

    [Fact]
    public void Flex_items_keep_the_margins_of_their_children_inside()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        var item = page.Add(flex, "div", BlockStyle);
        var child = page.Add(item, "div", BlockStyle with { Height = Px(10), MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal((0f, 30f), (tree.BoxOf(item).Y, tree.BoxOf(item).Height));
        Assert.Equal(20, tree.BoxOf(child).Y);
    }

    [Fact]
    public void Gap_separates_items_and_lines()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with
        {
            Width = Px(250), FlexWrap = FlexWrap.Wrap, ColumnGap = new(10, false), RowGap = new(20, false),
        });
        var a = page.Add(flex, "div", Item(100, 30));
        var b = page.Add(flex, "div", Item(100, 30));
        var c = page.Add(flex, "div", Item(100, 30));

        var tree = page.Layout();

        Assert.Equal((0f, 0f), (tree.BoxOf(a).X, tree.BoxOf(a).Y));
        Assert.Equal((110f, 0f), (tree.BoxOf(b).X, tree.BoxOf(b).Y));
        Assert.Equal((0f, 50f), (tree.BoxOf(c).X, tree.BoxOf(c).Y));
        Assert.Equal(80, tree.BoxOf(flex).Height);
    }

    [Fact]
    public void Nowrap_keeps_all_items_on_one_line()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(250) });
        var items = Enumerable.Range(0, 3).Select(_ => page.Add(flex, "div", Item(100, 30) with { FlexShrink = 0 })).ToList();

        var tree = page.Layout();

        Assert.Equal([0f, 100f, 200f], items.Select(i => tree.BoxOf(i).X));
        Assert.All(items, i => Assert.Equal(0, tree.BoxOf(i).Y));
    }

    [Fact]
    public void Wrap_reverse_stacks_lines_from_the_bottom()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(250), FlexWrap = FlexWrap.WrapReverse });
        var a = page.Add(flex, "div", Item(150, 30));
        var b = page.Add(flex, "div", Item(150, 20));

        var tree = page.Layout();

        Assert.Equal(20, tree.BoxOf(a).Y);
        Assert.Equal(0, tree.BoxOf(b).Y);
        Assert.Equal(50, tree.BoxOf(flex).Height);
    }

    [Theory]
    [InlineData(AlignContent.FlexStart, 0, 30)]
    [InlineData(AlignContent.FlexEnd, 140, 170)]
    [InlineData(AlignContent.Center, 70, 100)]
    [InlineData(AlignContent.SpaceBetween, 0, 170)]
    [InlineData(AlignContent.SpaceAround, 35, 135)]
    [InlineData(AlignContent.SpaceEvenly, 140f / 3, 30 + 280f / 3)]
    public void Align_content_distributes_the_free_space_between_lines(AlignContent alignContent, float firstY, float secondY)
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with
        {
            Width = Px(250), Height = Px(200), FlexWrap = FlexWrap.Wrap, AlignContent = alignContent,
        });
        var a = page.Add(flex, "div", Item(150, 30));
        var b = page.Add(flex, "div", Item(150, 30));

        var tree = page.Layout();

        Assert.Equal(firstY, tree.BoxOf(a).Y, 3);
        Assert.Equal(secondY, tree.BoxOf(b).Y, 3);
    }

    [Fact]
    public void Align_content_stretch_grows_the_lines_and_their_stretched_items()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(250), Height = Px(200), FlexWrap = FlexWrap.Wrap });
        var a = page.Add(flex, "div", BlockStyle with { Width = Px(150), MinHeight = Px(30) });
        var b = page.Add(flex, "div", Item(150, 50));

        var tree = page.Layout();

        // Free space 120 is split between the two lines: 30 + 60 and 50 + 60.
        Assert.Equal((0f, 90f), (tree.BoxOf(a).Y, tree.BoxOf(a).Height));
        Assert.Equal((90f, 50f), (tree.BoxOf(b).Y, tree.BoxOf(b).Height));
    }

    [Theory]
    [InlineData(JustifyContent.FlexStart, 0, 100)]
    [InlineData(JustifyContent.FlexEnd, 600, 700)]
    [InlineData(JustifyContent.Center, 300, 400)]
    [InlineData(JustifyContent.SpaceBetween, 0, 700)]
    [InlineData(JustifyContent.SpaceAround, 150, 550)]
    [InlineData(JustifyContent.SpaceEvenly, 200, 500)]
    public void Justify_content_distributes_the_free_main_space(JustifyContent justify, float firstX, float secondX)
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { JustifyContent = justify });
        var a = page.Add(flex, "div", Item(100, 10));
        var b = page.Add(flex, "div", Item(100, 10));

        var tree = page.Layout();

        Assert.Equal(firstX, tree.BoxOf(a).X);
        Assert.Equal(secondX, tree.BoxOf(b).X);
    }

    [Fact]
    public void Space_between_with_overflow_falls_back_to_flex_start()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Width = Px(150), JustifyContent = JustifyContent.SpaceBetween });
        var a = page.Add(flex, "div", Item(100, 10) with { FlexShrink = 0 });
        var b = page.Add(flex, "div", Item(100, 10) with { FlexShrink = 0 });

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(a).X);
        Assert.Equal(100, tree.BoxOf(b).X);
    }

    [Theory]
    [InlineData(AlignItems.FlexStart, 0, 10)]
    [InlineData(AlignItems.FlexEnd, 90, 10)]
    [InlineData(AlignItems.Center, 45, 10)]
    [InlineData(AlignItems.Stretch, 0, 100)]
    public void Align_items_places_items_in_the_cross_axis(AlignItems alignItems, float y, float height)
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Height = Px(100), AlignItems = alignItems });
        var a = page.Add(flex, "div", BlockStyle with { Width = Px(50), MinHeight = Px(10) });

        var placed = page.Layout().BoxOf(a);

        Assert.Equal((y, height), (placed.Y, placed.Height));
    }

    [Fact]
    public void Align_self_overrides_align_items_and_stretch_respects_max_height()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Height = Px(100), AlignItems = AlignItems.Center });
        var a = page.Add(flex, "div", BlockStyle with { Width = Px(50), AlignSelf = AlignSelf.Stretch, MaxHeight = new MaxSize(60, LengthKind.Length) });
        var b = page.Add(flex, "div", Item(50, 20) with { AlignSelf = AlignSelf.FlexEnd });
        var c = page.Add(flex, "div", Item(50, 20));

        var tree = page.Layout();

        Assert.Equal((0f, 60f), (tree.BoxOf(a).Y, tree.BoxOf(a).Height));
        Assert.Equal(80, tree.BoxOf(b).Y);
        Assert.Equal(40, tree.BoxOf(c).Y);
    }

    [Fact]
    public void Baseline_alignment_lines_up_the_first_baselines()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { AlignItems = AlignItems.Baseline });
        var big = page.Add(flex, "div", BlockStyle with { FontSize = 32 });
        page.AddText(big, "Big");
        var small = page.Add(flex, "div", BlockStyle with { PaddingTop = new(4, false) });
        page.AddText(small, "small");

        var tree = page.Layout();

        // Baselines: big 25.6 from its top, small 4 + 12.8 = 16.8, so small moves down by 8.8.
        var texts = tree.Texts();
        Assert.Equal(0, tree.BoxOf(big).Y);
        Assert.Equal(8.8f, tree.BoxOf(small).Y, 3);
        Assert.Equal(texts[0].Y + ((TextFragment)texts[0].Fragment).Baseline, texts[1].Y + ((TextFragment)texts[1].Fragment).Baseline, 3);
        Assert.Equal(32, tree.BoxOf(flex).Height, 3);
    }

    [Fact]
    public void Baseline_alignment_with_wrap_reverse_lines_up_the_baselines()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexWrap = FlexWrap.WrapReverse, AlignItems = AlignItems.Baseline });
        var big = page.Add(flex, "div", BlockStyle with { FontSize = 32 });
        page.AddText(big, "Big");
        var small = page.Add(flex, "div", BlockStyle with { PaddingTop = new(4, false) });
        page.AddText(small, "small");

        var tree = page.Layout();

        // The cross-start edge is the bottom: big (6.4 from its bottom to the baseline) sits flush there, small moves to 8.8.
        var texts = tree.Texts();
        Assert.Equal(0, tree.BoxOf(big).Y, 3);
        Assert.Equal(8.8f, tree.BoxOf(small).Y, 3);
        Assert.Equal(texts[0].Y + ((TextFragment)texts[0].Fragment).Baseline, texts[1].Y + ((TextFragment)texts[1].Fragment).Baseline, 3);
    }

    [Fact]
    public void Auto_margins_take_the_free_space_before_justify_content()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Height = Px(100), JustifyContent = JustifyContent.Center });
        var logo = page.Add(flex, "div", Item(100, 20));
        var push = page.Add(flex, "div", Item(100, 20) with { MarginLeft = Auto });
        var centred = page.Add(flex, "div", Item(100, 20) with { MarginTop = Auto, MarginBottom = Auto });

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(logo).X);
        Assert.Equal(600, tree.BoxOf(push).X);
        Assert.Equal((700f, 40f), (tree.BoxOf(centred).X, tree.BoxOf(centred).Y));
    }

    [Fact]
    public void Auto_margins_centre_a_card_in_both_axes()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Height = Px(400) });
        var card = page.Add(flex, "div", Item(200, 100) with { MarginLeft = Auto, MarginRight = Auto, MarginTop = Auto, MarginBottom = Auto });

        var placed = page.Layout().BoxOf(card);

        Assert.Equal((300f, 150f), (placed.X, placed.Y));
    }

    [Fact]
    public void Text_directly_in_a_flex_container_becomes_an_anonymous_item()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        page.AddText(flex, "left ");
        var right = page.Add(flex, "div", Item(100, 10));

        var tree = page.Layout();

        var container = (BoxFragment)tree.BoxOf(flex).Fragment;
        var anonymous = (BoxFragment)container.Children[0];
        Assert.Null(anonymous.Node);
        Assert.Equal(32, anonymous.Size.Width);
        Assert.Equal(32, tree.BoxOf(right).X);
        Assert.Equal("left", FragmentQueries.TextOf(Assert.Single(tree.Texts())));
    }

    [Fact]
    public void Nested_flex_containers_lay_out_inside_their_item()
    {
        var page = new LayoutHarness();
        var outer = page.Add(page.Body, "div", Flex);
        var sidebar = page.Add(outer, "div", Item(200, 50));
        var inner = page.Add(outer, "div", Flex with { FlexGrow = 1, FlexDirection = FlexDirection.Column, PaddingLeft = new(10, false) });
        var top = page.Add(inner, "div", BlockStyle with { Height = Px(20) });
        var bottom = page.Add(inner, "div", BlockStyle with { Height = Px(40) });

        var tree = page.Layout();

        Assert.Equal((200f, 600f, 60f), (tree.BoxOf(inner).X, tree.BoxOf(inner).Width, tree.BoxOf(inner).Height));
        Assert.Equal((210f, 0f, 590f), (tree.BoxOf(top).X, tree.BoxOf(top).Y, tree.BoxOf(top).Width));
        Assert.Equal(20, tree.BoxOf(bottom).Y);
        // The sidebar has a height, so it does not stretch to the 60px line.
        Assert.Equal(50, tree.BoxOf(sidebar).Height);
    }

    [Fact]
    public void Inline_flex_shrinks_to_fit_on_a_line()
    {
        var page = new LayoutHarness();
        var paragraph = page.Add(page.Body, "p", BlockStyle);
        page.AddText(paragraph, "ab ");
        var flex = page.Add(paragraph, "span", InlineFlex with { ColumnGap = new(4, false) });
        var a = page.Add(flex, "span", BlockStyle);
        page.AddText(a, "one");
        var b = page.Add(flex, "span", BlockStyle);
        page.AddText(b, "two");

        var tree = page.Layout();

        Assert.Equal(24 + 4 + 24, tree.BoxOf(flex).Width);
        Assert.Equal(24, tree.BoxOf(flex).X);
        Assert.Equal(24 + 24 + 4, tree.BoxOf(b).X);
    }

    [Theory]
    [InlineData(FlexDirection.Row, FlexWrap.NoWrap, 24 + 6 + 48, 24 + 6 + 80)]
    [InlineData(FlexDirection.Row, FlexWrap.Wrap, 48, 24 + 6 + 80)]
    [InlineData(FlexDirection.Column, FlexWrap.NoWrap, 48, 80)]
    public void Intrinsic_sizes_follow_direction_and_wrapping(FlexDirection direction, FlexWrap wrap, float min, float max)
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { FlexDirection = direction, FlexWrap = wrap, ColumnGap = new(6, false) });
        page.AddText(page.Add(flex, "div", BlockStyle), "one");
        page.AddText(page.Add(flex, "div", BlockStyle), "abc defghi");
        var box = page.BuildBoxes().Children[0].Children[0].Children[0];
        var fonts = new FixedAdvanceFontSystem();
        var dispatcher = new LayoutDispatcher(Contexts(), fonts, new FixedAdvanceShaper(fonts), new SpaceLineBreaker(),
            new LayoutEnvironment(new Size(800, 600), 1));

        // Items: "one" 24/24, "abc defghi" 48/80; the column gap counts only between items in a row.
        Assert.IsType<FlexContainerBox>(box);
        Assert.Equal(new IntrinsicSizes(min, max), dispatcher.GetIntrinsicSizes(box));
    }

    private static (float X, float Y, float Width, float Height) Rect(FragmentTree tree, Dom.Node node)
    {
        var placed = tree.BoxOf(node);
        return (placed.X, placed.Y, placed.Width, placed.Height);
    }
}
