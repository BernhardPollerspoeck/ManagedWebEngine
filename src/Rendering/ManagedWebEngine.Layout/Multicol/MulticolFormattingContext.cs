using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Multicol;

/// <summary>
/// Multi-column layout (CSS Multicol 1) of a block container with column-count or column-width: the dispatcher picks it
/// for such a box instead of the block or inline context.
/// </summary>
/// <remarks>
/// Block fragmentation without touching the shared block and inline layout: the contents are laid out once by the box's own
/// context (block or inline) as one column of the column width, then that flow is cut into columns at the break
/// opportunities it offers (CSS Fragmentation 3, 4.1): between block siblings and between line boxes, inside block
/// containers and table row groups only; line boxes, images, table rows, flex, grid and nested multi-column containers are
/// monolithic and move whole. A box cut by a column break becomes one fragment per column, sliced (its top border and padding
/// only in the first, its bottom ones only in the last), so paint, hit testing, selection and getClientRects see every piece.
/// Floats and out-of-flow placeholders go with the column their top falls into. column-span: all splits the contents into
/// segments, each balanced on its own, with the spanner laid out at the full width between them. A nested multi-column
/// container is laid out as its own columns and is monolithic in the outer one.
/// </remarks>
internal sealed class MulticolFormattingContext(FormattingContextSet contexts) : IFormattingContext
{
    private const float Epsilon = 0.01f;

    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var inner = InnerOf(box);
        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var ctx = context;
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, ctx, () => ComputeIntrinsicSizes(box, ctx));
        edges = LayoutHelpers.WithScrollbarGutter(box, edges, context);
        var contentLeft = edges.Border.Left + edges.Padding.Left;
        var contentTop = edges.Border.Top + edges.Padding.Top;
        var extrasX = contentLeft + edges.Border.Right + edges.Padding.Right;
        var extrasY = contentTop + edges.Border.Bottom + edges.Padding.Bottom;
        var contentWidth = Math.Max(0, borderWidth - extrasX);
        var definiteHeight = LayoutHelpers.DefiniteContentBlockSize(box, edges, space);
        var gap = ColumnGap(style, contentWidth);
        var (count, columnWidth) = ResolveColumns(style, contentWidth, gap);

        // The whole contents as one column of the column width; percentages of the children resolve against the column.
        var flowSpace = new ConstraintSpace(columnWidth + extrasX, null, space.PercentageResolutionInlineSize, space.PercentageResolutionBlockSize)
        {
            IsFixedInlineSize = true,
            IsContentBlockSize = true,
        };
        var flow = inner.Layout(box, flowSpace, context);
        var flowHeight = Math.Max(0, flow.Fragment.Size.Height - extrasY);

        var spanners = new HashSet<Box>(box is BlockContainerBox { ChildrenAreInline: true } ? [] : box.Children.Where(IsSpanner));
        var children = new List<Fragment>();
        var rules = new List<Rect>();
        var y = 0f;
        var segmentStart = 0f;
        var rtl = style.Direction == Direction.Rtl;
        foreach (var fragment in flow.Fragment.Children)
        {
            if (fragment is not BoxFragment spanner || !spanners.Contains(spanner.Box))
            {
                continue;
            }

            var spannerEdges = BoxModel.ResolveEdges(spanner.Box.Style, contentWidth);
            var spannerTop = spanner.Offset.Y - contentTop;
            y += LayoutSegment(flow.Fragment.Children, segmentStart, Math.Max(segmentStart, spannerTop - spannerEdges.Margin.Top));
            var laidOut = LayoutSpanner(spanner.Box, spannerEdges, contentWidth, definiteHeight, context);
            children.Add(LayoutHelpers.MoveTo(laidOut,
                new Point(contentLeft + spannerEdges.Margin.Left, contentTop + y + spannerEdges.Margin.Top)));
            y += spannerEdges.Margin.Top + laidOut.Size.Height + spannerEdges.Margin.Bottom;
            segmentStart = Math.Min(flowHeight, spannerTop + spanner.Size.Height + spannerEdges.Margin.Bottom);
        }

        // column-fill: auto fills the columns one after the other up to a given height; balance (and auto without a height)
        // balances them. With spanners every segment balances (CSS Multicol 1, 7.1).
        var fillHeight = spanners.Count == 0 ? definiteHeight : null;
        y += LayoutSegment(flow.Fragment.Children, segmentStart, flowHeight, fillHeight, last: true);

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, y, borderWidth);
        var result = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding, children,
            LayoutHelpers.ClipsOverflow(style), box.Background)
        {
            ColumnRules = rules,
        };
        return new LayoutResult(result) { FirstBaseline = flow.FirstBaseline };

        // Splits the flow between start and end into columns below y and returns the height the columns take.
        // The first segment's first column also takes what lies above the flow (negative margins), the last one's last column
        // what lies below it.
        float LayoutSegment(IReadOnlyList<Fragment> flowChildren, float start, float end, float? fixedHeight = null, bool last = false)
        {
            var breaks = new List<Fragmentation.Break>();
            Fragmentation.CollectBreaks(flowChildren, -contentTop, false, breaks, pages: false);
            breaks.RemoveAll(b => b.Y <= start + Epsilon || b.Y >= end - Epsilon);
            breaks.Sort((a, b) => a.Y.CompareTo(b.Y));

            List<float> starts;
            float height;
            if (fixedHeight is { } given && style.ColumnFill == ColumnFill.Auto)
            {
                starts = Fragmentation.Fill(breaks, start, end, _ => given, out _);
                height = given;
            }
            else
            {
                starts = Balance(breaks, start, end, count, out height);
                if (fixedHeight is { } limit && height > limit + Epsilon)
                {
                    starts = Fragmentation.Fill(breaks, start, end, _ => limit, out _);
                    height = limit;
                }
                else if (fixedHeight is { } definite)
                {
                    height = definite;
                }
            }

            var filled = new List<int>();
            for (var i = 0; i < starts.Count; i++)
            {
                var from = i == 0 && start <= 0 ? float.NegativeInfinity : starts[i];
                var to = i + 1 < starts.Count ? starts[i + 1] : last ? float.PositiveInfinity : end;
                var x = rtl ? contentWidth - columnWidth - i * (columnWidth + gap) : i * (columnWidth + gap);
                var pieces = Slice(flowChildren, -contentTop, from, to, starts[i], spanners);
                if (pieces.Count == 0)
                {
                    continue;
                }

                filled.Add(i);
                foreach (var piece in pieces)
                {
                    children.Add(Move(piece, new Point(piece.Offset.X + x, piece.Offset.Y + contentTop + y)));
                }
            }

            // A rule between two columns that both have content (CSS Multicol 1, 4.2), in the middle of the gap.
            if (style.ColumnRuleWidth > 0)
            {
                for (var k = 1; k < filled.Count; k++)
                {
                    if (filled[k] != filled[k - 1] + 1)
                    {
                        continue;
                    }

                    var i = filled[k];
                    var middle = rtl
                        ? contentWidth - i * (columnWidth + gap) + gap / 2
                        : i * (columnWidth + gap) - gap / 2;
                    rules.Add(new Rect(contentLeft + middle - style.ColumnRuleWidth / 2, contentTop + y, style.ColumnRuleWidth, height));
                }
            }

            return height;
        }
    }

    public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        return InnerOf(box).ComputeIntrinsicSizes(box, context);
    }

    public IntrinsicSizes ComputeContentIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        return InnerOf(box).ComputeContentIntrinsicSizes(box, context);
    }

    /// <summary>
    /// The used column count and width (CSS Multicol 1, 3.4): column-width is the smallest width, column-count the largest
    /// count; the columns fill the content box with their gaps.
    /// </summary>
    internal static (int Count, float Width) ResolveColumns(ComputedStyle style, float availableWidth, float gap)
    {
        int count;
        if (style.ColumnWidth is not { } width)
        {
            count = Math.Max(1, style.ColumnCount ?? 1);
            return (count, Math.Max(0, (availableWidth - (count - 1) * gap) / count));
        }

        var fitting = Math.Max(1, (int)MathF.Floor((availableWidth + gap) / (width + gap)));
        count = style.ColumnCount is { } maximum ? Math.Min(maximum, fitting) : fitting;
        return (count, Math.Max(0, (availableWidth + gap) / count - gap));
    }

    private static float ColumnGap(ComputedStyle style, float contentWidth) =>
        style.ColumnGapIsNormal ? style.FontSize
        : style.ColumnGap.IsPercentage ? style.ColumnGap.Value * contentWidth / 100 : style.ColumnGap.Value;

    private IFormattingContext InnerOf(Box box) =>
        box.ContentFormattingContext == FormattingContextKind.Inline ? contexts.Inline : contexts.Block;

    // column-span: all on an in-flow block-level child (CSS Multicol 1, 6.1).
    private static bool IsSpanner(Box child) =>
        child.Style.ColumnSpanAll && child.Style.Display.Outside == DisplayOutside.Block
        && !BoxTreeBuilder.IsOutOfFlow(child.Style) && !BoxTreeBuilder.IsFloat(child)
        && child is BlockContainerBox or FlexContainerBox or GridContainerBox or TableWrapperBox;

    private static BoxFragment LayoutSpanner(Box spanner, in BoxEdges edges, float contentWidth, float? definiteHeight, ILayoutContext context)
    {
        var available = Math.Max(0, contentWidth - edges.Margin.Left - edges.Margin.Right);
        var fixedWidth = spanner is BlockContainerBox or FlexContainerBox or GridContainerBox;
        var width = available;
        if (fixedWidth)
        {
            var sizing = LayoutHelpers.SizingStyle(spanner, edges, available, context);
            width = BoxModel.ResolveInlineSize(sizing, edges, contentWidth) ?? BoxModel.ClampInlineSize(sizing, edges, available, contentWidth);
        }

        return context.LayoutChild(spanner, new ConstraintSpace(width, null, contentWidth, definiteHeight) { IsFixedInlineSize = fixedWidth }).Fragment;
    }

    // column-fill: balance: the smallest column height with which the contents fit into the column count (binary search, as
    // the number of columns only falls as the height grows); with more forced breaks than columns, the extra columns overflow.
    private static List<float> Balance(List<Fragmentation.Break> breaks, float start, float end, int count, out float height)
    {
        var low = Math.Max(0, (end - start) / count);
        var high = Math.Max(low, end - start);
        var best = Fragmentation.Fill(breaks, start, end, _ => high, out var bestUsed);
        if (best.Count <= count)
        {
            for (var step = 0; step < 24 && high - low > 0.05f; step++)
            {
                var middle = (low + high) / 2;
                var starts = Fragmentation.Fill(breaks, start, end, _ => middle, out var used);
                if (starts.Count <= count)
                {
                    high = middle;
                    best = starts;
                    bestUsed = used;
                }
                else
                {
                    low = middle;
                }
            }
        }

        height = bestUsed;
        return best;
    }

    // The fragments of a column [from, to) of the flow, relative to the column's top (columnTop) and to the flow's left edge.
    // A leaf belongs to the column its top falls into; a fragmentable box that crosses the column's edges is sliced.
    private static List<Fragment> Slice(IReadOnlyList<Fragment> children, float originY, float from, float to, float columnTop,
        HashSet<Box>? skip)
    {
        var result = new List<Fragment>();
        foreach (var fragment in children)
        {
            var top = originY + fragment.Offset.Y;
            var bottom = top + fragment.Size.Height;
            if (fragment is BoxFragment box && skip is not null && skip.Contains(box.Box))
            {
                continue;
            }

            var startsHere = top >= from - Epsilon && top < to - Epsilon;
            if (fragment is BoxFragment container && Fragmentation.IsFragmentable(container) && !BoxTreeBuilder.IsFloat(container.Box)
                && !BoxTreeBuilder.IsOutOfFlow(container.Style) && (top < from - Epsilon || bottom > to + Epsilon))
            {
                if (!(top < to - Epsilon && bottom > from + Epsilon) && !startsHere)
                {
                    continue;
                }

                var pieceTop = Math.Max(top, from);
                var pieceBottom = Math.Min(bottom, to);
                var inner = Slice(container.Children, top, from, to, pieceTop, null);
                var first = top >= from - Epsilon;
                var last = bottom <= to + Epsilon;
                if (inner.Count == 0 && !first)
                {
                    continue;
                }

                result.Add(new BoxFragment(new Point(fragment.Offset.X, pieceTop - columnTop), new Size(container.Size.Width, Math.Max(0, pieceBottom - pieceTop)),
                    container.Box, container.Style,
                    container.Border with { Top = first ? container.Border.Top : 0, Bottom = last ? container.Border.Bottom : 0 },
                    container.Padding with { Top = first ? container.Padding.Top : 0, Bottom = last ? container.Padding.Bottom : 0 },
                    inner, container.ClipsOverflow, container.Background));
                continue;
            }

            if (startsHere)
            {
                result.Add(Move(fragment, new Point(fragment.Offset.X, top - columnTop)));
            }
        }

        return result;
    }

    // The same fragment at another offset; block-level fragments are boxes and line boxes.
    private static Fragment Move(Fragment fragment, Point offset) => fragment switch
    {
        BoxFragment box => LayoutHelpers.MoveTo(box, offset),
        LineFragment line => new LineFragment(offset, line.Size, line.Children, line.Baseline) { EndsWithForcedBreak = line.EndsWithForcedBreak },
        _ => throw new InvalidOperationException($"A {fragment.GetType().Name} is not a block-level fragment."),
    };
}
