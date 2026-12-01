using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Table fix-up of the box tree builder (CSS Tables 3 §3.9, CSS 2.2 §17.2.1).</summary>
public sealed class TableFixUpTests
{
    private static readonly ComputedStyle Table = BlockStyle with { Display = new Display(DisplayOutside.Block, DisplayInside.Table, false) };
    private static readonly ComputedStyle Row = BlockStyle with { Display = new Display(DisplayOutside.TableRow, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Cell = BlockStyle with { Display = new Display(DisplayOutside.TableCell, DisplayInside.Flow, false) };
    private static readonly ComputedStyle RowGroup = BlockStyle with { Display = new Display(DisplayOutside.TableRowGroup, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Caption = BlockStyle with { Display = new Display(DisplayOutside.TableCaption, DisplayInside.Flow, false) };
    private static readonly ComputedStyle ColumnGroup = BlockStyle with { Display = new Display(DisplayOutside.TableColumnGroup, DisplayInside.Flow, false) };
    private static readonly ComputedStyle Column = BlockStyle with { Display = new Display(DisplayOutside.TableColumn, DisplayInside.Flow, false) };

    private static Box Body(LayoutHarness page) => page.BuildBoxes().Children[0].Children[0];

    [Fact]
    public void A_table_becomes_a_wrapper_with_its_captions_and_the_table_box()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        page.AddText(table, "\n  ");
        var row = page.Add(table, "tr", Row);
        page.AddText(row, " ");
        var cell = page.Add(row, "td", Cell);
        page.AddText(cell, "x");
        page.AddText(table, "\n");
        var caption = page.Add(table, "caption", Caption);
        page.AddText(caption, "title");

        var wrapper = Assert.IsType<TableWrapperBox>(Assert.Single(Body(page).Children));

        Assert.Equal(table, wrapper.Node);
        Assert.Equal(caption, Assert.IsType<TableCaptionBox>(wrapper.Children[0]).Node);
        var tableBox = Assert.IsType<TableBox>(wrapper.Children[1]);
        var rowBox = Assert.IsType<TableRowBox>(Assert.Single(tableBox.Children));
        var cellBox = Assert.IsType<TableCellBox>(Assert.Single(rowBox.Children));
        Assert.Equal(cell, cellBox.Node);
        Assert.True(cellBox.ChildrenAreInline);
    }

    [Fact]
    public void Content_directly_in_a_table_gets_an_anonymous_row_and_cell()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        page.AddText(table, "loose text");

        var tableBox = Body(page).Children[0].Children[0];

        var row = Assert.IsType<TableRowBox>(Assert.Single(tableBox.Children));
        Assert.Null(row.Node);
        var cell = Assert.IsType<TableCellBox>(Assert.Single(row.Children));
        Assert.Null(cell.Node);
        Assert.Equal("loose text", Assert.IsType<TextBox>(Assert.Single(cell.Children)).Text);
    }

    [Fact]
    public void Cells_outside_a_table_share_one_anonymous_table_and_row()
    {
        var page = new LayoutHarness();
        var first = page.Add(page.Body, "div", Cell);
        page.AddText(page.Body, " ");
        var second = page.Add(page.Body, "div", Cell);
        var after = page.Add(page.Body, "p", BlockStyle);

        var body = Body(page);

        Assert.Equal(2, body.Children.Count);
        var wrapper = Assert.IsType<TableWrapperBox>(body.Children[0]);
        Assert.Null(wrapper.Node);
        Assert.Equal(DisplayOutside.Block, wrapper.Style.Display.Outside);
        var row = Assert.IsType<TableRowBox>(Assert.Single(wrapper.Children[0].Children));
        Assert.Equal([first, second], row.Children.Select(c => c.Node));
        Assert.Equal(after, body.Children[1].Node);
    }

    [Fact]
    public void A_row_inside_an_inline_box_gets_an_inline_level_anonymous_table()
    {
        var page = new LayoutHarness();
        var span = page.Add(page.Body, "span", InlineStyle);
        page.Add(span, "div", Row);

        var inline = Assert.IsType<InlineBox>(Assert.Single(Body(page).Children));

        var wrapper = Assert.IsType<TableWrapperBox>(Assert.Single(inline.Children));
        Assert.Equal(DisplayOutside.Inline, wrapper.Style.Display.Outside);
    }

    [Fact]
    public void Row_groups_wrap_stray_cells_in_rows_and_columns_lose_their_content()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        var group = page.Add(table, "colgroup", ColumnGroup);
        var column = page.Add(group, "col", Column);
        page.AddText(column, "ignored");
        page.AddText(group, "ignored");
        var body = page.Add(table, "tbody", RowGroup);
        page.Add(body, "td", Cell);

        var tableBox = Body(page).Children[0].Children[0];

        var groupBox = Assert.IsType<TableColumnGroupBox>(tableBox.Children[0]);
        Assert.Empty(Assert.IsType<TableColumnBox>(Assert.Single(groupBox.Children)).Children);
        var rowGroup = Assert.IsType<TableRowGroupBox>(tableBox.Children[1]);
        var row = Assert.IsType<TableRowBox>(Assert.Single(rowGroup.Children));
        Assert.Null(row.Node);
        Assert.IsType<TableCellBox>(Assert.Single(row.Children));
    }

    [Fact]
    public void A_table_in_block_flow_is_laid_out_by_the_table_context()
    {
        var page = new LayoutHarness();
        var table = page.Add(page.Body, "table", Table);
        page.Add(table, "td", Cell with { Height = Px(50) });
        var after = page.Add(page.Body, "div", BlockStyle with { Height = Px(10) });

        var tree = page.Layout();

        var wrapper = tree.BoxesOf(table)[0];
        Assert.IsType<TableWrapperBox>(((BoxFragment)wrapper.Fragment).Box);
        Assert.Equal(50, wrapper.Height);
        Assert.Equal(50, tree.BoxOf(after).Y);
    }
}
