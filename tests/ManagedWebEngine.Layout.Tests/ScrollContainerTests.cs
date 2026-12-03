using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Scroll containers: the scrollbar gutter, the scrollable overflow and the scroll offset in hit testing.</summary>
public sealed class ScrollContainerTests
{
    private static ComputedStyle Box(float width, float height, Overflow x, Overflow y) =>
        BlockStyle with { Width = Px(width), Height = Px(height), OverflowX = x, OverflowY = y };

    [Fact]
    public void Overflow_scroll_always_reserves_the_vertical_gutter_from_the_content_width()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(200, 100, Overflow.Visible, Overflow.Scroll));
        var child = page.Add(scroller, "div", BlockStyle with { Height = Px(20) });

        var tree = page.Layout();

        var fragment = (BoxFragment)tree.BoxOf(scroller).Fragment;
        Assert.True(fragment.IsScrollContainer);
        Assert.Equal(new Size(200, 100), fragment.Size);
        Assert.Equal(Scrollbars.Thickness, fragment.VerticalScrollbarWidth);
        Assert.Equal(200 - Scrollbars.Thickness, tree.BoxOf(child).Fragment.Size.Width);
        Assert.Equal(default, fragment.MaxScrollOffset);
    }

    [Fact]
    public void Overflow_auto_gets_a_gutter_only_when_the_content_overflows()
    {
        var page = new LayoutHarness();
        var fits = page.Add(page.Body, "div", Box(200, 100, Overflow.Auto, Overflow.Auto));
        var small = page.Add(fits, "div", BlockStyle with { Height = Px(50) });
        var overflows = page.Add(page.Body, "div", Box(200, 100, Overflow.Auto, Overflow.Auto));
        var tall = page.Add(overflows, "div", BlockStyle with { Height = Px(300) });

        var tree = page.Layout();

        var fitting = (BoxFragment)tree.BoxOf(fits).Fragment;
        Assert.Equal(0, fitting.VerticalScrollbarWidth);
        Assert.Equal(200, tree.BoxOf(small).Fragment.Size.Width);
        var scrolling = (BoxFragment)tree.BoxOf(overflows).Fragment;
        Assert.Equal(Scrollbars.Thickness, scrolling.VerticalScrollbarWidth);
        Assert.Equal(0, scrolling.HorizontalScrollbarHeight);
        Assert.Equal(200 - Scrollbars.Thickness, tree.BoxOf(tall).Fragment.Size.Width);
        Assert.Equal(new Rect(0, 0, 200 - Scrollbars.Thickness, 300), scrolling.ScrollableOverflow);
        Assert.Equal(new Point(0, 200), scrolling.MaxScrollOffset);
        // The scrolled-away content does not grow the document.
        Assert.Equal(new Size(800, 600), tree.DocumentSize);
    }

    [Fact]
    public void Scrollable_overflow_includes_wide_content_and_the_end_padding()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(200, 100, Overflow.Auto, Overflow.Hidden) with { PaddingBottom = new LengthPercentage(10, false) });
        page.Add(scroller, "div", BlockStyle with { Width = Px(500), Height = Px(150) });

        var tree = page.Layout();

        var fragment = (BoxFragment)tree.BoxOf(scroller).Fragment;
        // overflow-y: hidden has no vertical bar; the horizontal bar of auto lies over the bottom of the padding box.
        Assert.Equal(0, fragment.VerticalScrollbarWidth);
        Assert.Equal(Scrollbars.Thickness, fragment.HorizontalScrollbarHeight);
        Assert.Equal(new Rect(0, 0, 500, 160), fragment.ScrollableOverflow);
        Assert.Equal(new Point(300, 160 - (110 - Scrollbars.Thickness)), fragment.MaxScrollOffset);
    }

    [Fact]
    public void Tracks_of_an_empty_grid_overflow_its_scroll_container()
    {
        var page = new LayoutHarness();
        var track = new GridTrackSize(new GridBreadth(GridBreadthKind.Length, 150), new GridBreadth(GridBreadthKind.Length, 150));
        var grid = page.Add(page.Body, "div", Box(100, 100, Overflow.Auto, Overflow.Auto) with
        {
            Display = new(DisplayOutside.Block, DisplayInside.Grid, false),
            GridTemplateColumns = GridTrackList.Of(track),
            GridTemplateRows = GridTrackList.Of(track),
        });

        var fragment = (BoxFragment)page.Layout().BoxOf(grid).Fragment;

        // No item, but the 150 px tracks overflow the 100 px box: both scrollbars, as for a block with a 150 px child.
        Assert.Equal(Scrollbars.Thickness, fragment.VerticalScrollbarWidth);
        Assert.Equal(Scrollbars.Thickness, fragment.HorizontalScrollbarHeight);
        Assert.Equal(new Rect(0, 0, 150, 150), fragment.ScrollableOverflow);
    }

    [Fact]
    public void Scrollbars_are_painted_with_the_box_background_so_later_siblings_cover_them()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(100, 100, Overflow.Scroll, Overflow.Scroll));
        page.Add(scroller, "div", BlockStyle with { Height = Px(200) });
        var cover = new Color(0, 128, 0, 255);
        page.Add(page.Body, "div", BlockStyle with { Width = Px(100), Height = Px(100), MarginTop = Px(-100), BackgroundColor = cover });

        var list = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600), null, null);

        var fills = list.Items.OfType<ManagedWebEngine.Paint.FillRect>().ToList();
        var track = fills.FindIndex(f => f.Rect.X == 100 - Scrollbars.Thickness && f.Rect.Width == Scrollbars.Thickness);
        Assert.True(track >= 0);
        Assert.True(track < fills.FindIndex(f => f.Color == cover));
    }

    [Fact]
    public void Horizontal_scrollbar_takes_its_own_height_below_content_of_an_auto_height_box()
    {
        var page = new LayoutHarness();
        // A code block: overflow auto, no height, wide content.
        var both = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), OverflowX = Overflow.Auto, OverflowY = Overflow.Auto });
        page.Add(both, "div", BlockStyle with { Width = Px(500), Height = Px(60) });
        // Only overflow-x: auto (overflow-y stays visible).
        var onlyX = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), OverflowX = Overflow.Auto });
        page.Add(onlyX, "div", BlockStyle with { Width = Px(500), Height = Px(60) });

        var tree = page.Layout();

        foreach (var scroller in new[] { both, onlyX })
        {
            var fragment = (BoxFragment)tree.BoxOf(scroller).Fragment;
            Assert.Equal(60 + Scrollbars.Thickness, fragment.Size.Height);
            Assert.Equal(Scrollbars.Thickness, fragment.HorizontalScrollbarHeight);
            Assert.Equal(0, fragment.VerticalScrollbarWidth);
            Assert.Equal(new Point(300, 0), fragment.MaxScrollOffset);
        }
    }

    [Fact]
    public void Horizontal_scrollbar_does_not_grow_a_box_whose_min_height_wins()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(200), MinHeight = Px(100), OverflowX = Overflow.Scroll, OverflowY = Overflow.Hidden,
        });
        page.Add(scroller, "div", BlockStyle with { Width = Px(500), Height = Px(20) });

        var fragment = (BoxFragment)page.Layout().BoxOf(scroller).Fragment;

        Assert.Equal(100, fragment.Size.Height);
        Assert.Equal(Scrollbars.Thickness, fragment.HorizontalScrollbarHeight);
    }

    [Fact]
    public void Horizontal_scrollbar_of_a_box_with_a_given_height_comes_out_of_its_content_height()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(100, 100, Overflow.Auto, Overflow.Auto));
        var child = page.Add(scroller, "div", BlockStyle with { Width = Px(150), Height = Percent(100) });

        var tree = page.Layout();

        var fragment = (BoxFragment)tree.BoxOf(scroller).Fragment;
        // The 100% child is as high as the scrollport above the bar, so it needs no vertical bar.
        Assert.Equal(new Size(100, 100), fragment.Size);
        Assert.Equal(Scrollbars.Thickness, fragment.HorizontalScrollbarHeight);
        Assert.Equal(0, fragment.VerticalScrollbarWidth);
        Assert.Equal(100 - Scrollbars.Thickness, tree.BoxOf(child).Fragment.Size.Height);
        Assert.Equal(new Point(50, 0), fragment.MaxScrollOffset);
    }

    [Fact]
    public void Absolute_box_counts_in_the_scrollable_overflow_only_when_the_scroll_container_contains_it()
    {
        var page = new LayoutHarness();
        // Not positioned: the absolute child's containing block is the initial containing block, outside the scroller.
        var outside = page.Add(page.Body, "div", Box(100, 100, Overflow.Scroll, Overflow.Scroll));
        page.Add(outside, "div", BlockStyle with { Position = Position.Absolute, Left = Px(140), Top = Px(140), Width = Px(50), Height = Px(50) });
        // Positioned: the scroller contains it, and its border box counts without the end padding.
        var inside = page.Add(page.Body, "div", Box(100, 100, Overflow.Scroll, Overflow.Scroll) with
        {
            Position = Position.Relative,
            PaddingRight = new LengthPercentage(20, false),
            PaddingBottom = new LengthPercentage(20, false),
        });
        page.Add(inside, "div", BlockStyle with { Position = Position.Absolute, Left = Px(140), Top = Px(140), Width = Px(50), Height = Px(50) });

        var tree = page.Layout();

        Assert.Equal(default, ((BoxFragment)tree.BoxOf(outside).Fragment).MaxScrollOffset);
        var contained = (BoxFragment)tree.BoxOf(inside).Fragment;
        Assert.Equal(190, contained.ScrollableOverflow.X + contained.ScrollableOverflow.Width);
        Assert.Equal(190, contained.ScrollableOverflow.Y + contained.ScrollableOverflow.Height);
    }

    [Fact]
    public void Relatively_positioned_child_gets_the_end_padding_at_its_place_before_the_offset()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(60, 60, Overflow.Auto, Overflow.Auto) with
        {
            PaddingTop = new LengthPercentage(10, false),
            PaddingRight = new LengthPercentage(10, false),
            PaddingBottom = new LengthPercentage(10, false),
            PaddingLeft = new LengthPercentage(10, false),
        });
        page.Add(scroller, "div", BlockStyle with
        {
            Position = Position.Relative, Left = Px(10), Top = Px(10), Width = Px(60), Height = Px(60),
        });

        var fragment = (BoxFragment)page.Layout().BoxOf(scroller).Fragment;

        // Moved by 10 px it ends at the padding box's edge (80 px), and with the padding it would end there unmoved too.
        Assert.Equal(0, fragment.VerticalScrollbarWidth);
        Assert.Equal(0, fragment.HorizontalScrollbarHeight);
        Assert.Equal(default, fragment.MaxScrollOffset);
    }

    [Fact]
    public void Overflow_hidden_is_a_scroll_container_without_scrollbars()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(200, 100, Overflow.Hidden, Overflow.Hidden));
        page.Add(scroller, "div", BlockStyle with { Height = Px(300) });

        var fragment = (BoxFragment)page.Layout().BoxOf(scroller).Fragment;

        Assert.True(fragment.IsScrollContainer);
        Assert.Equal(0, fragment.VerticalScrollbarWidth);
        Assert.Equal(new Point(0, 200), fragment.MaxScrollOffset);
    }

    [Fact]
    public void Content_of_a_scrolled_container_is_hit_and_painted_where_it_moved()
    {
        var page = new LayoutHarness();
        var scroller = page.Add(page.Body, "div", Box(200, 100, Overflow.Hidden, Overflow.Auto));
        var first = page.Add(scroller, "div", BlockStyle with { Height = Px(100) });
        var second = page.Add(scroller, "div", BlockStyle with { Height = Px(100), BackgroundColor = new Color(1, 2, 3, 255) });
        var tree = page.Layout();
        var engine = new LayoutEngine(page.Services());
        var offsets = new Dictionary<Dom.Node, Point> { [scroller] = new Point(0, 60) };

        Assert.Same(first, engine.HitTest(tree, new Point(50, 50), default, null));
        Assert.Same(second, engine.HitTest(tree, new Point(50, 50), default, offsets));

        var list = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600), null, offsets);
        var fill = Assert.Single(list.Items.OfType<ManagedWebEngine.Paint.FillRect>(), f => f.Color == new Color(1, 2, 3, 255));
        Assert.Equal(40, fill.Rect.Y);
        // The scrollbar is drawn inside the box: track and thumb at the right edge.
        Assert.Contains(list.Items.OfType<ManagedWebEngine.Paint.FillRect>(), f => f.Rect.X == 200 - Scrollbars.Thickness && f.Rect.Height == 100);
    }
}
