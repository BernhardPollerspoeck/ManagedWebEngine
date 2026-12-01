using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Table;

/// <summary>A cell placed in the table grid (CSS 2.2 §17.5): its first row and column and how many it spans.</summary>
internal sealed class GridCell(TableCellBox box, int row, int column, int rowSpan, int columnSpan)
{
    public TableCellBox Box { get; } = box;

    public int Row { get; } = row;

    public int Column { get; } = column;

    public int RowSpan { get; } = rowSpan;

    public int ColumnSpan { get; } = columnSpan;

    /// <summary>The collapsed borders of the cell's four sides (border-collapse: collapse only).</summary>
    public CollapsedBorder Top { get; set; }

    public CollapsedBorder Right { get; set; }

    public CollapsedBorder Bottom { get; set; }

    public CollapsedBorder Left { get; set; }
}

/// <summary>A row of the grid with the row group it belongs to (null for rows directly in the table).</summary>
internal sealed record GridRow(TableRowBox Box, TableRowGroupBox? Group);

/// <summary>A row group with the rows it holds in grid order.</summary>
internal sealed record GridRowGroup(TableRowGroupBox Box, int FirstRow, int RowCount);

/// <summary>A column of the grid with its column box and column group, both optional.</summary>
internal sealed record GridColumn(TableColumnBox? Box, TableColumnGroupBox? Group);

/// <summary>A column group with the columns it holds.</summary>
internal sealed record GridColumnGroup(TableColumnGroupBox Box, int FirstColumn, int ColumnCount);

/// <summary>One border segment after the conflict resolution of CSS 2.2 §17.6.2.1.</summary>
internal readonly record struct CollapsedBorder(float Width, BorderStyle Style, Color Color, int Origin)
{
    // Origins, the higher wins on a tie of width and style: cell, row, row group, column, column group, table.
    public const int Cell = 6;
    public const int Row = 5;
    public const int RowGroup = 4;
    public const int Column = 3;
    public const int ColumnGroup = 2;
    public const int Table = 1;

    public bool IsVisible => Width > 0 && Style is not (BorderStyle.None or BorderStyle.Hidden);

    /// <summary>The winner of two borders; on a full tie the first (the one to the left or above) wins.</summary>
    public static CollapsedBorder Resolve(CollapsedBorder first, CollapsedBorder second)
    {
        if (first.Style == BorderStyle.Hidden)
        {
            return first;
        }

        if (second.Style == BorderStyle.Hidden)
        {
            return second;
        }

        if (!second.IsVisible)
        {
            return first;
        }

        if (!first.IsVisible)
        {
            return second;
        }

        if (first.Width != second.Width)
        {
            return first.Width > second.Width ? first : second;
        }

        var firstRank = StyleRank(first.Style);
        var secondRank = StyleRank(second.Style);
        if (firstRank != secondRank)
        {
            return firstRank > secondRank ? first : second;
        }

        return second.Origin > first.Origin ? second : first;
    }

    public static CollapsedBorder TopOf(ComputedStyle s, int origin) => new(s.BorderTopWidth, s.BorderTopStyle, s.BorderTopColor, origin);

    public static CollapsedBorder RightOf(ComputedStyle s, int origin) => new(s.BorderRightWidth, s.BorderRightStyle, s.BorderRightColor, origin);

    public static CollapsedBorder BottomOf(ComputedStyle s, int origin) => new(s.BorderBottomWidth, s.BorderBottomStyle, s.BorderBottomColor, origin);

    public static CollapsedBorder LeftOf(ComputedStyle s, int origin) => new(s.BorderLeftWidth, s.BorderLeftStyle, s.BorderLeftColor, origin);

    // CSS 2.2 §17.6.2.1 rule 3: double, solid, dashed, dotted, ridge, outset, groove, inset.
    private static int StyleRank(BorderStyle style) => style switch
    {
        BorderStyle.Double => 8,
        BorderStyle.Solid => 7,
        BorderStyle.Dashed => 6,
        BorderStyle.Dotted => 5,
        BorderStyle.Ridge => 4,
        BorderStyle.Outset => 3,
        BorderStyle.Groove => 2,
        BorderStyle.Inset => 1,
        _ => 0,
    };
}

/// <summary>
/// The table grid of a table box (CSS 2.2 §17.5, HTML table processing model): rows in display order (the first header
/// group on top, the first footer group at the bottom), cells in their slots with colspan and rowspan, columns and
/// column groups, and for border-collapse: collapse the resolved border of every cell side and of the table's edges.
/// </summary>
internal sealed class TableGrid
{
    private readonly GridCell?[,] _slots;

    private TableGrid(List<GridRow> rows, List<GridRowGroup> groups, List<GridColumn> columns, List<GridColumnGroup> columnGroups,
        List<GridCell> cells)
    {
        Rows = rows;
        Groups = groups;
        Columns = columns;
        ColumnGroups = columnGroups;
        Cells = cells;
        _slots = new GridCell?[rows.Count, columns.Count];
        foreach (var cell in cells)
        {
            for (var r = cell.Row; r < cell.Row + cell.RowSpan; r++)
            {
                for (var c = cell.Column; c < cell.Column + cell.ColumnSpan; c++)
                {
                    _slots[r, c] ??= cell;
                }
            }
        }
    }

    public List<GridRow> Rows { get; }

    public List<GridRowGroup> Groups { get; }

    public List<GridColumn> Columns { get; }

    public List<GridColumnGroup> ColumnGroups { get; }

    public List<GridCell> Cells { get; }

    /// <summary>Half of the collapsed outer borders: the table box's border widths in the collapsing model.</summary>
    public Edges CollapsedTableBorder { get; private set; }

    public GridCell? CellAt(int row, int column) => _slots[row, column];

    public static TableGrid Build(TableBox table)
    {
        // Columns from the column boxes, in order; a column group without columns spans its own `span`.
        var columns = new List<GridColumn>();
        var columnGroups = new List<GridColumnGroup>();
        foreach (var child in table.Children)
        {
            switch (child)
            {
                case TableColumnGroupBox group:
                    var first = columns.Count;
                    foreach (var column in group.Children.OfType<TableColumnBox>())
                    {
                        AddColumns(columns, column, group);
                    }

                    if (columns.Count == first)
                    {
                        for (var i = 0; i < Math.Max(1, group.Style.ColumnSpan); i++)
                        {
                            columns.Add(new GridColumn(null, group));
                        }
                    }

                    columnGroups.Add(new GridColumnGroup(group, first, columns.Count - first));
                    break;
                case TableColumnBox column:
                    AddColumns(columns, column, null);
                    break;
            }
        }

        // Row order (CSS 2.2 §17.2): the first header group first, the first footer group last, the rest in tree order.
        var sections = new List<(TableRowGroupBox? Group, List<TableRowBox> Rows)>();
        TableRowGroupBox? header = null;
        TableRowGroupBox? footer = null;
        foreach (var child in table.Children)
        {
            switch (child)
            {
                case TableRowGroupBox group when header is null && group.Style.Display.Outside == DisplayOutside.TableHeaderGroup:
                    header = group;
                    break;
                case TableRowGroupBox group when footer is null && group.Style.Display.Outside == DisplayOutside.TableFooterGroup:
                    footer = group;
                    break;
                case TableRowGroupBox group:
                    sections.Add((group, group.Children.OfType<TableRowBox>().ToList()));
                    break;
                case TableRowBox row when sections.Count > 0 && sections[^1].Group is null:
                    // Consecutive rows directly in the table form one section, so row spans reach across them.
                    sections[^1].Rows.Add(row);
                    break;
                case TableRowBox row:
                    sections.Add((null, [row]));
                    break;
            }
        }

        if (header is not null)
        {
            sections.Insert(0, (header, header.Children.OfType<TableRowBox>().ToList()));
        }

        if (footer is not null)
        {
            sections.Add((footer, footer.Children.OfType<TableRowBox>().ToList()));
        }

        var rows = new List<GridRow>();
        var groups = new List<GridRowGroup>();
        var cells = new List<GridCell>();
        var occupied = new List<HashSet<int>>();
        var columnCount = columns.Count;
        foreach (var (group, sectionRows) in sections)
        {
            var firstRow = rows.Count;
            var end = firstRow + sectionRows.Count;
            foreach (var row in sectionRows)
            {
                var r = rows.Count;
                rows.Add(new GridRow(row, group));
                while (occupied.Count <= r)
                {
                    occupied.Add([]);
                }

                var c = 0;
                foreach (var cellBox in row.Children.OfType<TableCellBox>())
                {
                    while (occupied[r].Contains(c))
                    {
                        c++;
                    }

                    // HTML: rowspan 0 spans to the end of the row group; no cell spans out of its group.
                    var rowSpan = cellBox.Style.RowSpan <= 0 ? end - r : Math.Min(cellBox.Style.RowSpan, end - r);
                    var columnSpan = Math.Max(1, cellBox.Style.ColumnSpan);
                    for (var rr = r; rr < r + rowSpan; rr++)
                    {
                        while (occupied.Count <= rr)
                        {
                            occupied.Add([]);
                        }

                        for (var cc = c; cc < c + columnSpan; cc++)
                        {
                            occupied[rr].Add(cc);
                        }
                    }

                    cells.Add(new GridCell(cellBox, r, c, rowSpan, columnSpan));
                    c += columnSpan;
                    columnCount = Math.Max(columnCount, c);
                }
            }

            if (group is not null)
            {
                groups.Add(new GridRowGroup(group, firstRow, sectionRows.Count));
            }
        }

        while (columns.Count < columnCount)
        {
            columns.Add(new GridColumn(null, null));
        }

        var grid = new TableGrid(rows, groups, columns, columnGroups, cells);
        if (table.Style.BorderCollapse == BorderCollapse.Collapse)
        {
            grid.ResolveCollapsedBorders(table.Style);
        }

        return grid;
    }

    private static void AddColumns(List<GridColumn> columns, TableColumnBox column, TableColumnGroupBox? group)
    {
        for (var i = 0; i < Math.Max(1, column.Style.ColumnSpan); i++)
        {
            columns.Add(new GridColumn(column, group));
        }
    }

    // CSS 2.2 §17.6.2: every border segment between two grid slots is resolved from the borders of the cells, rows,
    // row groups, columns, column groups and the table that meet there.
    private void ResolveCollapsedBorders(ComputedStyle table)
    {
        var rowCount = Rows.Count;
        var columnCount = Columns.Count;
        if (rowCount == 0 || columnCount == 0)
        {
            // No grid slots to resolve against: the table keeps half of its own borders.
            CollapsedTableBorder = new Edges(table.BorderTopWidth / 2, table.BorderRightWidth / 2, table.BorderBottomWidth / 2,
                table.BorderLeftWidth / 2);
            return;
        }

        var horizontal = new CollapsedBorder[rowCount + 1, columnCount];
        var vertical = new CollapsedBorder[rowCount, columnCount + 1];
        for (var r = 0; r <= rowCount; r++)
        {
            for (var c = 0; c < columnCount; c++)
            {
                horizontal[r, c] = HorizontalSegment(table, r, c);
            }
        }

        for (var r = 0; r < rowCount; r++)
        {
            for (var c = 0; c <= columnCount; c++)
            {
                vertical[r, c] = VerticalSegment(table, r, c);
            }
        }

        foreach (var cell in Cells)
        {
            cell.Top = Widest(Enumerable.Range(cell.Column, cell.ColumnSpan).Select(c => horizontal[cell.Row, c]));
            cell.Bottom = Widest(Enumerable.Range(cell.Column, cell.ColumnSpan).Select(c => horizontal[cell.Row + cell.RowSpan, c]));
            cell.Left = Widest(Enumerable.Range(cell.Row, cell.RowSpan).Select(r => vertical[r, cell.Column]));
            cell.Right = Widest(Enumerable.Range(cell.Row, cell.RowSpan).Select(r => vertical[r, cell.Column + cell.ColumnSpan]));
        }

        float Half(IEnumerable<CollapsedBorder> segments) => segments.Select(s => s.IsVisible ? s.Width : 0).DefaultIfEmpty(0).Max() / 2;
        CollapsedTableBorder = new Edges(
            Half(Enumerable.Range(0, columnCount).Select(c => horizontal[0, c])),
            Half(Enumerable.Range(0, rowCount).Select(r => vertical[r, columnCount])),
            Half(Enumerable.Range(0, columnCount).Select(c => horizontal[rowCount, c])),
            Half(Enumerable.Range(0, rowCount).Select(r => vertical[r, 0])));
    }

    private static CollapsedBorder Widest(IEnumerable<CollapsedBorder> segments)
    {
        var result = default(CollapsedBorder);
        foreach (var segment in segments)
        {
            if (segment.IsVisible && (!result.IsVisible || segment.Width > result.Width))
            {
                result = segment;
            }
        }

        return result;
    }

    // The segment above row r (r = Rows.Count: below the last row) in column c.
    private CollapsedBorder HorizontalSegment(ComputedStyle table, int r, int c)
    {
        var above = r > 0 ? _slots[r - 1, c] : null;
        var below = r < Rows.Count ? _slots[r, c] : null;
        if (above is not null && above == below)
        {
            return default;
        }

        var result = default(CollapsedBorder);
        void Add(CollapsedBorder candidate) => result = CollapsedBorder.Resolve(result, candidate);
        if (above is not null)
        {
            Add(CollapsedBorder.BottomOf(above.Box.Style, CollapsedBorder.Cell));
        }

        if (below is not null)
        {
            Add(CollapsedBorder.TopOf(below.Box.Style, CollapsedBorder.Cell));
        }

        if (r > 0)
        {
            Add(CollapsedBorder.BottomOf(Rows[r - 1].Box.Style, CollapsedBorder.Row));
        }

        if (r < Rows.Count)
        {
            Add(CollapsedBorder.TopOf(Rows[r].Box.Style, CollapsedBorder.Row));
        }

        foreach (var group in Groups)
        {
            if (group.FirstRow + group.RowCount == r && group.RowCount > 0)
            {
                Add(CollapsedBorder.BottomOf(group.Box.Style, CollapsedBorder.RowGroup));
            }

            if (group.FirstRow == r && group.RowCount > 0)
            {
                Add(CollapsedBorder.TopOf(group.Box.Style, CollapsedBorder.RowGroup));
            }
        }

        if (r == 0 || r == Rows.Count)
        {
            var column = Columns[c];
            Func<ComputedStyle, int, CollapsedBorder> side = r == 0 ? CollapsedBorder.TopOf : CollapsedBorder.BottomOf;
            if (column.Box is not null)
            {
                Add(side(column.Box.Style, CollapsedBorder.Column));
            }

            if (column.Group is not null)
            {
                Add(side(column.Group.Style, CollapsedBorder.ColumnGroup));
            }

            Add(side(table, CollapsedBorder.Table));
        }

        return result;
    }

    // The segment left of column c (c = Columns.Count: right of the last column) in row r.
    private CollapsedBorder VerticalSegment(ComputedStyle table, int r, int c)
    {
        var left = c > 0 ? _slots[r, c - 1] : null;
        var right = c < Columns.Count ? _slots[r, c] : null;
        if (left is not null && left == right)
        {
            return default;
        }

        var result = default(CollapsedBorder);
        void Add(CollapsedBorder candidate) => result = CollapsedBorder.Resolve(result, candidate);
        if (left is not null)
        {
            Add(CollapsedBorder.RightOf(left.Box.Style, CollapsedBorder.Cell));
        }

        if (right is not null)
        {
            Add(CollapsedBorder.LeftOf(right.Box.Style, CollapsedBorder.Cell));
        }

        var outer = c == 0 || c == Columns.Count;
        Func<ComputedStyle, int, CollapsedBorder> outerSide = c == 0 ? CollapsedBorder.LeftOf : CollapsedBorder.RightOf;
        if (outer)
        {
            Add(outerSide(Rows[r].Box.Style, CollapsedBorder.Row));
            if (Rows[r].Group is { } group)
            {
                Add(outerSide(group.Style, CollapsedBorder.RowGroup));
            }
        }

        if (c > 0 && Columns[c - 1].Box is { } leftColumn)
        {
            Add(CollapsedBorder.RightOf(leftColumn.Style, CollapsedBorder.Column));
        }

        if (c < Columns.Count && Columns[c].Box is { } rightColumn)
        {
            Add(CollapsedBorder.LeftOf(rightColumn.Style, CollapsedBorder.Column));
        }

        foreach (var group in ColumnGroups)
        {
            if (group.FirstColumn + group.ColumnCount == c && group.ColumnCount > 0)
            {
                Add(CollapsedBorder.RightOf(group.Box.Style, CollapsedBorder.ColumnGroup));
            }

            if (group.FirstColumn == c && group.ColumnCount > 0)
            {
                Add(CollapsedBorder.LeftOf(group.Box.Style, CollapsedBorder.ColumnGroup));
            }
        }

        if (outer)
        {
            Add(outerSide(table, CollapsedBorder.Table));
        }

        return result;
    }
}
