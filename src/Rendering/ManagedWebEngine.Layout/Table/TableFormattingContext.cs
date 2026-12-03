using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Table;

/// <summary>
/// Table layout (CSS 2.2 §17): lays out a <see cref="TableWrapperBox"/>, i.e. the table box with its captions
/// (caption-side), the grid of row groups (header first, footer last), rows, cells (colspan, rowspan), columns and
/// column groups; automatic and fixed column widths (table-layout) with auto, fixed and percentage table and cell widths;
/// the separated (border-spacing, empty-cells) and the collapsing border model with its conflict resolution; row heights
/// and the vertical alignment of cells (top, middle, bottom, baseline). Cell contents are laid out through
/// <see cref="ILayoutContext.LayoutChild"/> by the block or inline context.
/// </summary>
/// <remarks>
/// Fragments: the wrapper holds the captions and the table box. The table box's fragment holds, in CSS table painting
/// order, the column groups, columns, row groups, rows and then the cells, so the backgrounds stack as §17.5.1 says.
/// In the collapsing model a cell's fragment carries the resolved borders in its style: half the width on inner sides
/// (the neighbour paints the other half), the full width on the table's outer edges.
/// </remarks>
public sealed class TableFormattingContext : IFormattingContext
{
    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var table = TableOf(box);
        var grid = TableGrid.Build(table);
        var model = new TableModel(table, grid, context, space.PercentageResolutionInlineSize);
        var captions = box.Children.OfType<TableCaptionBox>().ToList();

        // The table box's border-box width (CSS 2.2 §17.5.2): fixed by the parent, specified, or shrink-to-fit.
        var captionMin = captions.Select(c => context.GetIntrinsicSizes(c).MinContent + HorizontalMargins(c.Style)).DefaultIfEmpty(0).Max();
        var specified = SpecifiedWidth(table.Style, model.Edges, space.PercentageResolutionInlineSize)
            ?? KeywordWidth(table.Style, model, space.AvailableInlineSize);
        float tableWidth;
        if (space.IsFixedInlineSize)
        {
            tableWidth = space.AvailableInlineSize;
        }
        else if (specified is { } width)
        {
            tableWidth = model.IsFixedLayout ? Math.Max(width, model.FixedMinimum(width)) : Math.Max(width, model.MinWidth);
        }
        else
        {
            tableWidth = Math.Max(model.MinWidth, Math.Min(space.AvailableInlineSize, model.MaxWidth));
        }

        tableWidth = Math.Max(tableWidth, captionMin);
        var columnWidths = model.ColumnWidths(tableWidth);
        var tableFragment = model.LayoutGrid(tableWidth, columnWidths, space.PercentageResolutionBlockSize, out var firstBaseline);

        // The wrapper: captions above or below the table box, as wide as the table box.
        var children = new List<Fragment>();
        var y = 0f;
        void AddCaptions(CaptionSide side)
        {
            foreach (var caption in captions.Where(c => c.Style.CaptionSide == side))
            {
                var edges = BoxModel.ResolveEdges(caption.Style, tableWidth);
                var available = Math.Max(0, tableWidth - edges.Margin.Left - edges.Margin.Right);
                var captionWidth = BoxModel.ResolveInlineSize(caption.Style, edges, tableWidth) ?? available;
                var result = context.LayoutChild(caption, new ConstraintSpace(captionWidth, null, tableWidth, null) { IsFixedInlineSize = true });
                children.Add(LayoutHelpers.MoveTo(result.Fragment, new Point(edges.Margin.Left, y + edges.Margin.Top)));
                y += edges.Margin.Top + result.Fragment.Size.Height + edges.Margin.Bottom;
            }
        }

        AddCaptions(CaptionSide.Top);
        var tableY = y;
        children.Add(LayoutHelpers.MoveTo(tableFragment, new Point(0, tableY)));
        y += tableFragment.Size.Height;
        AddCaptions(CaptionSide.Bottom);

        var wrapperStyle = Undecorated(box.Style);
        var wrapper = new BoxFragment(default, new Size(tableWidth, y), box, wrapperStyle, default, default, children,
            false, null);
        // CSS 2.2 §10.8.1: the baseline of an inline-table is the baseline of its first row.
        var baseline = firstBaseline is { } b ? tableY + b : (float?)null;
        return new LayoutResult(wrapper) { FirstBaseline = baseline, LastBaseline = baseline };
    }

    public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var table = TableOf(box);
        var model = new TableModel(table, TableGrid.Build(table), context, 0);
        var captionMin = box.Children.OfType<TableCaptionBox>()
            .Select(c => context.GetIntrinsicSizes(c).MinContent + HorizontalMargins(c.Style)).DefaultIfEmpty(0).Max();
        float min;
        float max;
        if (LayoutHelpers.FixedBorderBoxWidth(table.Style) is { } width)
        {
            min = max = model.IsFixedLayout ? Math.Max(width, model.FixedMinimum(width)) : Math.Max(width, model.MinWidth);
        }
        else
        {
            min = model.MinWidth;
            max = Math.Max(model.MinWidth, model.MaxWidth);
            if (table.Style.Width.Kind == LengthKind.MinContent)
            {
                max = min;
            }
            else if (table.Style.Width.Kind == LengthKind.MaxContent)
            {
                min = max;
            }
        }

        return new IntrinsicSizes(Math.Max(min, captionMin), Math.Max(max, captionMin));
    }

    private static TableBox TableOf(Box box) =>
        box.Children.OfType<TableBox>().FirstOrDefault()
        ?? throw new InvalidOperationException("A table wrapper box holds a table box.");

    private static float HorizontalMargins(ComputedStyle style) => LayoutHelpers.FixedMargin(style.MarginLeft) + LayoutHelpers.FixedMargin(style.MarginRight);

    // The table's specified border-box width; a percentage resolves against the containing block.
    private static float? SpecifiedWidth(ComputedStyle style, in BoxEdges edges, float containingWidth) =>
        style.Width.Kind is LengthKind.Length or LengthKind.Percentage
            ? BoxModel.ResolveInlineSize(style with { MinWidth = default, MaxWidth = new MaxSize(0, LengthKind.None) }, edges, containingWidth)
            : null;

    // The table's border-box width for a sizing keyword (CSS Sizing 3 §3.2): its min-content or max-content width, or that
    // range fitted into the available space or the fit-content() length; null for the other kinds.
    private static float? KeywordWidth(ComputedStyle style, TableModel model, float available)
    {
        var max = Math.Max(model.MinWidth, model.MaxWidth);
        return style.Width.Kind switch
        {
            LengthKind.MinContent => model.MinWidth,
            LengthKind.MaxContent => max,
            LengthKind.FitContent => Math.Max(model.MinWidth, Math.Min(available, max)),
            LengthKind.FitContentLength => Math.Max(model.MinWidth, Math.Min(style.BoxSizing == BoxSizing.BorderBox
                ? style.Width.Value
                : style.Width.Value + model.Edges.Border.Left + model.Edges.Border.Right + model.Edges.Padding.Left + model.Edges.Padding.Right, max)),
            _ => null,
        };
    }

    /// <summary>A style that paints neither borders nor a background (the wrapper; rows, columns and groups).</summary>
    internal static ComputedStyle Undecorated(ComputedStyle style) => style with
    {
        BorderTopWidth = 0, BorderRightWidth = 0, BorderBottomWidth = 0, BorderLeftWidth = 0,
        BorderTopStyle = BorderStyle.None, BorderRightStyle = BorderStyle.None,
        BorderBottomStyle = BorderStyle.None, BorderLeftStyle = BorderStyle.None,
        BackgroundColor = default, BackgroundLayers = [BackgroundLayer.Initial],
    };
}

/// <summary>The per-layout state of one table: grid, edges, spacing and the column width constraints.</summary>
internal sealed class TableModel
{
    private readonly TableBox _table;
    private readonly TableGrid _grid;
    private readonly ILayoutContext _context;
    private readonly bool _collapse;
    private readonly float[] _min;
    private readonly float[] _max;
    private readonly float?[] _percent;
    private readonly bool[] _fixed;

    public TableModel(TableBox table, TableGrid grid, ILayoutContext context, float containingWidth)
    {
        _table = table;
        _grid = grid;
        _context = context;
        var style = table.Style;
        _collapse = style.BorderCollapse == BorderCollapse.Collapse;
        var edges = BoxModel.ResolveEdges(style, containingWidth);
        // In the collapsing model the table has no padding and half the outer collapsed borders (CSS 2.2 §17.6.2).
        Edges = _collapse ? edges with { Border = grid.CollapsedTableBorder, Padding = default } : edges;
        SpacingX = _collapse ? 0 : style.BorderSpacingHorizontal;
        SpacingY = _collapse ? 0 : style.BorderSpacingVertical;
        IsFixedLayout = style.TableLayout == TableLayout.Fixed && style.Width.Kind != LengthKind.Auto;

        var count = grid.Columns.Count;
        _min = new float[count];
        _max = new float[count];
        _percent = new float?[count];
        _fixed = new bool[count];
        if (!IsFixedLayout)
        {
            MeasureColumns();
        }
    }

    public BoxEdges Edges { get; }

    public float SpacingX { get; }

    public float SpacingY { get; }

    public bool IsFixedLayout { get; }

    /// <summary>Borders, padding and spacing around and between the columns.</summary>
    public float Extras => Edges.Border.Left + Edges.Border.Right + Edges.Padding.Left + Edges.Padding.Right
        + (_grid.Columns.Count > 0 ? SpacingX * (_grid.Columns.Count + 1) : 0);

    public float MinWidth => _min.Sum() + Extras;

    /// <summary>The max-content width; percentage columns widen it so they get their share (CSS 2.2 §17.5.2.2 as browsers do).</summary>
    public float MaxWidth
    {
        get
        {
            var max = _max.Sum();
            var percentSum = 0f;
            var otherMax = 0f;
            for (var i = 0; i < _max.Length; i++)
            {
                if (_percent[i] is { } p && p > 0)
                {
                    max = Math.Max(max, _max[i] * 100 / p);
                    percentSum += p;
                }
                else
                {
                    otherMax += _max[i];
                }
            }

            if (percentSum is > 0 and < 100 && otherMax > 0)
            {
                max = Math.Max(max, otherMax * 100 / (100 - percentSum));
            }

            return max + Extras;
        }
    }

    /// <summary>table-layout: fixed: the width the columns with a specified width need.</summary>
    public float FixedMinimum(float tableWidth)
    {
        var widths = FixedColumnWidths(tableWidth, out _);
        return widths.Sum() + Extras;
    }

    /// <summary>The used column widths (border-box widths of single-column cells) for a table box of the given width.</summary>
    public float[] ColumnWidths(float tableWidth)
    {
        var grid = Math.Max(0, tableWidth - Extras);
        return IsFixedLayout ? FixedLayout(grid, tableWidth) : AutoLayout(grid);
    }

    // Automatic table layout, step 1: min and max widths of the columns from their cells (CSS 2.2 §17.5.2.2).
    private void MeasureColumns()
    {
        for (var c = 0; c < _grid.Columns.Count; c++)
        {
            if (_grid.Columns[c].Box?.Style.Width is { } width)
            {
                ApplyWidth(c, width);
                if (width.Kind == LengthKind.Length)
                {
                    _min[c] = Math.Max(_min[c], width.Value);
                    _max[c] = Math.Max(_max[c], width.Value);
                }
            }
        }

        foreach (var cell in _grid.Cells.Where(c => c.ColumnSpan == 1))
        {
            var sizes = CellIntrinsicSizes(cell);
            var c = cell.Column;
            _min[c] = Math.Max(_min[c], sizes.MinContent);
            _max[c] = Math.Max(_max[c], sizes.MaxContent);
            ApplyWidth(c, cell.Box.Style.Width);
        }

        // Spanning cells: what they need beyond their columns goes to those columns in proportion to their max width.
        foreach (var cell in _grid.Cells.Where(c => c.ColumnSpan > 1).OrderBy(c => c.ColumnSpan))
        {
            var sizes = CellIntrinsicSizes(cell);
            var spacing = SpacingX * (cell.ColumnSpan - 1);
            Spread(_min, cell, sizes.MinContent - spacing);
            Spread(_max, cell, sizes.MaxContent - spacing);
        }

        for (var c = 0; c < _max.Length; c++)
        {
            _max[c] = Math.Max(_max[c], _min[c]);
        }
    }

    private void ApplyWidth(int column, LengthPercentageAuto width)
    {
        // A calc() with percentages has no single percentage to reserve: auto layout treats it as auto, as browsers do.
        if (width.Kind == LengthKind.Percentage && width.Calc is null)
        {
            _percent[column] = Math.Max(_percent[column] ?? 0, width.Value);
        }
        else if (width.Kind == LengthKind.Length)
        {
            _fixed[column] = true;
        }
    }

    private void Spread(float[] widths, GridCell cell, float needed)
    {
        var range = Enumerable.Range(cell.Column, cell.ColumnSpan).ToList();
        var have = range.Sum(c => widths[c]);
        if (needed <= have)
        {
            return;
        }

        var weight = range.Sum(c => _max[c]);
        foreach (var c in range)
        {
            widths[c] += (needed - have) * (weight > 0 ? _max[c] / weight : 1f / range.Count);
        }
    }

    // Automatic table layout, step 2: every column gets its minimum; the rest goes first to percentage columns, then to
    // columns with a fixed width up to it, then to auto columns up to their max width; what is left widens the auto
    // columns (or else the others) in proportion to their max width.
    private float[] AutoLayout(float grid)
    {
        var widths = (float[])_min.Clone();
        var remaining = grid - widths.Sum();
        if (remaining <= 0)
        {
            return widths;
        }

        for (var c = 0; c < widths.Length && remaining > 0; c++)
        {
            if (_percent[c] is { } p)
            {
                var give = Math.Min(remaining, Math.Max(0, p / 100 * grid - widths[c]));
                widths[c] += give;
                remaining -= give;
            }
        }

        bool IsAuto(int c) => _percent[c] is null && !_fixed[c];
        remaining = Grow(widths, remaining, c => _percent[c] is null && _fixed[c]);
        remaining = Grow(widths, remaining, IsAuto);
        if (remaining > 0)
        {
            var targets = Enumerable.Range(0, widths.Length).Where(IsAuto).ToList();
            if (targets.Count == 0)
            {
                targets = Enumerable.Range(0, widths.Length).Where(c => _percent[c] is null).ToList();
            }

            if (targets.Count == 0)
            {
                targets = Enumerable.Range(0, widths.Length).ToList();
            }

            var weight = targets.Sum(c => _max[c]);
            foreach (var c in targets)
            {
                widths[c] += remaining * (weight > 0 ? _max[c] / weight : 1f / targets.Count);
            }
        }

        return widths;
    }

    private float Grow(float[] widths, float remaining, Func<int, bool> selected)
    {
        var need = Enumerable.Range(0, widths.Length).Where(selected).Sum(c => Math.Max(0, _max[c] - widths[c]));
        if (remaining <= 0 || need <= 0)
        {
            return remaining;
        }

        var factor = Math.Min(1, remaining / need);
        for (var c = 0; c < widths.Length; c++)
        {
            if (selected(c))
            {
                widths[c] += Math.Max(0, _max[c] - widths[c]) * factor;
            }
        }

        return remaining - need * factor;
    }

    // Fixed table layout (CSS 2.2 §17.5.2.1): widths from the column boxes, else from the cells of the first row; the
    // other columns share what is left equally; space beyond all columns is spread over them.
    private float[] FixedLayout(float grid, float tableWidth)
    {
        var widths = FixedColumnWidths(tableWidth, out var known);
        var unknown = Enumerable.Range(0, widths.Length).Where(c => !known[c]).ToList();
        var remaining = grid - widths.Sum();
        if (remaining > 0)
        {
            var targets = unknown.Count > 0 ? unknown : Enumerable.Range(0, widths.Length).ToList();
            var weight = targets.Sum(c => widths[c]);
            foreach (var c in targets)
            {
                widths[c] += remaining * (unknown.Count > 0 || weight <= 0 ? 1f / targets.Count : widths[c] / weight);
            }
        }

        return widths;
    }

    private float[] FixedColumnWidths(float tableWidth, out bool[] known)
    {
        var count = _grid.Columns.Count;
        var widths = new float[count];
        var isKnown = new bool[count];
        known = isKnown;
        var grid = Math.Max(0, tableWidth - Extras);
        for (var c = 0; c < count; c++)
        {
            if (_grid.Columns[c].Box?.Style.Width is { Kind: LengthKind.Length or LengthKind.Percentage } width)
            {
                widths[c] = width.Resolve(grid);
                known[c] = true;
            }
        }

        foreach (var cell in _grid.Cells.Where(c => c.Row == 0))
        {
            var style = cell.Box.Style;
            float? cellWidth = style.Width.Kind switch
            {
                LengthKind.Length => LayoutHelpers.FixedBorderBoxWidth(style) - OwnBorders(style) + CollapsedBorders(cell),
                LengthKind.Percentage => style.Width.Resolve(grid),
                _ => null,
            };
            var columns = Enumerable.Range(cell.Column, cell.ColumnSpan).Where(c => !isKnown[c]).ToList();
            if (cellWidth is not { } w || columns.Count == 0)
            {
                continue;
            }

            var share = Math.Max(0, w - SpacingX * (cell.ColumnSpan - 1)) / columns.Count;
            foreach (var c in columns)
            {
                widths[c] = share;
                known[c] = true;
            }
        }

        return widths;
    }

    private IntrinsicSizes CellIntrinsicSizes(GridCell cell)
    {
        var sizes = _context.GetIntrinsicSizes(cell.Box);
        if (!_collapse)
        {
            return sizes;
        }

        var adjust = CollapsedBorders(cell) - OwnBorders(cell.Box.Style);
        return new IntrinsicSizes(Math.Max(0, sizes.MinContent + adjust), Math.Max(0, sizes.MaxContent + adjust));
    }

    private static float OwnBorders(ComputedStyle style) => style.BorderLeftWidth + style.BorderRightWidth;

    private float CollapsedBorders(GridCell cell) => _collapse ? (Visible(cell.Left) + Visible(cell.Right)) / 2 : OwnBorders(cell.Box.Style);

    private static float Visible(CollapsedBorder border) => border.IsVisible ? border.Width : 0;

    /// <summary>Lays out the cells into rows and builds the table box's fragment (its offset is set by the caller).</summary>
    public BoxFragment LayoutGrid(float tableWidth, float[] columnWidths, float? percentageBaseHeight, out float? firstBaseline)
    {
        var rowCount = _grid.Rows.Count;
        var columnX = new float[columnWidths.Length + 1];
        columnX[0] = Edges.Border.Left + Edges.Padding.Left + SpacingX;
        for (var c = 0; c < columnWidths.Length; c++)
        {
            columnX[c + 1] = columnX[c] + columnWidths[c] + SpacingX;
        }

        // Cells laid out at their width; row heights from the cells that span one row, with baseline alignment.
        var laidOut = new Dictionary<GridCell, (BoxFragment Fragment, float Baseline)>();
        foreach (var cell in _grid.Cells)
        {
            var width = columnX[cell.Column + cell.ColumnSpan] - columnX[cell.Column] - SpacingX;
            laidOut[cell] = LayoutCell(cell, width, tableWidth);
        }

        var heights = new float[rowCount];
        var baselines = new float?[rowCount];
        for (var r = 0; r < rowCount; r++)
        {
            var rowStyle = _grid.Rows[r].Box.Style;
            heights[r] = rowStyle.Height.Kind == LengthKind.Length ? rowStyle.Height.Value : 0;
        }

        foreach (var (cell, (fragment, baseline)) in laidOut.Where(e => e.Key.RowSpan == 1))
        {
            if (IsBaselineAligned(cell))
            {
                baselines[cell.Row] = Math.Max(baselines[cell.Row] ?? 0, baseline);
            }
        }

        foreach (var (cell, (fragment, baseline)) in laidOut.Where(e => e.Key.RowSpan == 1))
        {
            var height = fragment.Size.Height;
            if (IsBaselineAligned(cell))
            {
                height = baselines[cell.Row]!.Value - baseline + height;
            }

            heights[cell.Row] = Math.Max(heights[cell.Row], height);
        }

        // Cells that span rows: what they need beyond their rows is spread over those rows equally.
        foreach (var (cell, (fragment, _)) in laidOut.Where(e => e.Key.RowSpan > 1).OrderBy(e => e.Key.RowSpan))
        {
            var have = Enumerable.Range(cell.Row, cell.RowSpan).Sum(r => heights[r]) + SpacingY * (cell.RowSpan - 1);
            var extra = fragment.Size.Height - have;
            if (extra > 0)
            {
                for (var r = cell.Row; r < cell.Row + cell.RowSpan; r++)
                {
                    heights[r] += extra / cell.RowSpan;
                }
            }
        }

        // The table's height is a minimum (CSS 2.2 §17.5.3): extra height goes to the rows equally.
        var verticalExtras = Edges.Border.Top + Edges.Border.Bottom + Edges.Padding.Top + Edges.Padding.Bottom
            + (rowCount > 0 ? SpacingY * (rowCount + 1) : 0);
        var contentHeight = heights.Sum() + verticalExtras;
        var specifiedHeight = SpecifiedHeight(percentageBaseHeight);
        if (specifiedHeight > contentHeight && rowCount > 0)
        {
            for (var r = 0; r < rowCount; r++)
            {
                heights[r] += (specifiedHeight - contentHeight) / rowCount;
            }
        }

        var tableHeight = Math.Max(contentHeight, specifiedHeight);
        var rowY = new float[rowCount + 1];
        rowY[0] = Edges.Border.Top + Edges.Padding.Top + SpacingY;
        for (var r = 0; r < rowCount; r++)
        {
            rowY[r + 1] = rowY[r] + heights[r] + SpacingY;
        }

        var gridLeft = columnX[0];
        var gridRight = columnX[columnWidths.Length] - SpacingX;
        var children = new List<Fragment>();
        Rect ColumnsRect(int first, int count, int fromRow, int rows) => new(columnX[first], rowY[fromRow],
            columnX[first + count] - SpacingX - columnX[first], rows > 0 ? rowY[fromRow + rows] - SpacingY - rowY[fromRow] : 0);

        // CSS 2.2 §17.5.1 layers: column groups, columns, row groups, rows, cells.
        if (rowCount > 0)
        {
            foreach (var group in _grid.ColumnGroups.Where(g => g.ColumnCount > 0))
            {
                children.Add(Plain(group.Box, ColumnsRect(group.FirstColumn, group.ColumnCount, 0, rowCount)));
            }

            for (var c = 0; c < _grid.Columns.Count; c++)
            {
                if (_grid.Columns[c].Box is { } column && (c == 0 || _grid.Columns[c - 1].Box != column))
                {
                    var span = 1;
                    while (c + span < _grid.Columns.Count && _grid.Columns[c + span].Box == column)
                    {
                        span++;
                    }

                    children.Add(Plain(column, ColumnsRect(c, span, 0, rowCount)));
                }
            }
        }

        foreach (var group in _grid.Groups.Where(g => g.RowCount > 0))
        {
            children.Add(Plain(group.Box, new Rect(gridLeft, rowY[group.FirstRow], gridRight - gridLeft,
                rowY[group.FirstRow + group.RowCount] - SpacingY - rowY[group.FirstRow])));
        }

        for (var r = 0; r < rowCount; r++)
        {
            children.Add(Plain(_grid.Rows[r].Box, new Rect(gridLeft, rowY[r], gridRight - gridLeft, heights[r])));
        }

        foreach (var cell in _grid.Cells)
        {
            var (fragment, baseline) = laidOut[cell];
            var height = rowY[cell.Row + cell.RowSpan] - SpacingY - rowY[cell.Row];
            var shift = cell.Box.Style.VerticalAlign.Kind switch
            {
                VerticalAlignKind.Top => 0,
                VerticalAlignKind.Middle => (height - fragment.Size.Height) / 2,
                VerticalAlignKind.Bottom => height - fragment.Size.Height,
                _ when cell.RowSpan == 1 && baselines[cell.Row] is { } rowBaseline => rowBaseline - baseline,
                _ => 0,
            };
            children.Add(PlaceCell(cell, fragment, new Point(columnX[cell.Column], rowY[cell.Row]), height, Math.Max(0, shift)));
        }

        firstBaseline = rowCount > 0 ? rowY[0] + (baselines[0] ?? heights[0]) : null;
        var style = _table.Style;
        var fragmentStyle = (_collapse ? TableFormattingContext.Undecorated(style) with
        {
            BackgroundColor = style.BackgroundColor, BackgroundLayers = style.BackgroundLayers,
        } : style) with { Position = Position.Static, Opacity = 1 };
        return new BoxFragment(default, new Size(tableWidth, tableHeight), _table, fragmentStyle, Edges.Border, Edges.Padding,
            children, LayoutHelpers.ClipsOverflow(style), _table.Background);
    }

    private float SpecifiedHeight(float? percentageBase)
    {
        var height = _table.Style.Height;
        return height.Kind switch
        {
            LengthKind.Length => height.Value,
            LengthKind.Percentage when percentageBase is { } basis => height.Resolve(basis),
            _ => 0,
        };
    }

    private static bool IsBaselineAligned(GridCell cell) =>
        cell.Box.Style.VerticalAlign.Kind is not (VerticalAlignKind.Top or VerticalAlignKind.Middle or VerticalAlignKind.Bottom);

    // A cell at its column width; in the collapsing model its borders are half the resolved borders, so the contents are
    // laid out at the content width those leave and moved to where those borders put them.
    private (BoxFragment Fragment, float Baseline) LayoutCell(GridCell cell, float width, float tableWidth)
    {
        var style = cell.Box.Style;
        var own = new Edges(style.BorderTopWidth, style.BorderRightWidth, style.BorderBottomWidth, style.BorderLeftWidth);
        var used = _collapse
            ? new Edges(Visible(cell.Top) / 2, Visible(cell.Right) / 2, Visible(cell.Bottom) / 2, Visible(cell.Left) / 2)
            : own;
        var layoutWidth = Math.Max(0, width - used.Left - used.Right + own.Left + own.Right);
        var result = _context.LayoutChild(cell.Box, new ConstraintSpace(layoutWidth, null, tableWidth, null) { IsFixedInlineSize = true });
        var fragment = result.Fragment;
        var height = Math.Max(0, fragment.Size.Height - own.Top - own.Bottom + used.Top + used.Bottom);
        var dx = used.Left - own.Left;
        var dy = used.Top - own.Top;
        var padding = fragment.Padding;
        var baseline = result.FirstBaseline is { } b ? b + dy : height - used.Bottom - padding.Bottom;
        var moved = new BoxFragment(default, new Size(width, height), cell.Box, fragment.Style, used, padding,
            fragment.Children.Select(child => Shift(child, dx, dy)).ToList(), fragment.ClipsOverflow, fragment.Background);
        return (moved, baseline);
    }

    // The cell's final fragment: the row height, its contents moved by the vertical alignment, and the borders it paints.
    private BoxFragment PlaceCell(GridCell cell, BoxFragment fragment, Point position, float height, float shift)
    {
        var style = fragment.Style;
        var border = fragment.Border;
        var size = new Size(fragment.Size.Width, height);
        var background = fragment.Background;
        var dx = 0f;
        var dy = 0f;
        if (_collapse)
        {
            // Inner sides paint half the collapsed border, outer sides the whole one (reaching into the table's border area).
            var lastRow = cell.Row + cell.RowSpan == _grid.Rows.Count;
            var lastColumn = cell.Column + cell.ColumnSpan == _grid.Columns.Count;
            var top = cell.Row == 0 ? border.Top * 2 : border.Top;
            var left = cell.Column == 0 ? border.Left * 2 : border.Left;
            var bottom = lastRow ? border.Bottom * 2 : border.Bottom;
            var right = lastColumn ? border.Right * 2 : border.Right;
            dx = left - border.Left;
            dy = top - border.Top;
            position = new Point(position.X - dx, position.Y - dy);
            size = new Size(size.Width + dx + (right - border.Right), size.Height + dy + (bottom - border.Bottom));
            border = new Edges(top, right, bottom, left);
            style = style with
            {
                BorderTopWidth = top, BorderTopStyle = cell.Top.Style, BorderTopColor = cell.Top.Color,
                BorderRightWidth = right, BorderRightStyle = cell.Right.Style, BorderRightColor = cell.Right.Color,
                BorderBottomWidth = bottom, BorderBottomStyle = cell.Bottom.Style, BorderBottomColor = cell.Bottom.Color,
                BorderLeftWidth = left, BorderLeftStyle = cell.Left.Style, BorderLeftColor = cell.Left.Color,
            };
        }
        else if (style.EmptyCells == EmptyCells.Hide && IsEmpty(cell.Box))
        {
            // CSS 2.2 §17.6.1.1: no borders and no background around an empty cell.
            style = TableFormattingContext.Undecorated(style);
            background = [];
        }

        var children = fragment.Children.Select(child => Shift(child, dx, dy + shift)).ToList();
        return new BoxFragment(position, size, cell.Box, style, border, fragment.Padding, children, fragment.ClipsOverflow, background);
    }

    // No in-flow content: nothing, or only collapsible white space.
    private static bool IsEmpty(Box box) => box.Children.All(child =>
        child is TextBox text && text.Style.WhiteSpaceCollapse == WhiteSpaceCollapse.Collapse && string.IsNullOrWhiteSpace(text.Text));

    private static BoxFragment Plain(Box box, Rect rect) =>
        new(new Point(rect.X, rect.Y), new Size(Math.Max(0, rect.Width), Math.Max(0, rect.Height)), box,
            TableFormattingContext.Undecorated(box.Style) with { BackgroundColor = box.Style.BackgroundColor, BackgroundLayers = box.Style.BackgroundLayers },
            default, default, [], false, box.Background);

    private static Fragment Shift(Fragment fragment, float dx, float dy)
    {
        if (dx == 0 && dy == 0)
        {
            return fragment;
        }

        var offset = new Point(fragment.Offset.X + dx, fragment.Offset.Y + dy);
        return fragment switch
        {
            BoxFragment box => LayoutHelpers.MoveTo(box, offset),
            LineFragment line => new LineFragment(offset, line.Size, line.Children, line.Baseline)
            {
                EndsWithForcedBreak = line.EndsWithForcedBreak,
            },
            TextFragment text => new TextFragment(offset, text.Size, text.Node, text.Style, text.Glyphs, text.Baseline)
            {
                Text = text.Text,
                SourceOffsets = text.SourceOffsets,
            },
            ImageFragment image => new ImageFragment(offset, image.Size, image.Node, image.Style, image.Image, image.ContentRect),
            FrameFragment frame => new FrameFragment(offset, frame.Size, frame.Node, frame.Style, frame.Content),
            MediaFragment media => new MediaFragment(offset, media.Size, media.Node, media.Style, media.Content, media.VideoRect)
            {
                IsVideo = media.IsVideo,
                ShowsVideo = media.ShowsVideo,
                HasControls = media.HasControls,
                TimeLabel = media.TimeLabel,
                TimeLabelAscent = media.TimeLabelAscent,
                NoticeLines = media.NoticeLines,
            },
            _ => throw new InvalidOperationException($"Unknown fragment type {fragment.GetType().Name}."),
        };
    }
}
