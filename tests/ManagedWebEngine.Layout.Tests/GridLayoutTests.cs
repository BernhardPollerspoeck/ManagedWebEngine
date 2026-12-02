using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Geometry of the grid formatting context: track sizing, placement and alignment (CSS Grid Layout 1).</summary>
public sealed class GridLayoutTests
{
    private static readonly ComputedStyle Grid = BlockStyle with { Display = new(DisplayOutside.Block, DisplayInside.Grid, false) };

    private static GridTrackSize Fixed(float px) => new(new GridBreadth(GridBreadthKind.Length, px), new GridBreadth(GridBreadthKind.Length, px));

    private static GridTrackSize Fr(float factor) => new(GridBreadth.Auto, new GridBreadth(GridBreadthKind.Flex, factor));

    private static GridTrackSize MinMax(float min, GridBreadth max) => new(new GridBreadth(GridBreadthKind.Length, min), max);

    private static GridTrackList Repeat(GridRepeatKind kind, params GridTrackSize[] tracks) =>
        new([new GridTrackGroup(kind, 0, tracks, [.. Enumerable.Repeat<IReadOnlyList<string>>([], tracks.Length + 1)])]);

    private static ComputedStyle Cell(float height = 10) => BlockStyle with { Height = Px(height) };

    private static GridLine Line(int number, string? name = null) => new(GridLineKind.Line, number, name);

    private static GridLine Span(int number) => new(GridLineKind.Span, number, null);

    [Fact]
    public void Fixed_and_flexible_columns_share_the_width()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fixed(100), Fr(1), Fr(3)),
            ColumnGap = new LengthPercentage(10, false),
        });
        var a = page.Add(grid, "div", BlockStyle);
        var b = page.Add(grid, "div", BlockStyle);
        var c = page.Add(grid, "div", Cell(30));

        var tree = page.Layout();

        // 800 - 100 - 2 × 10 = 680 for 4fr: 170 and 510; the items without a height stretch to the row.
        Assert.Equal((0f, 0f, 100f, 30f), Rect(tree, a));
        Assert.Equal((110f, 0f, 170f, 30f), Rect(tree, b));
        Assert.Equal((290f, 0f, 510f, 30f), Rect(tree, c));
        Assert.Equal(30, tree.BoxOf(grid).Height);
    }

    [Fact]
    public void Items_wrap_into_implicit_rows_with_row_gap_and_auto_rows()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fr(1), Fr(1)),
            GridAutoRows = GridTrackList.Of(MinMax(50, GridBreadth.Auto)),
            RowGap = new LengthPercentage(5, false),
        });
        var items = Enumerable.Range(0, 3).Select(i => page.Add(grid, "div", BlockStyle with { Height = i == 2 ? Px(70) : Auto })).ToList();

        var tree = page.Layout();

        Assert.Equal((0f, 0f, 400f, 50f), Rect(tree, items[0]));
        Assert.Equal((400f, 0f, 400f, 50f), Rect(tree, items[1]));
        Assert.Equal((0f, 55f, 400f, 70f), Rect(tree, items[2]));
        Assert.Equal(125, tree.BoxOf(grid).Height);
    }

    [Fact]
    public void Minmax_with_fr_never_shrinks_below_the_minimum()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            Width = Px(300),
            GridTemplateColumns = GridTrackList.Of(MinMax(250, new GridBreadth(GridBreadthKind.Flex, 1)), Fr(1)),
        });
        var a = page.Add(grid, "div", Cell());
        var b = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        Assert.Equal(250, tree.BoxOf(a).Width);
        Assert.Equal((250f, 50f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void Auto_columns_take_their_content_and_stretch_into_the_rest()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with { GridTemplateColumns = GridTrackList.Of(GridTrackSize.Auto, Fixed(100)) });
        var text = page.Add(grid, "div", BlockStyle);
        page.AddText(text, "abc");
        var fixedCell = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        Assert.Equal(700, tree.BoxOf(text).Width);
        Assert.Equal(700, tree.BoxOf(fixedCell).X);
    }

    [Fact]
    public void Auto_columns_stay_at_their_content_size_with_justify_content_start()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(GridTrackSize.Auto, GridTrackSize.Auto),
            JustifyContent = JustifyContent.Start,
        });
        var a = page.Add(grid, "div", BlockStyle);
        page.AddText(a, "abc");
        var b = page.Add(grid, "div", BlockStyle);
        page.AddText(b, "abcde");

        var tree = page.Layout();

        // 8px per character.
        Assert.Equal((0f, 24f), (tree.BoxOf(a).X, tree.BoxOf(a).Width));
        Assert.Equal((24f, 40f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void Auto_fill_creates_as_many_columns_as_fit_and_keeps_empty_ones()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = Repeat(GridRepeatKind.AutoFill, MinMax(200, new GridBreadth(GridBreadthKind.Flex, 1))),
            ColumnGap = new LengthPercentage(20, false),
        });
        var a = page.Add(grid, "div", Cell());
        var b = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        // floor((800 + 20) / (200 + 20)) = 3 columns of (800 - 40) / 3; the third stays empty.
        var column = (800 - 40) / 3f;
        Assert.Equal(column, tree.BoxOf(a).Width, 3);
        Assert.Equal(column + 20, tree.BoxOf(b).X, 3);
    }

    [Fact]
    public void Auto_fit_collapses_the_empty_columns()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = Repeat(GridRepeatKind.AutoFit, MinMax(200, new GridBreadth(GridBreadthKind.Flex, 1))),
            ColumnGap = new LengthPercentage(20, false),
        });
        var a = page.Add(grid, "div", Cell());
        var b = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        // The third column collapses with its gutter: two columns of (800 - 20) / 2.
        Assert.Equal((0f, 390f), (tree.BoxOf(a).X, tree.BoxOf(a).Width));
        Assert.Equal((410f, 390f), (tree.BoxOf(b).X, tree.BoxOf(b).Width));
    }

    [Fact]
    public void Line_numbers_negative_lines_and_spans_place_items()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100), Fixed(100)),
            GridTemplateRows = GridTrackList.Of(Fixed(20), Fixed(20)),
        });
        var last = page.Add(grid, "div", BlockStyle with { GridColumnStart = Line(-2), GridColumnEnd = Line(-1) });
        var wide = page.Add(grid, "div", BlockStyle with { GridRowStart = Line(2), GridColumnStart = Span(2) });
        var tall = page.Add(grid, "div", BlockStyle with { GridColumnStart = Line(1), GridRowStart = Line(1), GridRowEnd = Span(2) });

        var tree = page.Layout();

        Assert.Equal((200f, 0f, 100f, 20f), Rect(tree, last));
        Assert.Equal((100f, 20f, 200f, 20f), Rect(tree, wide));
        Assert.Equal((0f, 0f, 100f, 40f), Rect(tree, tall));
    }

    [Fact]
    public void Named_lines_and_areas_place_items()
    {
        var page = new LayoutHarness();
        IReadOnlyList<string> None = [];
        var columns = new GridTrackList([new GridTrackGroup(GridRepeatKind.Count, 1, [Fixed(100), Fr(1)], [["side"], ["content"], None])]);
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = columns,
            GridTemplateRows = GridTrackList.Of(Fixed(30), Fixed(200), Fixed(40)),
            GridTemplateAreas = new GridTemplateAreas(3, 2,
                [new("head", 1, 2, 1, 3), new("nav", 2, 3, 1, 2), new("main", 2, 3, 2, 3), new("foot", 3, 4, 1, 3)]),
        });
        var main = page.Add(grid, "div", BlockStyle with
        {
            GridRowStart = Line(0, "main"), GridRowEnd = Line(0, "main"), GridColumnStart = Line(0, "main"), GridColumnEnd = Line(0, "main"),
        });
        var foot = page.Add(grid, "div", BlockStyle with { GridRowStart = Line(0, "foot"), GridColumnStart = Line(1, "side"), GridColumnEnd = Line(-1) });
        var head = page.Add(grid, "div", BlockStyle with { GridRowStart = Line(0, "head"), GridColumnStart = Line(0, "head"), GridRowEnd = Line(0, "head"), GridColumnEnd = Line(0, "head") });

        var tree = page.Layout();

        Assert.Equal((100f, 30f, 700f, 200f), Rect(tree, main));
        Assert.Equal((0f, 230f, 800f, 40f), Rect(tree, foot));
        Assert.Equal((0f, 0f, 800f, 30f), Rect(tree, head));
        Assert.Equal(270, tree.BoxOf(grid).Height);
    }

    [Fact]
    public void Dense_packing_fills_earlier_holes()
    {
        var sparse = PlaceWithHole(GridAutoFlow.Row);
        var dense = PlaceWithHole(GridAutoFlow.RowDense);

        // A two-column item does not fit next to the first item; the next single item goes after it (sparse) or into the hole (dense).
        Assert.Equal((0f, 10f), sparse);
        Assert.Equal((100f, 0f), dense);
    }

    private static (float X, float Y) PlaceWithHole(GridAutoFlow flow)
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100), Fixed(100)),
            GridAutoFlow = flow,
        });
        page.Add(grid, "div", Cell());
        page.Add(grid, "div", Cell() with { GridColumnStart = Span(3) });
        var small = page.Add(grid, "div", Cell());

        var tree = page.Layout();
        var placed = tree.BoxOf(small);
        return (placed.X, placed.Y == 20 ? 10 : placed.Y);
    }

    [Fact]
    public void Column_flow_fills_columns_first()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateRows = GridTrackList.Of(Fixed(20), Fixed(20)),
            GridAutoColumns = GridTrackList.Of(Fixed(50)),
            GridAutoFlow = GridAutoFlow.Column,
        });
        var items = Enumerable.Range(0, 3).Select(_ => page.Add(grid, "div", BlockStyle)).ToList();

        var tree = page.Layout();

        Assert.Equal((0f, 0f), (tree.BoxOf(items[0]).X, tree.BoxOf(items[0]).Y));
        Assert.Equal((0f, 20f), (tree.BoxOf(items[1]).X, tree.BoxOf(items[1]).Y));
        Assert.Equal((50f, 0f), (tree.BoxOf(items[2]).X, tree.BoxOf(items[2]).Y));
    }

    [Fact]
    public void Spanning_items_grow_the_intrinsic_tracks()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateRows = GridTrackList.Of(GridTrackSize.Auto, GridTrackSize.Auto),
            GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100)),
        });
        page.Add(grid, "div", Cell(10) with { GridRowStart = Line(1), GridColumnStart = Line(1) });
        page.Add(grid, "div", Cell(100) with { GridRowStart = Line(1), GridRowEnd = Span(2), GridColumnStart = Line(2) });
        var below = page.Add(grid, "div", Cell(10) with { GridRowStart = Line(2), GridColumnStart = Line(1) });

        var tree = page.Layout();

        // 100px over two auto rows that need 10 each: both grow equally to 50.
        Assert.Equal(50, tree.BoxOf(below).Y);
        Assert.Equal(100, tree.BoxOf(grid).Height);
    }

    [Fact]
    public void Items_align_in_their_areas()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fixed(200), Fixed(200)),
            GridTemplateRows = GridTrackList.Of(Fixed(100)),
            JustifyItems = JustifyItems.Center,
            AlignItems = AlignItems.End,
        });
        var centered = page.Add(grid, "div", BlockStyle with { Width = Px(50), Height = Px(20) });
        var self = page.Add(grid, "div", BlockStyle with { JustifySelf = JustifySelf.Stretch, AlignSelf = AlignSelf.Stretch });

        var tree = page.Layout();

        Assert.Equal((75f, 80f, 50f, 20f), Rect(tree, centered));
        Assert.Equal((200f, 0f, 200f, 100f), Rect(tree, self));
    }

    [Theory]
    [InlineData(JustifyContent.Start, 0, 100)]
    [InlineData(JustifyContent.End, 600, 700)]
    [InlineData(JustifyContent.Center, 300, 400)]
    [InlineData(JustifyContent.SpaceBetween, 0, 700)]
    [InlineData(JustifyContent.SpaceAround, 150, 550)]
    [InlineData(JustifyContent.SpaceEvenly, 200, 500)]
    public void Justify_content_distributes_the_free_space_between_the_columns(JustifyContent justify, float first, float second)
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with { GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100)), JustifyContent = justify });
        var a = page.Add(grid, "div", Cell());
        var b = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        Assert.Equal(first, tree.BoxOf(a).X);
        Assert.Equal(second, tree.BoxOf(b).X);
    }

    [Fact]
    public void Align_content_centers_the_rows_in_a_definite_height()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            Height = Px(200), GridTemplateRows = GridTrackList.Of(Fixed(50)), AlignContent = AlignContent.Center,
        });
        var a = page.Add(grid, "div", BlockStyle);

        var tree = page.Layout();

        Assert.Equal((75f, 50f), (tree.BoxOf(a).Y, tree.BoxOf(a).Height));
    }

    [Fact]
    public void Flexible_rows_fill_a_definite_height()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            Height = Px(300), GridTemplateRows = GridTrackList.Of(Fixed(50), Fr(1), Fixed(50)),
        });
        page.Add(grid, "div", BlockStyle);
        var middle = page.Add(grid, "div", BlockStyle);

        var tree = page.Layout();

        Assert.Equal((50f, 200f), (tree.BoxOf(middle).Y, tree.BoxOf(middle).Height));
    }

    [Fact]
    public void Flexible_rows_fill_the_min_height()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            MinHeight = Px(300), GridTemplateRows = GridTrackList.Of(Fixed(50), Fr(1), Fixed(50)),
        });
        page.Add(grid, "div", BlockStyle);
        var middle = page.Add(grid, "div", Cell(20));
        var last = page.Add(grid, "div", BlockStyle);

        var tree = page.Layout();

        Assert.Equal(50, tree.BoxOf(middle).Y);
        Assert.Equal(250, tree.BoxOf(last).Y);
        Assert.Equal(300, tree.BoxOf(grid).Height);
    }

    [Fact]
    public void Intrinsic_width_of_an_inline_grid_sums_its_columns()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            Display = new(DisplayOutside.Inline, DisplayInside.Grid, false),
            GridTemplateColumns = GridTrackList.Of(Fixed(100), GridTrackSize.Auto, Fr(1)),
            ColumnGap = new LengthPercentage(10, false),
        });
        page.Add(grid, "div", Cell());
        var text = page.Add(grid, "div", BlockStyle);
        page.AddText(text, "abcd");
        var flexible = page.Add(grid, "div", BlockStyle);
        page.AddText(flexible, "ab");

        var tree = page.Layout();

        // 100 + 32 + 16 + 2 gaps.
        Assert.Equal(168, tree.BoxOf(grid).Width);
    }

    [Fact]
    public void Absolutely_positioned_children_are_not_grid_items()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with
        {
            GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100)), PaddingLeft = new LengthPercentage(5, false),
        });
        var abspos = page.Add(grid, "div", Cell() with { Position = Position.Absolute, Width = Px(30) });
        var first = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        Assert.Equal((5f, 0f), (tree.BoxOf(abspos).X, tree.BoxOf(abspos).Y));
        Assert.Equal(5, tree.BoxOf(first).X);
    }

    [Fact]
    public void Text_directly_in_a_grid_becomes_an_anonymous_item()
    {
        var page = new LayoutHarness();
        var grid = page.Add(page.Body, "div", Grid with { GridTemplateColumns = GridTrackList.Of(Fixed(100), Fixed(100)) });
        page.AddText(grid, "loose text");
        var item = page.Add(grid, "div", Cell());

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(item).X);
    }

    private static (float X, float Y, float Width, float Height) Rect(FragmentTree tree, Dom.Node node)
    {
        var placed = tree.BoxOf(node);
        return (placed.X, placed.Y, placed.Width, placed.Height);
    }
}
