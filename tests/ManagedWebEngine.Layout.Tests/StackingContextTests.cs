using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Painting order with z-index and stacking contexts (CSS 2.2 Appendix E), and hit testing in the same order.</summary>
public sealed class StackingContextTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Yellow = new(255, 255, 0, 255);
    private static readonly Color Gray = new(128, 128, 128, 255);

    private static readonly ComputedStyle Flex = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Flex, false) };

    /// <summary>A 100 × 40 block with a background.</summary>
    private static ComputedStyle Card(Color color) => BlockStyle with { Width = Px(100), Height = Px(40), BackgroundColor = color };

    /// <summary>A relatively positioned card moved up by <paramref name="up"/> px.</summary>
    private static ComputedStyle Relative(Color color, int? zIndex = null, float up = 0) =>
        Card(color) with { Position = Position.Relative, ZIndex = zIndex, Top = Px(-up) };

    private static FillRect Fill(float x, float y, Color color, float width = 100, float height = 40) => new(new Rect(x, y, width, height), color);

    private static List<DisplayItem> Paint(LayoutHarness page) =>
        [.. new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items];

    private static Node? Hit(LayoutHarness page, float x, float y) => new LayoutEngine(page.Services()).HitTest(page.Layout(), new Point(x, y));

    [Fact]
    public void Negative_z_index_paints_below_in_flow_backgrounds_and_positive_above_everything()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Relative(Red, zIndex: 2));
        page.Add(page.Body, "div", Relative(Green, up: 20));
        page.Add(page.Body, "div", Card(Blue));
        page.Add(page.Body, "div", Relative(Yellow, zIndex: -1, up: 60));

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 60, Yellow),
            Fill(0, 80, Blue),
            Fill(0, 20, Green),
            Fill(0, 0, Red),
        ], Paint(page));
    }

    [Fact]
    public void Z_index_zero_and_auto_paint_in_tree_order_and_layers_sort_by_z_index_with_ties_in_tree_order()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Relative(Red, zIndex: 3));
        page.Add(page.Body, "div", Relative(Green, zIndex: 0));
        page.Add(page.Body, "div", Relative(Blue));
        page.Add(page.Body, "div", Relative(Yellow, zIndex: 1));
        page.Add(page.Body, "div", Relative(Gray, zIndex: 1));

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 40, Green),
            Fill(0, 80, Blue),
            Fill(0, 120, Yellow),
            Fill(0, 160, Gray),
            Fill(0, 0, Red),
        ], Paint(page));
    }

    [Fact]
    public void A_child_cannot_escape_the_stacking_context_of_its_parent()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", Relative(Red, zIndex: 1) with { Height = Auto });
        page.Add(parent, "div", Relative(Green, zIndex: 100));
        page.Add(page.Body, "div", Relative(Blue, zIndex: 2, up: 20));

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 0, Red),
            Fill(0, 0, Green),
            Fill(0, 20, Blue),
        ], Paint(page));
    }

    [Fact]
    public void Positioned_box_with_z_index_auto_creates_no_context_so_its_children_join_the_parent_context()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", Relative(Red) with { Height = Auto });
        page.Add(parent, "div", Relative(Green, zIndex: 100));
        page.Add(parent, "div", Relative(Yellow, zIndex: -1));
        page.Add(page.Body, "div", Relative(Blue, zIndex: 2, up: 20));

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 40, Yellow),
            Fill(0, 0, Red, height: 80),
            Fill(0, 60, Blue),
            Fill(0, 0, Green),
        ], Paint(page));
    }

    [Fact]
    public void Opacity_groups_the_whole_stacking_context_into_one_layer()
    {
        var page = new LayoutHarness();
        var group = page.Add(page.Body, "div", Card(Red) with { Opacity = 0.5f, Height = Auto });
        page.Add(group, "div", Relative(Green, zIndex: 5));
        page.Add(group, "div", Relative(Yellow, zIndex: -1));
        page.Add(page.Body, "div", Card(Blue));

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 80, Blue),
            new PushOpacity(0.5f),
            Fill(0, 0, Red, height: 80),
            Fill(0, 40, Yellow),
            Fill(0, 0, Green),
            new PopOpacity(),
        ], Paint(page));
    }

    [Fact]
    public void Filter_blend_isolation_and_backdrop_group_their_stacking_contexts()
    {
        var page = new LayoutHarness();
        var filtered = page.Add(page.Body, "div", Card(Red) with
        {
            Filter = [new FilterFunction(FilterKind.Grayscale, 1), new FilterFunction(FilterKind.Blur, 4)],
            Opacity = 0.5f,
            MixBlendMode = BlendMode.Multiply,
        });
        page.Add(filtered, "div", Relative(Green, zIndex: 5));
        var isolated = page.Add(page.Body, "div", Card(Blue) with { Isolation = Isolation.Isolate });
        page.Add(isolated, "div", Card(Yellow) with { MixBlendMode = BlendMode.Screen });
        page.Add(page.Body, "div", Card(Gray) with { BackdropFilter = [new FilterFunction(FilterKind.Invert, 1)] });

        var items = Paint(page);

        // Blend outermost, then opacity, then the filter; the positioned child stays inside its context's groups.
        Assert.Equal(new PushBlend(PaintBlendMode.Multiply), items[0]);
        Assert.Equal(new PushOpacity(0.5f), items[1]);
        var filter = Assert.IsType<PushFilter>(items[2]);
        Assert.Equal([new(FilterOperationKind.Grayscale, 1), new(FilterOperationKind.Blur, 4)], filter.Filters);
        Assert.Equal<DisplayItem>([Fill(0, 0, Red), Fill(0, 0, Green), new PopFilter(), new PopOpacity(), new PopBlend()], items[3..8]);

        // isolation: isolate is a normal blend group around the blended child.
        Assert.Equal<DisplayItem>(
        [
            new PushBlend(PaintBlendMode.Normal), Fill(0, 40, Blue),
            new PushBlend(PaintBlendMode.Screen), Fill(0, 40, Yellow), new PopBlend(),
            new PopBlend(),
        ], items[8..14]);

        // backdrop-filter: the backdrop before the element's own items.
        var backdrop = Assert.IsType<DrawBackdrop>(items[14]);
        Assert.Equal(new Rect(0, 80, 100, 40), backdrop.Rect);
        Assert.Equal([new FilterOperation(FilterOperationKind.Invert, 1)], backdrop.Filters);
        Assert.Equal(Fill(0, 80, Gray), items[15]);
        Assert.Equal(16, items.Count);
    }

    [Fact]
    public void A_stacking_context_with_a_blended_child_is_isolated()
    {
        var page = new LayoutHarness();
        var context = page.Add(page.Body, "div", Relative(Blue, zIndex: 1));
        page.Add(context, "div", Card(Yellow) with { MixBlendMode = BlendMode.Difference });

        Assert.Equal<DisplayItem>(
        [
            new PushBlend(PaintBlendMode.Normal), Fill(0, 0, Blue),
            new PushBlend(PaintBlendMode.Difference), Fill(0, 0, Yellow), new PopBlend(),
            new PopBlend(),
        ], Paint(page));
    }

    [Fact]
    public void Flex_items_with_z_index_create_stacking_contexts_without_being_positioned()
    {
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex);
        page.Add(flex, "div", Card(Red) with { ZIndex = 1 });
        page.Add(flex, "div", Relative(Green));
        page.Add(flex, "div", Card(Blue));
        page.Add(flex, "div", Card(Yellow) with { ZIndex = -1 });
        // Outside a flex container a static box ignores z-index.
        page.Add(page.Body, "div", Card(Gray) with { ZIndex = -1 });

        Assert.Equal<DisplayItem>(
        [
            Fill(300, 0, Yellow),
            Fill(200, 0, Blue),
            Fill(0, 40, Gray),
            Fill(100, 0, Green),
            Fill(0, 0, Red),
        ], Paint(page));
    }

    [Fact]
    public void Absolutely_positioned_flex_children_paint_in_order_modified_document_order_with_order_zero()
    {
        // #1451 (Google's lite sign-in): a white absolute layer first, then the positioned card; the card must paint above it.
        var page = new LayoutHarness();
        var flex = page.Add(page.Body, "div", Flex with { Position = Position.Relative });
        page.Add(flex, "div", Card(Red) with { Position = Position.Absolute });
        page.Add(flex, "div", Relative(Green));
        page.Add(flex, "div", Relative(Blue) with { Order = -1 });

        Assert.Equal<DisplayItem>(
        [
            Fill(0, 0, Blue),
            Fill(0, 0, Red),
            Fill(100, 0, Green),
        ], Paint(page));
    }

    [Fact]
    public void Absolutely_positioned_grid_children_paint_in_tree_order_among_positioned_items()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", BlockStyle with
        {
            Display = new(DisplayOutside.Block, DisplayInside.Grid, false),
            Position = Position.Relative,
        });
        page.Add(grid, "div", Card(Red) with { Position = Position.Absolute });
        page.Add(grid, "div", Relative(Green));

        Assert.Equal<DisplayItem>([Fill(0, 0, Red), Fill(0, 0, Green)], Paint(page));
    }

    [Fact]
    public void Hit_test_returns_the_box_painted_on_top_where_boxes_overlap()
    {
        var page = new LayoutHarness();
        var top = page.Add(page.Body, "div", Relative(Red, zIndex: 2));
        var moved = page.Add(page.Body, "div", Relative(Green, up: 20));

        Assert.Equal(top, Hit(page, 10, 30));
        Assert.Equal(moved, Hit(page, 10, 50));
        Assert.Equal(page.Body, Hit(page, 10, 70));
    }

    [Fact]
    public void Hit_test_finds_a_negative_z_index_box_only_where_no_in_flow_box_of_its_context_covers_it()
    {
        var page = new LayoutHarness();
        var context = page.Add(page.Body, "div", Relative(Gray, zIndex: 0) with { Height = Auto });
        var inFlow = page.Add(context, "div", Card(Blue));
        var below = page.Add(context, "div", Relative(Yellow, zIndex: -1, up: 20));

        Assert.Equal(inFlow, Hit(page, 10, 30));
        Assert.Equal(below, Hit(page, 10, 50));
    }

    [Fact]
    public void Hit_test_puts_in_flow_ancestors_above_negative_z_index_boxes_like_paint()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", Card(Blue));
        page.Add(page.Body, "div", Relative(Yellow, zIndex: -1, up: 20));

        // The body's background paints over the negative layer, so the body is on top there.
        Assert.Equal(page.Body, Hit(page, 10, 50));
    }

    [Fact]
    public void Hit_test_keeps_a_child_inside_its_parent_stacking_context()
    {
        var page = new LayoutHarness();
        var parent = page.Add(page.Body, "div", Relative(Red, zIndex: 1) with { Height = Auto });
        var child = page.Add(parent, "div", Relative(Green, zIndex: 100));
        var sibling = page.Add(page.Body, "div", Relative(Blue, zIndex: 2, up: 20));

        Assert.Equal(child, Hit(page, 10, 10));
        Assert.Equal(sibling, Hit(page, 10, 30));
        Assert.Equal(sibling, Hit(page, 10, 50));
    }

    [Fact]
    public void Hit_test_goes_through_a_box_with_pointer_events_none_to_what_is_painted_below()
    {
        var page = new LayoutHarness();
        var below = page.Add(page.Body, "div", Card(Blue));
        var overlay = page.Add(page.Body, "div", Relative(Red, zIndex: 1, up: 40) with { PointerEvents = PointerEvents.None });
        var text = page.AddText(overlay, "x");

        Assert.Equal(below, Hit(page, 10, 10));
        Assert.Equal(below, Hit(page, 2, 2));
        Assert.NotEqual(text, Hit(page, 2, 2));
    }

    [Fact]
    public void Hit_test_finds_a_child_with_pointer_events_auto_inside_a_box_with_none()
    {
        var page = new LayoutHarness();
        var overlay = page.Add(page.Body, "div", Card(Red) with { PointerEvents = PointerEvents.None });
        var child = page.Add(overlay, "div", BlockStyle with { Width = Px(50), Height = Px(20), PointerEvents = PointerEvents.Auto });

        Assert.Equal(child, Hit(page, 10, 10));
        Assert.Equal(page.Body, Hit(page, 80, 30));
    }
}
