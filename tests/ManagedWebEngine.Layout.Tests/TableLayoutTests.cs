using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>
/// Geometry of the table formatting context (CSS 2.2 §17). Text is 8px per character with a line height of 16 and
/// a baseline at 12.8; styles are set by hand, so tables start without border-spacing, padding or borders.
/// </summary>
public sealed class TableLayoutTests
{
    private static readonly ComputedStyle Table = BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Table, false) };
    private static readonly ComputedStyle InlineTable = BlockStyle with { Display = new Display(DisplayOutside.Inline, DisplayInside.Table, false) };
    private static readonly ComputedStyle Row = BlockStyle with { Display = new Display(DisplayOutside.TableRow, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Cell = BlockStyle with { Display = new Display(DisplayOutside.TableCell, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Body = BlockStyle with { Display = new Display(DisplayOutside.TableRowGroup, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Head = BlockStyle with { Display = new Display(DisplayOutside.TableHeaderGroup, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Foot = BlockStyle with { Display = new Display(DisplayOutside.TableFooterGroup, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Caption = BlockStyle with { Display = new Display(DisplayOutside.TableCaption, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Column = BlockStyle with { Display = new Display(DisplayOutside.TableColumn, DisplayInside.Flow, false) };
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Green = new(0, 128, 0, 255);

    private static ComputedStyle Collapse => Table with { BorderCollapse = BorderCollapse.Collapse };

    private static ComputedStyle Bordered(ComputedStyle style, float width, BorderStyle line, Color color) => style with
    {
        BorderTopWidth = width, BorderRightWidth = width, BorderBottomWidth = width, BorderLeftWidth = width,
        BorderTopStyle = line, BorderRightStyle = line, BorderBottomStyle = line, BorderLeftStyle = line,
        BorderTopColor = color, BorderRightColor = color, BorderBottomColor = color, BorderLeftColor = color,
    };

    private static Element AddCell(LayoutHarness page, Element row, string text, ComputedStyle? style = null)
    {
        var cell = page.Add(row, "td", style ?? Cell);
        if (text.Length > 0)
        {
            page.AddText(cell, text);
        }

        return cell;
    }

    private static Placed Wrapper(FragmentTree tree, Element table) => tree.BoxesOf(table)[0];

    private static Placed Grid(FragmentTree tree, Element table) => tree.BoxesOf(table)[1];

    private static BoxFragment Fragment(FragmentTree tree, Element element) => (BoxFragment)tree.BoxOf(element).Fragment;

    [Fact]
    public void Auto_layout_shrinks_a_table_to_the_max_content_widths_of_its_columns()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "aa");
        var second = AddCell(page, row, "bbbb");

        var tree = page.Layout();

        Assert.Equal(48, Wrapper(tree, table).Width);
        Assert.Equal(16, tree.BoxOf(first).Width);
        Assert.Equal(16, tree.BoxOf(second).X);
        Assert.Equal(32, tree.BoxOf(second).Width);
        Assert.Equal(16, Wrapper(tree, table).Height);
    }

    [Fact]
    public void Auto_layout_in_a_narrow_container_gives_every_column_its_minimum_and_shares_the_rest()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "aa aa");
        var second = AddCell(page, row, "bbbb bbbb");

        var tree = page.Layout(width: 80);

        // Minimums 16 and 32, maximums 40 and 72: the 32px left go to the columns in proportion to max - min (24 : 40).
        Assert.Equal(80, Wrapper(tree, table).Width);
        Assert.Equal(28, tree.BoxOf(first).Width, 3);
        Assert.Equal(52, tree.BoxOf(second).Width, 3);
        Assert.Equal(32, tree.BoxOf(first).Height);
    }

    [Fact]
    public void A_fixed_table_width_is_spread_over_auto_columns_in_proportion_to_their_max_width()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { Width = Px(300) });
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "aa");
        var second = AddCell(page, row, "bbbb");

        var tree = page.Layout();

        Assert.Equal(300, Wrapper(tree, table).Width);
        Assert.Equal(100, tree.BoxOf(first).Width, 3);
        Assert.Equal(200, tree.BoxOf(second).Width, 3);
    }

    [Fact]
    public void Percentage_widths_resolve_against_the_containing_block_and_the_table()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { Width = Percent(50) });
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "a", Cell with { Width = Percent(25) });
        var second = AddCell(page, row, "b");

        var tree = page.Layout();

        Assert.Equal(400, Wrapper(tree, table).Width);
        Assert.Equal(100, tree.BoxOf(first).Width, 3);
        Assert.Equal(300, tree.BoxOf(second).Width, 3);
    }

    [Fact]
    public void Fixed_layout_takes_the_widths_of_the_first_row_and_ignores_the_content_below()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { Width = Px(400), TableLayout = TableLayout.Fixed });
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "a", Cell with { Width = Px(100) });
        var second = AddCell(page, row, "b");
        var next = page.Add(table, "tr", Row);
        var wide = AddCell(page, next, new string('x', 40));

        var tree = page.Layout();

        Assert.Equal(400, Wrapper(tree, table).Width);
        Assert.Equal(100, tree.BoxOf(first).Width);
        Assert.Equal(300, tree.BoxOf(second).Width);
        Assert.Equal(100, tree.BoxOf(wide).Width);
    }

    [Fact]
    public void Fixed_layout_takes_column_widths_from_column_boxes_first()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { Width = Px(300), TableLayout = TableLayout.Fixed });
        page.Add(table, "col", Column with { Width = Px(50) });
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "a", Cell with { Width = Px(200) });
        var second = AddCell(page, row, "b");

        var tree = page.Layout();

        Assert.Equal(50, tree.BoxOf(first).Width);
        Assert.Equal(250, tree.BoxOf(second).Width);
    }

    [Fact]
    public void A_cell_spanning_two_columns_widens_them_and_covers_both()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        var spanning = AddCell(page, row, new string('a', 10), Cell with { ColumnSpan = 2 });
        var next = page.Add(table, "tr", Row);
        var left = AddCell(page, next, "a");
        var right = AddCell(page, next, "a");

        var tree = page.Layout();

        Assert.Equal(80, tree.BoxOf(spanning).Width);
        Assert.Equal(40, tree.BoxOf(left).Width, 3);
        Assert.Equal(40, tree.BoxOf(right).X, 3);
        Assert.Equal(16, tree.BoxOf(left).Y);
    }

    [Fact]
    public void A_cell_spanning_two_rows_spreads_its_extra_height_over_them_and_pushes_later_cells_aside()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        var tall = AddCell(page, row, "a", Cell with { RowSpan = 2, Height = Px(100) });
        var top = AddCell(page, row, "b");
        var next = page.Add(table, "tr", Row);
        var bottom = AddCell(page, next, "c");

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(tall).Height);
        Assert.Equal(50, tree.BoxOf(top).Height);
        Assert.Equal(50, tree.BoxOf(bottom).Y);
        Assert.Equal(8, tree.BoxOf(bottom).X);
        Assert.Equal(100, Wrapper(tree, table).Height);
    }

    [Fact]
    public void Separated_borders_put_border_spacing_between_cells_and_around_them()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Bordered(Table, 1, BorderStyle.Solid, Red) with
        {
            BorderSpacingHorizontal = 4, BorderSpacingVertical = 6,
        });
        var row = page.Add(table, "tr", Row);
        var cellStyle = Bordered(Cell, 2, BorderStyle.Solid, Blue) with
        {
            PaddingTop = new(3, false), PaddingRight = new(3, false), PaddingBottom = new(3, false), PaddingLeft = new(3, false),
        };
        var first = AddCell(page, row, "ab", cellStyle);
        var second = AddCell(page, row, "ab", cellStyle);

        var tree = page.Layout();

        // Cells: 16 + 2 * 3 + 2 * 2 = 26 wide, 16 + 10 = 26 high.
        Assert.Equal(1 + 4 + 26 + 4 + 26 + 4 + 1, Wrapper(tree, table).Width);
        Assert.Equal(1 + 6 + 26 + 6 + 1, Wrapper(tree, table).Height);
        Assert.Equal(new Placed(tree.BoxOf(first).Fragment, 5, 7), tree.BoxOf(first));
        Assert.Equal(35, tree.BoxOf(second).X);
        Assert.Equal(new Edges(2, 2, 2, 2), Fragment(tree, first).Border);
    }

    [Fact]
    public void Collapsed_borders_resolve_to_the_wider_border_and_split_it_between_the_cells()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Collapse);
        var row = page.Add(table, "tr", Row);
        var first = AddCell(page, row, "ab", Bordered(Cell, 2, BorderStyle.Solid, Red));
        var second = AddCell(page, row, "ab", Bordered(Cell, 6, BorderStyle.Solid, Blue));

        var tree = page.Layout();

        var left = Fragment(tree, first);
        var right = Fragment(tree, second);
        Assert.Equal(Blue, left.Style.BorderRightColor);
        Assert.Equal(3, left.Border.Right);
        Assert.Equal(3, right.Border.Left);
        Assert.Equal(tree.BoxOf(first).X + left.Size.Width, tree.BoxOf(second).X);
        // Table box: half of the outer borders (left 2, right 6, top and bottom 6 where the wide cell is).
        Assert.Equal(new Edges(3, 3, 3, 1), ((BoxFragment)Grid(tree, table).Fragment).Border);
        // Text starts after the whole left border of the first cell: half in the table, half in the cell.
        Assert.Equal(2, tree.Lines(first)[0].X);
        Assert.Equal(1 + 1 + 16 + 3 + 3 + 16 + 3 + 3, Wrapper(tree, table).Width);
    }

    [Fact]
    public void Collapsed_borders_of_equal_width_prefer_the_stronger_style_then_the_cell_over_the_row()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Collapse);
        var row = page.Add(table, "tr", Bordered(Row, 4, BorderStyle.Solid, Green));
        var first = AddCell(page, row, "a", Bordered(Cell, 4, BorderStyle.Double, Red));
        var second = AddCell(page, row, "a", Bordered(Cell, 4, BorderStyle.Solid, Blue));

        var tree = page.Layout();

        var left = Fragment(tree, first);
        var right = Fragment(tree, second);
        Assert.Equal(BorderStyle.Double, left.Style.BorderRightStyle);
        Assert.Equal(Red, right.Style.BorderLeftColor);
        // Solid against solid of the row on the outer edges: the cell wins.
        Assert.Equal(Blue, right.Style.BorderTopColor);
        Assert.Equal(Blue, right.Style.BorderRightColor);
    }

    [Fact]
    public void A_hidden_border_suppresses_every_border_at_its_place()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Collapse with
        {
            BorderLeftStyle = BorderStyle.Hidden, BorderTopStyle = BorderStyle.Hidden,
            BorderRightStyle = BorderStyle.Hidden, BorderBottomStyle = BorderStyle.Hidden,
        });
        var row = page.Add(table, "tr", Row);
        var cell = AddCell(page, row, "a", Bordered(Cell, 5, BorderStyle.Solid, Red));

        var tree = page.Layout();

        Assert.Equal(default, Fragment(tree, cell).Border);
        Assert.Equal(8, Wrapper(tree, table).Width);
    }

    [Fact]
    public void Empty_cells_hide_drops_the_borders_and_background_of_empty_cells_only()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table with { EmptyCells = EmptyCells.Hide });
        var row = page.Add(table, "tr", Row);
        var style = Bordered(Cell, 1, BorderStyle.Solid, Red) with { BackgroundColor = Blue, EmptyCells = EmptyCells.Hide };
        var empty = AddCell(page, row, " ", style);
        var full = AddCell(page, row, "a", style);

        var tree = page.Layout();

        Assert.Equal(BorderStyle.None, Fragment(tree, empty).Style.BorderTopStyle);
        Assert.Equal(default, Fragment(tree, empty).Style.BackgroundColor);
        Assert.Equal(BorderStyle.Solid, Fragment(tree, full).Style.BorderTopStyle);
        Assert.Equal(Blue, Fragment(tree, full).Style.BackgroundColor);
    }

    [Fact]
    public void Captions_go_above_or_below_the_table_box_and_take_its_width()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var top = page.Add(table, "caption", Caption);
        page.AddText(top, "top");
        var bottom = page.Add(table, "caption", Caption with { CaptionSide = CaptionSide.Bottom });
        page.AddText(bottom, "bottom");
        var row = page.Add(table, "tr", Row);
        AddCell(page, row, new string('a', 10));

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(top).Y);
        Assert.Equal(80, tree.BoxOf(top).Width);
        Assert.Equal(16, Grid(tree, table).Y);
        Assert.Equal(32, tree.BoxOf(bottom).Y);
        Assert.Equal(48, Wrapper(tree, table).Height);
    }

    [Fact]
    public void A_wide_caption_widens_the_table()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var caption = page.Add(table, "caption", Caption);
        page.AddText(caption, new string('c', 20));
        var row = page.Add(table, "tr", Row);
        var cell = AddCell(page, row, "a");

        var tree = page.Layout();

        Assert.Equal(160, Grid(tree, table).Width);
        Assert.Equal(160, tree.BoxOf(cell).Width);
    }

    [Fact]
    public void The_header_group_comes_first_and_the_footer_group_last_whatever_their_source_order()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var foot = page.Add(table, "tfoot", Foot);
        var footCell = AddCell(page, page.Add(foot, "tr", Row), "foot");
        var body = page.Add(table, "tbody", Body);
        var bodyCell = AddCell(page, page.Add(body, "tr", Row), "body");
        var head = page.Add(table, "thead", Head);
        var headCell = AddCell(page, page.Add(head, "tr", Row), "head");

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(headCell).Y);
        Assert.Equal(16, tree.BoxOf(bodyCell).Y);
        Assert.Equal(32, tree.BoxOf(footCell).Y);
        Assert.Equal(32, tree.BoxOf(foot).Y);
    }

    [Fact]
    public void Cells_without_a_table_get_anonymous_table_and_row_and_sit_side_by_side()
    {
        var page = new LayoutHarness();
        var first = AddCell(page, page.Body, "one");
        var second = AddCell(page, page.Body, "two");
        var after = page.Add(page.Body, "div", BlockStyle with { Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(first).Y);
        Assert.Equal(0, tree.BoxOf(second).Y);
        Assert.Equal(24, tree.BoxOf(second).X);
        Assert.Equal(16, tree.BoxOf(after).Y);
    }

    [Fact]
    public void Cells_align_their_contents_top_middle_bottom_and_on_the_row_baseline()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var row = page.Add(table, "tr", Row);
        AddCell(page, row, "x", Cell with { Height = Px(100), VerticalAlign = new VerticalAlign(VerticalAlignKind.Top, 0) });
        var top = AddCell(page, row, "t", Cell with { VerticalAlign = new VerticalAlign(VerticalAlignKind.Top, 0) });
        var middle = AddCell(page, row, "m", Cell with { VerticalAlign = new VerticalAlign(VerticalAlignKind.Middle, 0) });
        var bottom = AddCell(page, row, "b", Cell with { VerticalAlign = new VerticalAlign(VerticalAlignKind.Bottom, 0) });
        var low = AddCell(page, row, "l", Cell with { PaddingTop = new(10, false) });
        var baseline = AddCell(page, row, "s");

        var tree = page.Layout();

        Assert.Equal(100, tree.BoxOf(top).Height);
        Assert.Equal(0, tree.Lines(top)[0].Y);
        Assert.Equal(42, tree.Lines(middle)[0].Y);
        Assert.Equal(84, tree.Lines(bottom)[0].Y);
        Assert.Equal(10, tree.Lines(low)[0].Y, 3);
        Assert.Equal(10, tree.Lines(baseline)[0].Y, 3);
    }

    [Fact]
    public void An_inline_table_sits_on_the_line_with_the_baseline_of_its_first_row()
    {
        var page = new LayoutHarness();
        var paragraph = page.Add(page.Body, "p", BlockStyle);
        page.AddText(paragraph, "ab ");
        var table = page.Add(paragraph, "span", InlineTable);
        var row = page.Add(table, "tr", Row);
        var cell = AddCell(page, row, "cd", Cell with { PaddingTop = new(20, false) });

        var tree = page.Layout();

        Assert.Equal(24, Wrapper(tree, table).X);
        var text = tree.Texts().First(t => FragmentQueries.TextOf(t).StartsWith('a'));
        var cellText = tree.Texts().First(t => FragmentQueries.TextOf(t) == "cd");
        Assert.Equal(text.Y, cellText.Y, 3);
        Assert.Equal(0, tree.BoxOf(cell).Y);
    }

    [Fact]
    public void An_empty_table_is_as_big_as_its_borders_in_both_border_models()
    {
        var page = new LayoutHarness();
        var separate = page.Add(page.Body, "table", Bordered(Table, 2, BorderStyle.Solid, Red) with { BorderSpacingHorizontal = 4 });
        var collapsed = page.Add(page.Body, "table", Bordered(Collapse, 2, BorderStyle.Solid, Red));
        page.Add(collapsed, "tr", Row);

        var tree = page.Layout();

        Assert.Equal(4, Wrapper(tree, separate).Width);
        Assert.Equal(4, Wrapper(tree, separate).Height);
        Assert.Equal(new Edges(1, 1, 1, 1), ((BoxFragment)Grid(tree, collapsed).Fragment).Border);
    }
}
