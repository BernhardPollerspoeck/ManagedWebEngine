using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

using ManagedWebEngine.Layout.Positioned;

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
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, ctx, () => ComputeIntrinsicSizes(box, ctx));
        edges = LayoutHelpers.WithScrollbarGutter(box, edges, context);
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
        var minHeightIsZero = space.IsContentBlockSize || style.MinHeight.Kind == LengthKind.Auto || (style.MinHeight.Calc is null && style.MinHeight.Value == 0)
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

        // The floats around, in the frame of the content box; a box that establishes a block formatting context starts without.
        var exclusions = establishesBfc ? ExclusionSpace.Empty
            : (space.Exclusions ?? ExclusionSpace.Empty).Translate(-contentLeft, -contentTop);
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

            if (BoxTreeBuilder.IsOutOfFlow(child.Style))
            {
                // Out of flow: only its static position, where the next in-flow box would start (CSS 2.2 §10.6.4).
                children.Add(PositionedLayout.Placeholder(child, new Point(contentLeft, contentTop + y + pending.Value)));
                continue;
            }

            var childEdges = BoxModel.ResolveEdges(child.Style, contentWidth);
            var margin = childEdges.Margin;
            var relative = LayoutHelpers.RelativeOffset(child.Style, contentWidth, definiteHeight);
            if (BoxTreeBuilder.IsFloat(child))
            {
                var floatTop = atTop && collapseTop ? y : y + pending.Value;
                exclusions = FloatPlacement.Place(child, childEdges, floatTop, contentWidth, definiteHeight, exclusions, context,
                    out var floatFragment, out var floatPosition);
                children.Add(LayoutHelpers.MoveTo(floatFragment,
                    new Point(contentLeft + floatPosition.X + relative.X, contentTop + floatPosition.Y + relative.Y)));
                continue;
            }

            // A vertical box in this horizontal flow takes the width of its lines, not the line's width (CSS Writing Modes 4, §7.3).
            var fixedWidth = child is BlockContainerBox or FlexContainerBox or GridContainerBox && !VerticalFlow.IsOrthogonalRoot(child);
            var estimatedY = atTop && collapseTop ? y : y + pending.With(margin.Top).Value;
            var top = estimatedY;
            var cleared = false;
            if (child.Style.Clear != Clear.None && exclusions.ClearanceEdge(child.Style.Clear) is { } edge && edge > estimatedY)
            {
                // Clearance (CSS 2.2 §9.5.2): the border box goes below the floats, the margins above it do not collapse through.
                top = edge;
                cleared = true;
            }

            // A box that establishes a block formatting context does not overlap the floats (§9.5): it is placed beside them,
            // narrower when its width is auto, or moves down below them.
            var avoidsFloats = !exclusions.IsEmpty && child is not BlockContainerBox { EstablishesBfc: false };
            var bandLeft = 0f;
            var bandWidth = contentWidth;
            LayoutResult result;
            float marginLeft;
            while (true)
            {
                if (avoidsFloats)
                {
                    var band = exclusions.Band(top, 0, 0, contentWidth);
                    bandLeft = band.Left;
                    bandWidth = Math.Max(0, band.Right - band.Left);
                }

                float childWidth = bandWidth - margin.Left - margin.Right;
                if (fixedWidth)
                {
                    var childStyle = LayoutHelpers.SizingStyle(child, childEdges, childWidth, context);
                    childWidth = BoxModel.ResolveInlineSize(childStyle, childEdges, contentWidth)
                        ?? BoxModel.ClampInlineSize(childStyle, childEdges, childWidth, contentWidth);
                }

                var preMarginLeft = fixedWidth ? ResolveAutoMarginLeft(childEdges, bandWidth, childWidth) : margin.Left;
                var childSpace = new ConstraintSpace(fixedWidth ? childWidth : Math.Max(0, childWidth), null, contentWidth, definiteHeight)
                {
                    IsFixedInlineSize = fixedWidth,
                    Exclusions = avoidsFloats || exclusions.IsEmpty ? null : exclusions.Translate(-preMarginLeft, -top),
                };
                result = context.LayoutChild(child, childSpace);
                if (childSpace.Exclusions is not null && !cleared
                    && pending.With(margin.Top).With(result.CollapsedMarginBefore).Value is var collapsed
                    && !(atTop && collapseTop) && Math.Abs(y + collapsed - top) > 0.01f)
                {
                    // Margins of the contents collapsed through the child's top: lay it out again at its real position.
                    top = y + collapsed;
                    result = context.LayoutChild(child, childSpace with { Exclusions = exclusions.Translate(-preMarginLeft, -top) });
                }

                marginLeft = bandLeft + ResolveAutoMarginLeft(childEdges, bandWidth, result.Fragment.Size.Width);
                if (!avoidsFloats)
                {
                    break;
                }

                var size = result.Fragment.Size;
                var room = exclusions.Band(top, size.Height, 0, contentWidth);
                if (size.Width + margin.Left + margin.Right <= room.Right - room.Left + 0.01f
                    || exclusions.NextBottomBelow(top) is not { } next)
                {
                    break;
                }

                top = next;
                cleared = true;
            }

            var fragment = result.Fragment;
            float childY;
            if (cleared)
            {
                if (atTop && collapseTop)
                {
                    topEscape = pending;
                }

                atTop = false;
                childY = top;
                y = childY + fragment.Size.Height;
                pending = default(CollapsedMargins).With(margin.Bottom).With(result.CollapsedMarginAfter);
            }
            else if (IsSelfCollapsing(fragment))
            {
                // Top and bottom margins of an empty block collapse together with its contents' margins. Its top border
                // edge (where the floats inside it hang) is placed as if it had a bottom border: its own bottom margin does
                // not count (CSS 2.2 §8.3.1).
                pending = pending.With(margin.Top).With(result.CollapsedMarginBefore);
                childY = atTop && collapseTop ? 0 : y + pending.Value;
                pending = pending.With(margin.Bottom);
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

            if (result.Exclusions is { } after)
            {
                // The floats placed inside the child join this context; the incoming ones are already known.
                foreach (var added in after.Translate(marginLeft, childY).Exclusions.Skip(exclusions.Exclusions.Count))
                {
                    exclusions = exclusions.Add(added);
                }
            }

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

        if (establishesBfc && exclusions.Bottom is { } floatBottom)
        {
            // A block formatting context root grows to contain its floats (CSS 2.2 §10.6.7).
            contentHeight = Math.Max(contentHeight, floatBottom);
        }

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, contentHeight + legendExtra, borderWidth);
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
        // A scroll container's baseline is synthesized; overflow: clip makes none, so its line baselines stay (CSS Overflow 3).
        var hasLineBaseline = style.OverflowX is Overflow.Visible or Overflow.Clip && style.OverflowY is Overflow.Visible or Overflow.Clip;
        return new LayoutResult(boxFragment)
        {
            FirstBaseline = hasLineBaseline ? firstBaseline : null,
            LastBaseline = hasLineBaseline ? lastBaseline : null,
            CollapsedMarginBefore = topEscape,
            CollapsedMarginAfter = bottomEscape,
            Exclusions = establishesBfc || exclusions.IsEmpty ? null : exclusions.Translate(contentLeft, contentTop),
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
        // At max-content the floats of a row sit beside each other and beside what follows them that avoids floats (a new
        // formatting context) or is the anonymous block of inline content (whose lines are beside them, as in one inline
        // formatting context); an element's block that flows around them only overlaps them, and the next floats start below
        // it, as in Chrome (Acid2's eyes, #1483). Clear starts a new row.
        var floatRow = 0f;
        foreach (var child in box.Children)
        {
            if (child is ListMarkerBox || BoxTreeBuilder.IsOutOfFlow(child.Style))
            {
                continue;
            }

            var sizes = context.GetIntrinsicSizes(child);
            var margins = LayoutHelpers.FixedMargin(child.Style.MarginLeft) + LayoutHelpers.FixedMargin(child.Style.MarginRight);
            if (child.Style.Clear != Clear.None)
            {
                floatRow = 0;
            }

            min = Math.Max(min, sizes.MinContent + margins);
            if (BoxTreeBuilder.IsFloat(child))
            {
                floatRow += sizes.MaxContent + margins;
                max = Math.Max(max, floatRow);
                continue;
            }

            if (child is BlockContainerBox { EstablishesBfc: false, Node: not null })
            {
                max = Math.Max(max, sizes.MaxContent + margins);
                floatRow = 0;
                continue;
            }

            max = Math.Max(max, floatRow + sizes.MaxContent + margins);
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
