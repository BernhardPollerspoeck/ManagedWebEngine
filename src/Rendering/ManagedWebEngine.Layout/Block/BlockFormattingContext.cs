using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Block;

/// <summary>
/// Block flow (CSS 2.2 §9.4.1, §10.3.3, §10.6.3): lays out the block-level children of a block container one below the
/// other, with widths, auto margins, margin collapsing (siblings, parent and first/last child, empty blocks),
/// heights, overflow clipping, relative offsets and the placement of an outside list marker.
/// </summary>
/// <remarks>
/// <see cref="LayoutResult.CollapsedMarginBefore"/>/<see cref="LayoutResult.CollapsedMarginAfter"/> carry the margins of the
/// contents that collapse through the box's top/bottom edge, without the box's own margins, which the parent resolves.
/// A box whose contents collapse through both edges (an empty block) reports the same set in both.
/// </remarks>
public sealed class BlockFormattingContext : IFormattingContext
{
    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var ctx = context;
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, () => ComputeIntrinsicSizes(box, ctx));
        var contentLeft = edges.Border.Left + edges.Padding.Left;
        var contentTop = edges.Border.Top + edges.Padding.Top;
        var contentWidth = Math.Max(0, borderWidth - contentLeft - edges.Border.Right - edges.Padding.Right);
        var definiteHeight = LayoutHelpers.DefiniteContentBlockSize(box, edges, space);

        var establishesBfc = box is not BlockContainerBox { EstablishesBfc: false };
        var collapseTop = !establishesBfc && edges.Border.Top == 0 && edges.Padding.Top == 0;
        // CSS 2.2 §8.3.1: the last child's bottom margin collapses through only with an auto height and a zero min-height.
        // A percentage against an indefinite containing block height behaves as auto (and as zero for min-height).
        var indefiniteBase = space.PercentageResolutionBlockSize is null;
        var heightIsAuto = space.IsContentBlockSize || style.Height.Kind == LengthKind.Auto || (style.Height.Kind == LengthKind.Percentage && indefiniteBase);
        var minHeightIsZero = space.IsContentBlockSize || style.MinHeight.Kind == LengthKind.Auto || style.MinHeight.Value == 0
            || (style.MinHeight.Kind == LengthKind.Percentage && indefiniteBase);
        var collapseBottom = !establishesBfc && edges.Border.Bottom == 0 && edges.Padding.Bottom == 0
            && heightIsAuto && minHeightIsZero && !space.IsFixedBlockSize;

        var children = new List<Fragment>();
        ListMarkerBox? marker = null;
        var y = 0f;
        var pending = default(CollapsedMargins);
        var atTop = true;
        var topEscape = default(CollapsedMargins);
        float? firstBaseline = null;
        float? lastBaseline = null;
        var legend = RenderedLegend(box);
        var legendExtra = 0f;
        if (legend is not null)
        {
            var legendFragment = LayoutLegend(legend, contentWidth, definiteHeight, contentLeft, edges.Border.Top, context);
            children.Add(legendFragment);
            // A legend taller than the top border pushes the contents down by the difference.
            legendExtra = Math.Max(0, legendFragment.Size.Height - edges.Border.Top);
            contentTop += legendExtra;
        }

        foreach (var child in box.Children)
        {
            if (child is ListMarkerBox listMarker)
            {
                marker = listMarker;
                continue;
            }

            if (child == legend)
            {
                continue;
            }

            var childEdges = BoxModel.ResolveEdges(child.Style, contentWidth);
            var fixedWidth = child is BlockContainerBox or FlexContainerBox;
            var margin = childEdges.Margin;
            float childWidth = contentWidth - margin.Left - margin.Right;
            if (fixedWidth)
            {
                childWidth = BoxModel.ResolveInlineSize(child.Style, childEdges, contentWidth)
                    ?? BoxModel.ClampInlineSize(child.Style, childEdges, childWidth, contentWidth);
            }

            var childSpace = new ConstraintSpace(fixedWidth ? childWidth : Math.Max(0, childWidth), null, contentWidth, definiteHeight)
            {
                IsFixedInlineSize = fixedWidth,
            };
            var result = context.LayoutChild(child, childSpace);
            var fragment = result.Fragment;
            var marginLeft = ResolveAutoMarginLeft(childEdges, contentWidth, fragment.Size.Width);

            float childY;
            if (IsSelfCollapsing(fragment))
            {
                // Top and bottom margins of an empty block collapse together with its contents' margins.
                pending = pending.With(margin.Top).With(result.CollapsedMarginBefore).With(margin.Bottom);
                childY = atTop && collapseTop ? 0 : y + pending.Value;
            }
            else
            {
                pending = pending.With(margin.Top).With(result.CollapsedMarginBefore);
                if (atTop && collapseTop)
                {
                    topEscape = pending;
                    childY = y;
                }
                else
                {
                    childY = y + pending.Value;
                }

                atTop = false;
                y = childY + fragment.Size.Height;
                pending = default(CollapsedMargins).With(margin.Bottom).With(result.CollapsedMarginAfter);
            }

            var relative = LayoutHelpers.RelativeOffset(child.Style, contentWidth, definiteHeight);
            var offset = new Point(contentLeft + marginLeft + relative.X, contentTop + childY + relative.Y);
            children.Add(LayoutHelpers.MoveTo(fragment, offset));
            if (result.FirstBaseline is { } first)
            {
                firstBaseline ??= offset.Y + first;
            }

            if (result.LastBaseline is { } last)
            {
                lastBaseline = offset.Y + last;
            }
        }

        float contentHeight;
        var bottomEscape = default(CollapsedMargins);
        if (atTop && collapseTop)
        {
            // Nothing but empty blocks: their margins pass through the top, and through the bottom if this box is empty too.
            topEscape = pending;
            bottomEscape = collapseBottom ? pending : default;
            contentHeight = 0;
        }
        else if (collapseBottom)
        {
            bottomEscape = pending;
            contentHeight = y;
        }
        else
        {
            contentHeight = Math.Max(0, y + pending.Value);
        }

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, contentHeight + legendExtra);
        if (marker is not null)
        {
            var markerResult = context.LayoutChild(marker, new ConstraintSpace(contentWidth, null, contentWidth, definiteHeight));
            var markerBaseline = markerResult.FirstBaseline ?? 0;
            var markerY = (firstBaseline ?? contentTop + markerBaseline) - markerBaseline;
            children.Insert(0, LayoutHelpers.MoveTo(markerResult.Fragment,
                new Point(contentLeft - markerResult.Fragment.Size.Width, markerY)));
        }

        var boxFragment = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding,
            children, LayoutHelpers.ClipsOverflow(style), box.Background);
        var hasLineBaseline = !LayoutHelpers.ClipsOverflow(style);
        return new LayoutResult(boxFragment)
        {
            FirstBaseline = hasLineBaseline ? firstBaseline : null,
            LastBaseline = hasLineBaseline ? lastBaseline : null,
            CollapsedMarginBefore = topEscape,
            CollapsedMarginAfter = bottomEscape,
        };
    }

    public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        var (min, max) = ContentSizes(box, context);
        return LayoutHelpers.ApplyOwnWidth(box.Style, min, max);
    }

    public IntrinsicSizes ComputeContentIntrinsicSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        var (min, max) = ContentSizes(box, context);
        return LayoutHelpers.ApplyExtras(box.Style, min, max);
    }

    // The min-content and max-content widths of the block-level children's margin boxes.
    private static (float Min, float Max) ContentSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var min = 0f;
        var max = 0f;
        foreach (var child in box.Children)
        {
            if (child is ListMarkerBox)
            {
                continue;
            }

            var sizes = context.GetIntrinsicSizes(child);
            var margins = LayoutHelpers.FixedMargin(child.Style.MarginLeft) + LayoutHelpers.FixedMargin(child.Style.MarginRight);
            min = Math.Max(min, sizes.MinContent + margins);
            max = Math.Max(max, sizes.MaxContent + margins);
        }

        return (min, max);
    }

    // CSS 2.2 §10.3.3: auto margins share the free space; both auto centres; over-constrained (ltr) ignores margin-right.
    private static float ResolveAutoMarginLeft(in BoxEdges edges, float containingWidth, float borderWidth)
    {
        var margin = edges.Margin;
        var free = containingWidth - borderWidth - margin.Left - margin.Right;
        var autoLeft = (edges.AutoMargins & AutoMargins.Left) != 0;
        var autoRight = (edges.AutoMargins & AutoMargins.Right) != 0;
        if (autoLeft && autoRight)
        {
            return Math.Max(0, free / 2);
        }

        return autoLeft ? Math.Max(0, free) + margin.Left : margin.Left;
    }

    // The rendered legend of a fieldset (HTML 15.3.13): its first legend child that is a block container.
    private static BlockContainerBox? RenderedLegend(Box box)
    {
        if (box.Node is not Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Fieldset })
        {
            return null;
        }

        return box.Children.OfType<BlockContainerBox>().FirstOrDefault(c => c.Node is Dom.Element { IsHtml: true, LocalName: Dom.HtmlNames.Legend });
    }

    // The rendered legend sits in the gap of the fieldset's top border, shrink-to-fit, at the start of the content box,
    // vertically centred on the top border (its top at the border box top when it is taller than the border).
    private static BoxFragment LayoutLegend(BlockContainerBox legend, float contentWidth, float? definiteHeight, float contentLeft,
        float borderTop, ILayoutContext context)
    {
        var legendEdges = BoxModel.ResolveEdges(legend.Style, contentWidth);
        var available = Math.Max(0, contentWidth - legendEdges.Margin.Left - legendEdges.Margin.Right);
        var fragment = context.LayoutChild(legend, new ConstraintSpace(available, null, contentWidth, definiteHeight)).Fragment;
        var y = Math.Max(0, (borderTop - fragment.Size.Height) / 2);
        return LayoutHelpers.MoveTo(fragment, new Point(contentLeft + legendEdges.Margin.Left, y));
    }

    // An empty block: no height, no borders or padding above or below, no line boxes.
    private static bool IsSelfCollapsing(BoxFragment fragment) =>
        fragment.Size.Height == 0 && fragment.Border.Top == 0 && fragment.Border.Bottom == 0
        && fragment.Padding.Top == 0 && fragment.Padding.Bottom == 0
        && fragment.Box is BlockContainerBox { EstablishesBfc: false }
        && !fragment.Children.Any(c => c is LineFragment);
}
