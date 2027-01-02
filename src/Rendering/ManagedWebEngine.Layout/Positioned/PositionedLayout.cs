using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Positioned;

/// <summary>
/// Out-of-flow layout of absolutely positioned and fixed boxes (CSS 2.2 §9.6, §10.1, §10.3.7, §10.3.8, §10.6.4, §10.6.5).
/// </summary>
/// <remarks>
/// The flow contexts (block, inline, flex, and table through its cells) do not lay out an out-of-flow child; they leave a
/// <see cref="Placeholder"/> at its static position. After the in-flow layout, when every containing block has its size,
/// <see cref="Place"/> walks the fragment tree, lays out each placeholder's box against its containing block and puts the
/// result in the placeholder's place, so the fragment stays a child of its parent's fragment (tree order for paint and hit
/// testing). The containing block is the padding box of the nearest positioned ancestor fragment (also an inline box), else
/// the initial containing block; for fixed boxes the viewport at scroll position 0 (the paint phase and the hit test add the
/// scroll position, so fixed boxes stay put).
/// </remarks>
internal static class PositionedLayout
{
    /// <summary>The empty fragment a flow context leaves for an out-of-flow box: its offset is the static position (margin edge).</summary>
    public static BoxFragment Placeholder(Box box, Point staticPosition) =>
        new(staticPosition, default, box, box.Style, default, default, [], false, null);

    /// <summary>The tree with every placeholder replaced by its laid-out box; <paramref name="viewport"/> is also the initial containing block.</summary>
    public static BoxFragment Place(BoxFragment root, ILayoutContext context, Size viewport)
    {
        var initial = new Rect(0, 0, viewport.Width, viewport.Height);
        return (BoxFragment)Walk(root, root.Offset, initial, initial, context);
    }

    // The fragment with its descendants placed; position is its border-box origin in document coordinates.
    private static Fragment Walk(Fragment fragment, Point position, Rect containingBlock, Rect viewport, ILayoutContext context)
    {
        IReadOnlyList<Fragment> children;
        switch (fragment)
        {
            case BoxFragment box:
                children = box.Children;
                // A transformed box is the containing block of its absolute and fixed descendants (CSS Transforms 1, §6).
                var transformed = box.Style.HasTransform && box.Box is not InlineBox;
                if (box.Style.Position != Position.Static || transformed)
                {
                    containingBlock = new Rect(position.X + box.Border.Left, position.Y + box.Border.Top,
                        Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right),
                        Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom));
                }

                if (transformed)
                {
                    viewport = containingBlock;
                }

                break;
            case LineFragment line:
                children = line.Children;
                break;
            default:
                return fragment;
        }

        List<Fragment>? placed = null;
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (!child.ContainsOutOfFlow)
            {
                // No placeholder below (#1620): the subtree stays as it is.
                continue;
            }

            var childPosition = new Point(position.X + child.Offset.X, position.Y + child.Offset.Y);
            Fragment result;
            if (child is BoxFragment candidate && IsPlaceholder(candidate))
            {
                var cache = CacheOf(candidate.Box, context);
                if (candidate.Placed is PlacedBox placedBox && cache is not null && ReferenceEquals(placedBox.Cache, cache)
                    && placedBox.Position == childPosition && placedBox.ContainingBlock == containingBlock && placedBox.Viewport == viewport)
                {
                    // The same placeholder of the same box (a parent's result taken from the layout cache) with the same
                    // containing block: the box as placed last time.
                    result = placedBox.Result;
                }
                else
                {
                    var fixedBox = candidate.Style.Position == Position.Fixed;
                    var laidOut = Layout(candidate.Box, fixedBox ? viewport : containingBlock, childPosition, context);
                    var at = laidOut.Offset;
                    var walked = Walk(laidOut, at, containingBlock, viewport, context);
                    result = LayoutHelpers.MoveTo((BoxFragment)walked, new Point(at.X - position.X, at.Y - position.Y));
                    candidate.Placed = CacheOf(candidate.Box, context) is { } made
                        ? new PlacedBox(made, childPosition, containingBlock, viewport, result)
                        : null;
                }
            }
            else
            {
                result = Walk(child, childPosition, containingBlock, viewport, context);
            }

            if (!ReferenceEquals(result, child))
            {
                placed ??= [.. children];
                placed[i] = result;
            }
        }

        if (placed is null)
        {
            return fragment;
        }

        return fragment switch
        {
            BoxFragment box => LayoutHelpers.WithScrollableOverflow(new BoxFragment(box.Offset, box.Size, box.Box, box.Style,
                box.Border, box.Padding, placed, box.ClipsOverflow, box.Background)
            {
                IsScrollContainer = box.IsScrollContainer,
                ColumnRules = box.ColumnRules,
                VerticalScrollbarWidth = box.VerticalScrollbarWidth,
                HorizontalScrollbarHeight = box.HorizontalScrollbarHeight,
                ScrollableOverflow = box.ScrollableOverflow,
            }),
            LineFragment line => new LineFragment(line.Offset, line.Size, placed, line.Baseline) { EndsWithForcedBreak = line.EndsWithForcedBreak },
            _ => fragment,
        };
    }

    // The layout cache of the box (#1479) when it is valid for this layout: its results, and so the box's placement, hold
    // while it is the same cache object.
    private static LayoutCache? CacheOf(Box box, ILayoutContext context) =>
        context is LayoutDispatcher dispatcher && box.LayoutCache is LayoutCache cache
            && cache.Matches(box.Style, dispatcher.Environment, dispatcher.FontGeneration)
            ? cache
            : null;

    /// <summary>An out-of-flow box as placed for a placeholder, and what it was placed for.</summary>
    private sealed record PlacedBox(LayoutCache Cache, Point Position, Rect ContainingBlock, Rect Viewport, Fragment Result);

    private static bool IsPlaceholder(BoxFragment fragment) =>
        BoxTreeBuilder.IsOutOfFlow(fragment.Style) && fragment.Children.Count == 0 && fragment.Size == default
        && fragment.Box.ContentFormattingContext != FormattingContextKind.Internal;

    /// <summary>
    /// Lays out an out-of-flow box against its containing block (padding box, document coordinates); the static position is
    /// the top left margin edge the box would have in flow. Returns the fragment with its offset in document coordinates.
    /// </summary>
    internal static BoxFragment Layout(Box box, Rect containingBlock, Point staticPosition, ILayoutContext context)
    {
        var style = box.Style;
        var cbWidth = containingBlock.Width;
        var cbHeight = containingBlock.Height;
        var edges = BoxModel.ResolveEdges(style, cbWidth);
        var staticLeft = staticPosition.X - containingBlock.X;
        var staticTop = staticPosition.Y - containingBlock.Y;

        // A replaced element has its width and height from its natural size first (§10.3.8, §10.6.5).
        float? replacedHeight = null;
        float? width;
        if (box is ReplacedBox)
        {
            var natural = context.LayoutChild(box, new ConstraintSpace(cbWidth, null, cbWidth, cbHeight)).Fragment;
            width = natural.Size.Width;
            replacedHeight = natural.Size.Height;
        }
        else
        {
            width = BoxModel.ResolveInlineSize(style, edges, cbWidth);
            if (width is null && style.Width.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent)
            {
                // An intrinsic width (width: fit-content of dialog and [popover], #1236): shrink-to-fit into the space
                // between the offsets, so that auto margins can centre the box.
                var sizes = context.GetIntrinsicSizes(box);
                var available = cbWidth - (Offset(style.Left, cbWidth) ?? staticLeft) - (Offset(style.Right, cbWidth) ?? 0)
                    - edges.Margin.Left - edges.Margin.Right;
                width = style.Width.Kind switch
                {
                    LengthKind.MinContent => sizes.MinContent,
                    LengthKind.MaxContent => sizes.MaxContent,
                    _ => Math.Min(Math.Max(sizes.MinContent, available), sizes.MaxContent),
                };
            }
        }

        var horizontal = SolveHorizontal(box, edges, cbWidth, staticLeft, width, context);
        var clamped = BoxModel.ClampInlineSize(style, edges, horizontal.Size, cbWidth);
        if (box is not ReplacedBox && Math.Abs(clamped - horizontal.Size) > 0.001f)
        {
            // min-width/max-width: the rules again with the clamped width as the specified width.
            horizontal = SolveHorizontal(box, edges, cbWidth, staticLeft, clamped, context);
        }

        var extrasHeight = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        var top = Offset(style.Top, cbHeight);
        var bottom = Offset(style.Bottom, cbHeight);
        float? height = replacedHeight;
        if (height is null && style.Height.Kind is LengthKind.Length or LengthKind.Percentage)
        {
            height = BoxModel.ResolveBlockSize(style, edges, 0, cbHeight);
        }
        else if (height is null && top is not null && bottom is not null && style.Height.Kind == LengthKind.Auto)
        {
            // §10.6.4 rule 5: auto height between two set offsets fills the rest, then min-height and max-height apply.
            var stretched = cbHeight - top.Value - bottom.Value - edges.Margin.Top - edges.Margin.Bottom;
            height = BoxModel.ResolveBlockSize(style with { Height = default }, edges, Math.Max(0, stretched - extrasHeight), cbHeight);
        }

        var space = new ConstraintSpace(horizontal.Size, height, cbWidth, cbHeight)
        {
            IsFixedInlineSize = true,
            IsFixedBlockSize = height is not null,
        };
        var fragment = context.LayoutChild(box, space).Fragment;
        var vertical = SolveVertical(edges, cbHeight, staticTop, top, bottom, fragment.Size.Height);
        return LayoutHelpers.MoveTo(fragment, new Point(containingBlock.X + horizontal.Start + horizontal.MarginStart,
            containingBlock.Y + vertical.Start + vertical.MarginStart));
    }

    /// <summary>The used offset from the containing block's start edge, the used start margin and the border-box size on one axis.</summary>
    private readonly record struct Axis(float Start, float MarginStart, float Size);

    // §10.3.7 (ltr): left + margin-left + width + margin-right + right = containing block width (width here is the border box).
    private static Axis SolveHorizontal(Box box, in BoxEdges edges, float cbWidth, float staticLeft, float? width, ILayoutContext context)
    {
        var style = box.Style;
        var left = Offset(style.Left, cbWidth);
        var right = Offset(style.Right, cbWidth);
        var marginLeft = edges.Margin.Left;
        var marginRight = edges.Margin.Right;
        var autoLeft = (edges.AutoMargins & AutoMargins.Left) != 0;
        var autoRight = (edges.AutoMargins & AutoMargins.Right) != 0;

        if (left is { } l && right is { } r && width is { } w)
        {
            var free = cbWidth - l - r - w - marginLeft - marginRight;
            if (autoLeft && autoRight)
            {
                // Centred; with negative free space margin-left is 0 and margin-right takes the rest.
                return new Axis(l, free >= 0 ? free / 2 : 0, w);
            }

            if (autoLeft)
            {
                return new Axis(l, free, w);
            }

            // margin-right auto takes the rest; over-constrained ignores right.
            return new Axis(l, marginLeft, w);
        }

        float ShrinkToFit(float available)
        {
            var sizes = context.GetIntrinsicSizes(box);
            return Math.Min(Math.Max(sizes.MinContent, available), sizes.MaxContent);
        }

        if (left is null && right is null && width is null)
        {
            var used = ShrinkToFit(cbWidth - staticLeft - marginLeft - marginRight);
            return new Axis(staticLeft, marginLeft, used);
        }

        if (left is null && right is null)
        {
            return new Axis(staticLeft, marginLeft, width!.Value);
        }

        if (left is null && width is null)
        {
            var used = ShrinkToFit(cbWidth - right!.Value - marginLeft - marginRight);
            return new Axis(cbWidth - right.Value - marginRight - used - marginLeft, marginLeft, used);
        }

        if (width is null && right is null)
        {
            return new Axis(left!.Value, marginLeft, ShrinkToFit(cbWidth - left.Value - marginLeft - marginRight));
        }

        if (left is null)
        {
            return new Axis(cbWidth - right!.Value - marginRight - width!.Value - marginLeft, marginLeft, width.Value);
        }

        if (width is null)
        {
            return new Axis(left.Value, marginLeft, Math.Max(0, cbWidth - left.Value - right!.Value - marginLeft - marginRight));
        }

        return new Axis(left.Value, marginLeft, width.Value);
    }

    // §10.6.4: top + margin-top + height + margin-bottom + bottom = containing block height; the height is already known.
    private static Axis SolveVertical(in BoxEdges edges, float cbHeight, float staticTop, float? top, float? bottom, float height)
    {
        var marginTop = edges.Margin.Top;
        var marginBottom = edges.Margin.Bottom;
        var autoTop = (edges.AutoMargins & AutoMargins.Top) != 0;
        var autoBottom = (edges.AutoMargins & AutoMargins.Bottom) != 0;
        if (top is { } t && bottom is { } b)
        {
            var free = cbHeight - t - b - height - marginTop - marginBottom;
            if (autoTop && autoBottom)
            {
                return new Axis(t, free / 2, height);
            }

            return autoTop ? new Axis(t, free, height) : new Axis(t, marginTop, height);
        }

        if (top is { } onlyTop)
        {
            return new Axis(onlyTop, marginTop, height);
        }

        if (bottom is { } onlyBottom)
        {
            return new Axis(cbHeight - onlyBottom - marginBottom - height - marginTop, marginTop, height);
        }

        return new Axis(staticTop, marginTop, height);
    }

    private static float? Offset(LengthPercentageAuto value, float basis) =>
        value.Kind is LengthKind.Length or LengthKind.Percentage ? value.Resolve(basis) : null;
}
