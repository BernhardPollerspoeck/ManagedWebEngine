using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

public sealed class BlockLayoutTests
{
    private static ComputedStyle Height(float px) => BlockStyle with { Height = Px(px) };

    [Fact]
    public void Nested_blocks_stack_inside_padding_and_borders()
    {
        var page = new LayoutHarness();
        var outer = page.Add(page.Body, "div", BlockStyle with
        {
            PaddingTop = new(10, false), PaddingLeft = new(10, false), PaddingRight = new(10, false), PaddingBottom = new(10, false),
            BorderTopWidth = 2, BorderLeftWidth = 2, BorderRightWidth = 2, BorderBottomWidth = 2,
        });
        var first = page.Add(outer, "div", Height(50));
        var second = page.Add(outer, "div", Height(30));

        var tree = page.Layout();

        Assert.Equal(new Placed(tree.BoxOf(first).Fragment, 12, 12), tree.BoxOf(first));
        Assert.Equal(776, tree.BoxOf(first).Width);
        Assert.Equal(62, tree.BoxOf(second).Y);
        Assert.Equal(800, tree.BoxOf(outer).Width);
        Assert.Equal(12 + 50 + 30 + 12, tree.BoxOf(outer).Height);
    }

    [Fact]
    public void Auto_margins_centre_a_block_with_a_width()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", Height(10) with { Width = Px(200), MarginLeft = Auto, MarginRight = Auto });

        var placed = page.Layout().BoxOf(box);

        Assert.Equal(300, placed.X);
        Assert.Equal(200, placed.Width);
    }

    [Fact]
    public void Auto_left_margin_pushes_a_block_to_the_right()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", Height(10) with { Width = Px(200), MarginLeft = Auto });

        Assert.Equal(600, page.Layout().BoxOf(box).X);
    }

    [Fact]
    public void Sibling_margins_collapse_to_the_larger()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10) with { MarginBottom = Px(20) });
        var second = page.Add(page.Body, "div", Height(10) with { MarginTop = Px(30) });

        Assert.Equal(40, page.Layout().BoxOf(second).Y);
    }

    [Fact]
    public void Positive_and_negative_sibling_margins_add_up()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10) with { MarginBottom = Px(20) });
        var second = page.Add(page.Body, "div", Height(10) with { MarginTop = Px(-5) });

        Assert.Equal(25, page.Layout().BoxOf(second).Y);
    }

    [Fact]
    public void First_child_top_margin_collapses_with_the_parent()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(10) });
        var child = page.Add(parent, "div", Height(10) with { MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(20, tree.BoxOf(parent).Y);
        Assert.Equal(20, tree.BoxOf(child).Y);
        Assert.Equal(10, tree.BoxOf(parent).Height);
    }

    [Fact]
    public void Parent_border_keeps_the_child_margin_inside()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(10), BorderTopWidth = 1 });
        var child = page.Add(parent, "div", Height(10) with { MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(10, tree.BoxOf(parent).Y);
        Assert.Equal(31, tree.BoxOf(child).Y);
        Assert.Equal(31, tree.BoxOf(parent).Height);
    }

    [Fact]
    public void Last_child_bottom_margin_collapses_through_an_auto_height_parent()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { MarginBottom = Px(5) });
        page.Add(parent, "div", Height(10) with { MarginBottom = Px(25) });
        var next = page.Add(page.Body, "div", Height(10));

        var tree = page.Layout();

        Assert.Equal(10, tree.BoxOf(parent).Height);
        Assert.Equal(35, tree.BoxOf(next).Y);
    }

    [Fact]
    public void Fixed_height_parent_keeps_the_last_child_bottom_margin_inside()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", Height(50));
        page.Add(parent, "div", Height(10) with { MarginBottom = Px(25) });
        var next = page.Add(page.Body, "div", Height(10));

        Assert.Equal(50, page.Layout().BoxOf(next).Y);
    }

    [Fact]
    public void Margins_of_an_empty_block_collapse_through_it()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10) with { MarginBottom = Px(10) });
        var empty = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(20), MarginBottom = Px(30) });
        var last = page.Add(page.Body, "div", Height(10));

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(empty).Height);
        Assert.Equal(40, tree.BoxOf(last).Y);
    }

    [Fact]
    public void Block_formatting_context_root_keeps_child_margins_inside()
    {
        var page = new LayoutHarness();
        var root = page.Add(page.Body, "div", BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        var child = page.Add(root, "div", Height(10) with { MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(root).Y);
        Assert.Equal(20, tree.BoxOf(child).Y);
        Assert.Equal(30, tree.BoxOf(root).Height);
    }

    [Fact]
    public void Percentages_resolve_against_the_containing_block_width()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", Height(10) with { Width = Percent(50), MarginLeft = Percent(10), PaddingTop = new(5, true) });

        var placed = page.Layout().BoxOf(box);

        Assert.Equal(400, placed.Width);
        Assert.Equal(80, placed.X);
        Assert.Equal(50, placed.Height);
    }

    [Fact]
    public void Percentage_height_needs_a_definite_containing_block_height()
    {
        var page = new LayoutHarness();
        var definite = page.Add(page.Body, "div", Height(200));
        var half = page.Add(definite, "div", BlockStyle with { Height = Percent(50) });
        var indefinite = page.Add(page.Body, "div", BlockStyle);
        var auto = page.Add(indefinite, "div", BlockStyle with { Height = Percent(50) });
        page.Add(auto, "div", Height(7));

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(half).Height);
        Assert.Equal(7, tree.BoxOf(auto).Height);
    }

    [Fact]
    public void Min_and_max_width_clamp_the_used_width()
    {
        var page = new LayoutHarness();
        var max = page.Add(page.Body, "div", Height(10) with { MaxWidth = new MaxSize(300, LengthKind.Length) });
        var min = page.Add(page.Body, "div", Height(10) with { Width = Px(100), MinWidth = Px(150) });

        var tree = page.Layout();

        Assert.Equal(300, tree.BoxOf(max).Width);
        Assert.Equal(150, tree.BoxOf(min).Width);
    }

    [Fact]
    public void Min_and_max_height_clamp_the_used_height()
    {
        var page = new LayoutHarness();
        var min = page.Add(page.Body, "div", BlockStyle with { MinHeight = Px(40) });
        var max = page.Add(page.Body, "div", Height(100) with { MaxHeight = new MaxSize(60, LengthKind.Length) });

        var tree = page.Layout();

        Assert.Equal(40, tree.BoxOf(min).Height);
        Assert.Equal(60, tree.BoxOf(max).Height);
    }

    [Fact]
    public void Box_sizing_border_box_includes_padding_and_borders()
    {
        var page = new LayoutHarness();
        var style = BlockStyle with
        {
            Width = Px(200), Height = Px(100), PaddingLeft = new(10, false), PaddingRight = new(10, false),
            BorderLeftWidth = 5, BorderRightWidth = 5, PaddingTop = new(10, false),
        };
        var content = page.Add(page.Body, "div", style);
        var border = page.Add(page.Body, "div", style with { BoxSizing = BoxSizing.BorderBox });

        var tree = page.Layout();

        Assert.Equal(new Size(230, 110), tree.BoxOf(content).Fragment.Size);
        Assert.Equal(new Size(200, 100), tree.BoxOf(border).Fragment.Size);
    }

    [Fact]
    public void Relative_position_offsets_the_box_without_moving_its_siblings()
    {
        var page = new LayoutHarness();
        var moved = page.Add(page.Body, "div", Height(10) with { Position = Position.Relative, Left = Px(15), Top = Px(-5) });
        var next = page.Add(page.Body, "div", Height(10));
        var right = page.Add(page.Body, "div", Height(10) with { Position = Position.Relative, Right = Px(20), Bottom = Px(4) });

        var tree = page.Layout();

        Assert.Equal((15f, -5f), (tree.BoxOf(moved).X, tree.BoxOf(moved).Y));
        Assert.Equal(10, tree.BoxOf(next).Y);
        Assert.Equal((-20f, 16f), (tree.BoxOf(right).X, tree.BoxOf(right).Y));
    }

    [Fact]
    public void Overflow_hidden_clips_and_does_not_grow_the_document()
    {
        var page = new LayoutHarness();
        var clip = page.Add(page.Body, "div", Height(100) with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        page.Add(clip, "div", Height(5000));

        var tree = page.Layout();

        Assert.True(((BoxFragment)tree.BoxOf(clip).Fragment).ClipsOverflow);
        Assert.Equal(new Size(800, 600), tree.DocumentSize);
    }

    [Fact]
    public void Tall_content_grows_the_scrollable_size_and_the_root_is_the_viewport()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(1500) with { Width = Px(900) });

        var tree = page.Layout();

        Assert.Equal(new Size(800, 600), tree.Root.Size);
        Assert.Equal(page.Document, tree.Root.Node);
        Assert.Equal(new Size(900, 1500), tree.DocumentSize);
    }

    [Fact]
    public void Outside_list_marker_sits_left_of_the_first_line()
    {
        var page = new LayoutHarness();
        var list = page.Add(page.Body, "ul", BlockStyle with { PaddingLeft = new(40, false) });
        page.AddText(page.Add(list, "li", ListItemStyle), "one");
        var second = page.Add(list, "li", ListItemStyle with { ListStyleType = ListStyleType.Decimal });
        page.AddText(second, "two");

        var tree = page.Layout();

        var markers = tree.All().Where(p => p.Fragment is BoxFragment { Box: ListMarkerBox }).ToList();
        Assert.Equal(2, markers.Count);
        Assert.Equal(40 - 16, markers[0].X);
        Assert.Equal(0, markers[0].Y);
        Assert.Equal("2. ", ((ListMarkerBox)((BoxFragment)markers[1].Fragment).Box).Text);
        Assert.Equal(40 - 24, markers[1].X);
        Assert.Equal(16, markers[1].Y);
    }

    [Fact]
    public void Intrinsic_sizes_are_the_widest_child_plus_own_padding()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", InlineBlockStyle with { PaddingLeft = new(5, false) });
        page.Add(box, "div", Height(10) with { Width = Px(120) });
        page.Add(box, "div", Height(10) with { Width = Px(60), MarginLeft = Px(70) });

        Assert.Equal(135, page.Layout().BoxOf(box).Width);
    }

    [Fact]
    public void Three_adjoining_margins_with_mixed_signs_collapse_to_largest_positive_plus_most_negative()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10) with { MarginBottom = Px(30) });
        var parent = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(-5) });
        var child = page.Add(parent, "div", Height(10) with { MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(35, tree.BoxOf(parent).Y);
        Assert.Equal(35, tree.BoxOf(child).Y);
    }

    [Fact]
    public void Mixed_sign_margins_through_an_empty_block_collapse_as_one_set()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10) with { MarginBottom = Px(30) });
        page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(-10), MarginBottom = Px(20) });
        var last = page.Add(page.Body, "div", Height(10));

        Assert.Equal(30, page.Layout().BoxOf(last).Y);
    }

    [Fact]
    public void Mixed_sign_margins_collapse_exactly_through_two_nested_boxes()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Height(10));
        var outer = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(30) });
        var middle = page.Add(outer, "div", BlockStyle with { MarginTop = Px(-5) });
        var inner = page.Add(middle, "div", Height(10) with { MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(35, tree.BoxOf(outer).Y);
        Assert.Equal(35, tree.BoxOf(inner).Y);
    }

    [Fact]
    public void Min_height_keeps_the_last_child_bottom_margin_inside()
    {
        var page = new LayoutHarness();
        var main = page.Add(page.Body, "main", BlockStyle with { MinHeight = Px(100) });
        page.Add(main, "p", Height(20) with { MarginBottom = Px(16) });
        var next = page.Add(page.Body, "div", Height(10));

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(main).Height);
        Assert.Equal(100, tree.BoxOf(next).Y);
    }

    [Fact]
    public void Percentage_height_that_behaves_as_auto_lets_the_last_child_bottom_margin_escape()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { Height = Percent(50) });
        page.Add(parent, "div", Height(10) with { MarginBottom = Px(25) });
        var next = page.Add(page.Body, "div", Height(10));

        var tree = page.Layout();

        Assert.Equal(10, tree.BoxOf(parent).Height);
        Assert.Equal(35, tree.BoxOf(next).Y);
    }
}
