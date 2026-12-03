using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Positioned;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>position: sticky: the offset computation, and the offset applied when painting and hit testing.</summary>
public sealed class StickyPositionTests
{
    private static readonly ComputedStyle Sticky = BlockStyle with { Position = Position.Sticky };

    // A 100×20 box in a containing block from y 0 to 1000 (x 0 to 800), the view 600×400 scrolled to (0, 300).
    private static readonly Rect Block = new(0, 0, 800, 1000);
    private static readonly Rect View = new(0, 300, 600, 400);

    [Fact]
    public void Top_moves_the_box_down_to_the_view_top_plus_the_inset()
    {
        var offset = StickyPosition.Offset(Sticky with { Top = Px(10) }, new Rect(0, 100, 100, 20), Block, View);

        Assert.Equal(new Point(0, 210), offset);
    }

    [Fact]
    public void A_box_inside_the_view_or_without_insets_stays_where_layout_put_it()
    {
        Assert.Equal(default, StickyPosition.Offset(Sticky with { Top = Px(10) }, new Rect(0, 500, 100, 20), Block, View));
        Assert.Equal(default, StickyPosition.Offset(Sticky, new Rect(0, 100, 100, 20), Block, View));
    }

    [Fact]
    public void Bottom_moves_the_box_up_to_the_view_bottom_minus_the_inset()
    {
        var offset = StickyPosition.Offset(Sticky with { Bottom = Px(10) }, new Rect(0, 900, 100, 20), Block, View);

        // The view ends at 700, minus 10: the box's bottom edge moves from 920 to 690.
        Assert.Equal(new Point(0, -230), offset);
    }

    [Fact]
    public void Left_and_right_move_the_box_along_the_horizontal_axis()
    {
        var view = new Rect(200, 0, 300, 1000);

        Assert.Equal(new Point(105, 0), StickyPosition.Offset(Sticky with { Left = Px(5) }, new Rect(100, 0, 100, 20), Block, view));
        Assert.Equal(new Point(-205, 0), StickyPosition.Offset(Sticky with { Right = Px(5) }, new Rect(600, 0, 100, 20), Block, view));
    }

    [Fact]
    public void Percent_insets_resolve_against_the_scrollport()
    {
        var offset = StickyPosition.Offset(Sticky with { Top = Percent(10) }, new Rect(0, 100, 100, 20), Block, View);

        Assert.Equal(new Point(0, 240), offset);
    }

    [Fact]
    public void The_margin_box_never_leaves_the_containing_block()
    {
        var block = new Rect(0, 0, 800, 300);

        // Top: the box (and its 10px bottom margin) stops at the containing block's end, 300.
        var down = StickyPosition.Offset(Sticky with { Top = Px(0), MarginBottom = Px(10) }, new Rect(0, 100, 100, 20), block, View);
        Assert.Equal(new Point(0, 170), down);

        // Bottom: the box (and its 10px top margin) stops at the containing block's start.
        var up = StickyPosition.Offset(Sticky with { Bottom = Px(0), MarginTop = Px(10) }, new Rect(0, 900, 100, 20),
            new Rect(0, 800, 800, 200), View);
        Assert.Equal(new Point(0, -90), up);
    }

    [Fact]
    public void Top_wins_over_bottom_when_both_apply()
    {
        var offset = StickyPosition.Offset(Sticky with { Top = Px(0), Bottom = Px(0) }, new Rect(0, 100, 100, 20), Block, View);

        Assert.Equal(new Point(0, 200), offset);
    }

    [Fact]
    public void A_sticky_header_is_painted_and_hit_at_the_top_of_the_scrolled_viewport()
    {
        var page = new LayoutHarness();
        var header = page.Add(page.Body, "header", Sticky with { Height = Px(20), Top = Px(0), BackgroundColor = new Color(1, 2, 3, 255) });
        var content = page.Add(page.Body, "div", BlockStyle with { Height = Px(2000) });
        var tree = page.Layout();
        var engine = new LayoutEngine(page.Services());

        // Layout keeps the header in flow: the content starts below it.
        Assert.Equal(0, tree.BoxOf(header).Y);
        Assert.Equal(20, tree.BoxOf(content).Y);

        var list = new PaintPhase().BuildDisplayList(tree, new Rect(0, 300, 800, 600), null, null);
        Assert.Equal(0, HeaderFill(list).Rect.Y);
        Assert.Same(header, engine.HitTest(tree, new Point(10, 310), new Point(0, 300), null));
        Assert.Same(content, engine.HitTest(tree, new Point(10, 330), new Point(0, 300), null));
    }

    [Fact]
    public void A_sticky_box_sticks_to_its_nearest_scroll_container_inside_another()
    {
        var page = new LayoutHarness();
        var outer = page.Add(page.Body, "div", BlockStyle with { Height = Px(200), OverflowX = Overflow.Hidden, OverflowY = Overflow.Auto });
        page.Add(outer, "div", BlockStyle with { Height = Px(50) });
        var inner = page.Add(outer, "div", BlockStyle with { Height = Px(100), OverflowX = Overflow.Hidden, OverflowY = Overflow.Auto });
        var header = page.Add(inner, "div", Sticky with { Height = Px(20), Top = Px(0), BackgroundColor = new Color(1, 2, 3, 255) });
        page.Add(inner, "div", BlockStyle with { Height = Px(400) });
        page.Add(outer, "div", BlockStyle with { Height = Px(500) });
        var tree = page.Layout();
        var engine = new LayoutEngine(page.Services());

        // Both scrolled: the inner scroll area sits at 50 - 30 = 20, its header sticks to its top instead of moving to -100.
        var both = new Dictionary<Dom.Node, Point> { [outer] = new Point(0, 30), [inner] = new Point(0, 120) };
        Assert.Equal(20, HeaderFill(new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600), null, both)).Rect.Y);
        Assert.Same(header, engine.HitTest(tree, new Point(10, 25), default, both));

        // Only the outer one scrolled: the inner scroll area moves up to -30 and takes its header along, it does not stick to
        // the outer scroll area's top.
        var outerOnly = new Dictionary<Dom.Node, Point> { [outer] = new Point(0, 80) };
        Assert.Equal(-30, HeaderFill(new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600), null, outerOnly)).Rect.Y);
    }

    [Fact]
    public void A_sticky_box_in_a_stacking_context_inside_a_scroll_container_sticks_to_that_container()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", BlockStyle with { Height = Px(100), OverflowX = Overflow.Hidden, OverflowY = Overflow.Auto });
        var context = page.Add(scroller, "div", BlockStyle with { Opacity = 0.5f });
        page.Add(context, "div", Sticky with { Height = Px(20), Top = Px(5), BackgroundColor = new Color(1, 2, 3, 255) });
        page.Add(context, "div", BlockStyle with { Height = Px(400) });
        var tree = page.Layout();

        var offsets = new Dictionary<Dom.Node, Point> { [scroller] = new Point(0, 200) };
        Assert.Equal(5, HeaderFill(new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600), null, offsets)).Rect.Y);
    }

    private static FillRect HeaderFill(DisplayList list) =>
        Assert.Single(list.Items.OfType<FillRect>(), f => f.Color == new Color(1, 2, 3, 255));
}
