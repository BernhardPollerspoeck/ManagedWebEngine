using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Floats and clear (CSS 2.2 §9.5): placement, shortened line boxes, clearance, BFC roots and intrinsic sizes.</summary>
public sealed class FloatLayoutTests
{
    private static ComputedStyle FloatStyle(Float side, float width, float height) =>
        BlockStyle with { Float = side, Width = Px(width), Height = Px(height) };

    [Fact]
    public void A_left_float_sits_at_the_left_and_a_right_float_at_the_right()
    {
        var page = new LayoutHarness();
        var left = page.Add(page.Body, "div", FloatStyle(Float.Left, 100, 50));
        var right = page.Add(page.Body, "div", FloatStyle(Float.Right, 120, 30));

        var tree = page.Layout();

        Assert.Equal((0f, 0f), (tree.BoxOf(left).X, tree.BoxOf(left).Y));
        Assert.Equal((680f, 0f), (tree.BoxOf(right).X, tree.BoxOf(right).Y));
    }

    [Fact]
    public void Floats_stack_side_by_side_and_one_that_does_not_fit_moves_down()
    {
        var page = new LayoutHarness();
        var first = page.Add(page.Body, "div", FloatStyle(Float.Left, 300, 50));
        var second = page.Add(page.Body, "div", FloatStyle(Float.Left, 300, 30));
        var third = page.Add(page.Body, "div", FloatStyle(Float.Left, 300, 20));

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(first).X);
        Assert.Equal((300f, 0f), (tree.BoxOf(second).X, tree.BoxOf(second).Y));
        // Beside the first float, below the second one (as high as possible, then as far left as possible).
        Assert.Equal((300f, 30f), (tree.BoxOf(third).X, tree.BoxOf(third).Y));
    }

    [Fact]
    public void Lines_next_to_a_float_are_shorter_and_lines_below_it_use_the_full_width()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(200) });
        page.Add(p, "span", FloatStyle(Float.Left, 120, 32));
        page.AddText(p, "aaaa bbbb cccc dddd eeee");

        var tree = page.Layout();

        var lines = tree.Lines(p);
        Assert.Equal([120f, 120f, 0f], lines.Select(l => l.X));
        Assert.Equal([80f, 80f, 200f], lines.Select(l => l.Width));
        Assert.Equal(["aaaa bbbb", "cccc dddd", "eeee"], tree.Texts().Select(FragmentQueries.TextOf));
    }

    [Fact]
    public void A_right_float_shortens_lines_from_the_right()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(200) });
        page.Add(p, "span", FloatStyle(Float.Right, 120, 16));
        page.AddText(p, "aaaa bbbb cccc");

        var tree = page.Layout();

        var lines = tree.Lines(p);
        Assert.Equal([(0f, 80f, 0f), (0f, 200f, 16f)], lines.Select(l => (l.X, l.Width, l.Y)));
    }

    [Fact]
    public void A_line_whose_content_does_not_fit_beside_a_float_moves_down_below_it()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle with { Width = Px(200) });
        page.Add(p, "span", FloatStyle(Float.Left, 160, 40));
        page.AddText(p, "abcdefgh");

        var tree = page.Layout();

        var line = Assert.Single(tree.Lines(p));
        Assert.Equal((0f, 40f, 200f), (line.X, line.Y, line.Width));
    }

    [Fact]
    public void Floats_in_an_earlier_paragraph_shorten_the_lines_of_the_next_one()
    {
        var page = new LayoutHarness();
        var first = page.Add(page.Body, "div", BlockStyle);
        var floated = page.Add(first, "div", FloatStyle(Float.Left, 100, 40));
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "text");

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(first).Height);
        Assert.Equal(0, tree.BoxOf(floated).Y);
        var line = Assert.Single(tree.Lines(p));
        Assert.Equal((100f, 0f), (line.X, line.Y));
    }

    [Fact]
    public void Floats_in_an_empty_block_with_a_bottom_margin_hang_at_its_top_edge()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", BlockStyle with { Height = Px(30), MarginBottom = Px(10) });
        var row = page.Add(page.Body, "div", BlockStyle with { MarginTop = Px(5), MarginBottom = Px(20) });
        var floated = page.Add(row, "div", FloatStyle(Float.Left, 100, 40));
        var p = page.Add(page.Body, "p", BlockStyle);
        page.AddText(p, "text");

        var tree = page.Layout();

        // The row's top border edge is below the collapsed 10px/5px margins; its own bottom margin does not move it.
        Assert.Equal(40, tree.BoxOf(row).Y);
        Assert.Equal(40, tree.BoxOf(floated).Y);
        // The paragraph follows the collapsed margins (10, 5, 20) and its line is beside the float.
        var line = Assert.Single(tree.Lines(p));
        Assert.Equal((100f, 50f), (line.X, line.Y));
    }

    [Theory]
    [InlineData(Clear.Left, 50)]
    [InlineData(Clear.Right, 80)]
    [InlineData(Clear.Both, 80)]
    public void Clear_moves_a_block_below_the_floats_of_its_side(Clear clear, float expectedY)
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", FloatStyle(Float.Left, 100, 50));
        page.Add(page.Body, "div", FloatStyle(Float.Right, 100, 80));
        var cleared = page.Add(page.Body, "div", BlockStyle with { Clear = clear, Height = Px(10), MarginTop = Px(20) });

        var tree = page.Layout();

        Assert.Equal(expectedY, tree.BoxOf(cleared).Y);
        Assert.Equal(800, tree.BoxOf(cleared).Width);
    }

    [Fact]
    public void Clearance_is_not_applied_when_the_block_is_already_below_the_floats()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.FlowRoot, false) });
        page.Add(parent, "div", FloatStyle(Float.Left, 100, 20));
        var cleared = page.Add(parent, "div", BlockStyle with { Clear = Clear.Both, Height = Px(10), MarginTop = Px(30) });

        Assert.Equal(30, page.Layout().BoxOf(cleared).Y);
    }

    [Fact]
    public void A_float_with_clear_goes_below_the_earlier_floats()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", FloatStyle(Float.Left, 100, 50));
        var second = page.Add(page.Body, "div", FloatStyle(Float.Left, 100, 20) with { Clear = Clear.Left });

        var tree = page.Layout();

        Assert.Equal((0f, 50f), (tree.BoxOf(second).X, tree.BoxOf(second).Y));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_block_formatting_context_root_is_placed_beside_floats_and_narrower(bool flowRoot)
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", FloatStyle(Float.Left, 150, 50));
        var style = flowRoot
            ? BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.FlowRoot, false), Height = Px(20) }
            : BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden, Height = Px(20) };
        var root = page.Add(page.Body, "div", style);

        var tree = page.Layout();

        Assert.Equal((150f, 0f), (tree.BoxOf(root).X, tree.BoxOf(root).Y));
        Assert.Equal(650, tree.BoxOf(root).Width);
    }

    [Fact]
    public void An_inline_block_sits_on_a_shortened_line_beside_a_float()
    {
        var page = new LayoutHarness();
        var p = page.Add(page.Body, "p", BlockStyle);
        page.Add(p, "span", FloatStyle(Float.Left, 150, 50));
        var inlineBlock = page.Add(p, "span", InlineBlockStyle with { Width = Px(40), Height = Px(10) });

        Assert.Equal(150, page.Layout().BoxOf(inlineBlock).X);
    }

    [Fact]
    public void A_block_formatting_context_root_that_does_not_fit_beside_a_float_moves_below_it()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", FloatStyle(Float.Left, 150, 50));
        var root = page.Add(page.Body, "div", BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden, Width = Px(700), Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal((0f, 50f), (tree.BoxOf(root).X, tree.BoxOf(root).Y));
    }

    [Fact]
    public void A_block_formatting_context_root_contains_its_floats_and_a_normal_block_does_not()
    {
        var page = new LayoutHarness();
        var normal = page.Add(page.Body, "div", BlockStyle);
        page.Add(normal, "div", FloatStyle(Float.Left, 100, 40));
        var flowRoot = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.FlowRoot, false) });
        page.Add(flowRoot, "div", FloatStyle(Float.Left, 100, 60));
        var hidden = page.Add(page.Body, "div", BlockStyle with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });
        page.Add(hidden, "div", FloatStyle(Float.Right, 100, 70));

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(normal).Height);
        Assert.Equal(60, tree.BoxOf(flowRoot).Height);
        Assert.Equal(70, tree.BoxOf(hidden).Height);
    }

    [Fact]
    public void A_flex_container_avoids_floats()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", FloatStyle(Float.Left, 200, 30));
        var flex = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) });
        page.Add(flex, "div", BlockStyle with { Width = Px(50), Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(200, tree.BoxOf(flex).X);
        Assert.Equal(600, tree.BoxOf(flex).Width);
    }

    [Fact]
    public void Float_does_not_apply_to_a_flex_item()
    {
        var page = new LayoutHarness();
        var red = new Color(255, 0, 0, 255);
        var green = new Color(0, 128, 0, 255);
        var flex = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) });
        page.Add(flex, "div", BlockStyle with { Width = Px(50), Height = Px(20), BackgroundColor = green });
        var item = page.Add(flex, "div", FloatStyle(Float.Right, 50, 20) with { BackgroundColor = red });
        var tree = page.Layout();

        var items = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600)).Items.ToList();

        Assert.Equal((50f, 0f), (tree.BoxOf(item).X, tree.BoxOf(item).Y));
        // Painted in tree order with the other items, not in the float step.
        Assert.True(items.FindIndex(i => i is FillRect { Color: var c } && c == green)
            < items.FindIndex(i => i is FillRect { Color: var c } && c == red));
    }

    [Fact]
    public void Margins_of_floats_do_not_collapse()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.FlowRoot, false), MarginTop = Px(5) });
        var first = page.Add(parent, "div", FloatStyle(Float.Left, 100, 20) with { MarginTop = Px(10), MarginBottom = Px(10) });
        var second = page.Add(parent, "div", FloatStyle(Float.Left, 100, 20) with { Clear = Clear.Left, MarginTop = Px(20), MarginLeft = Px(7) });

        var tree = page.Layout();

        Assert.Equal(5 + 10, tree.BoxOf(first).Y);
        // 10 below the first float's margin box plus its own 20: the margins add up.
        Assert.Equal(5 + 10 + 20 + 10 + 20, tree.BoxOf(second).Y);
        Assert.Equal(7, tree.BoxOf(second).X);
        Assert.Equal(10 + 20 + 10 + 20 + 20, tree.BoxOf(parent).Height);
    }

    [Fact]
    public void A_float_without_a_width_shrinks_to_fit_its_content()
    {
        var page = new LayoutHarness();
        var floated = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left });
        page.AddText(floated, "abc de");

        Assert.Equal(48, page.Layout().BoxOf(floated).Width);
    }

    [Fact]
    public void Intrinsic_sizes_count_floats_beside_the_text()
    {
        var page = new LayoutHarness();
        var shrink = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left });
        page.Add(shrink, "span", FloatStyle(Float.Left, 100, 20));
        page.AddText(shrink, "abcd ef");
        var narrow = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left, Clear = Clear.Both, Width = Px(0) });
        var inner = page.Add(narrow, "div", BlockStyle with { Float = Float.Left });
        page.Add(inner, "div", FloatStyle(Float.Left, 90, 10));
        page.AddText(inner, "ab");

        var tree = page.Layout();

        // max-content: the float plus the longest line beside it.
        Assert.Equal(100 + 56, tree.BoxOf(shrink).Width);
        // min-content: at least the widest float.
        Assert.Equal(90, tree.BoxOf(inner).Width);
    }

    [Fact]
    public void Intrinsic_sizes_put_a_float_beside_a_formatting_context_root_but_not_beside_a_block_that_flows_around_it()
    {
        // Acid2's eyes (#1483): a shrink-to-fit box with a float and a plain block after it is as wide as the wider of the two.
        var page = new LayoutHarness();
        var plain = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left });
        page.Add(plain, "div", FloatStyle(Float.Left, 120, 20));
        page.Add(plain, "div", BlockStyle with { Width = Px(100), Height = Px(20) });
        var root = page.Add(page.Body, "div", BlockStyle with { Float = Float.Left, Clear = Clear.Both });
        page.Add(root, "div", FloatStyle(Float.Left, 120, 20));
        page.Add(root, "div", BlockStyle with { Width = Px(100), Height = Px(20), OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden });

        var tree = page.Layout();

        Assert.Equal(120, tree.BoxOf(plain).Width);
        Assert.Equal(220, tree.BoxOf(root).Width);
    }

    [Fact]
    public void Hit_testing_and_the_scrollable_size_include_floats()
    {
        var page = new LayoutHarness();
        var holder = page.Add(page.Body, "div", BlockStyle);
        var floated = page.Add(holder, "div", FloatStyle(Float.Right, 100, 1000));
        var engine = new LayoutEngine(page.Services());

        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        Assert.Equal(1000, tree.DocumentSize.Height);
        Assert.Same(floated, engine.HitTest(tree, new Point(750, 900)));
        Assert.NotSame(floated, engine.HitTest(tree, new Point(650, 900)));
    }

    [Fact]
    public void Floats_are_painted_after_block_backgrounds_and_before_the_inline_content()
    {
        var page = new LayoutHarness();
        var red = new Color(255, 0, 0, 255);
        var green = new Color(0, 128, 0, 255);
        var p = page.Add(page.Body, "p", BlockStyle with { BackgroundColor = green });
        page.Add(p, "span", FloatStyle(Float.Left, 50, 50) with { BackgroundColor = red });
        page.AddText(p, "text");
        var tree = page.Layout();

        var items = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600)).Items.ToList();

        var paragraph = items.FindIndex(i => i is FillRect { Color: var c } && c == green);
        var floated = items.FindIndex(i => i is FillRect { Color: var c } && c == red);
        var text = items.FindIndex(i => i is DrawGlyphs);
        Assert.True(paragraph >= 0 && paragraph < floated && floated < text, $"{paragraph} {floated} {text}");
    }
}
