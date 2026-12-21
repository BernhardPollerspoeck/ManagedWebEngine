using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Positioned;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Grid;

/// <summary>
/// Grid layout (CSS Grid Layout Level 1): places the grid items of a <see cref="GridContainerBox"/> (<see cref="GridPlacement"/>),
/// sizes the columns and then the rows with the track sizing algorithm (§12: fixed, intrinsic and flexible tracks, auto
/// track stretching), distributes free space with justify-content/align-content and aligns every item in its grid area with
/// justify-self/align-self (or justify-items/align-items) and auto margins.
/// </summary>
/// <remarks>
/// Items are laid out through <see cref="ILayoutContext.LayoutChild"/> with a fixed width and, when stretched, a fixed
/// height. Baseline alignment behaves as start. Absolutely positioned children are not grid items: they are laid out at
/// their static position, the start of the content box. The text direction is taken as left to right.
/// A grid container establishes an independent formatting context: no margin collapses through it.
/// </remarks>
public sealed class GridFormattingContext : IFormattingContext
{
    private const float Epsilon = 0.01f;

    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var ctx = context;
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, ctx, () => ComputeIntrinsicSizes(box, ctx));
        var endPadding = new Point(edges.Padding.Right, edges.Padding.Bottom);
        edges = LayoutHelpers.WithScrollbarGutter(box, edges, context);
        var contentLeft = edges.Border.Left + edges.Padding.Left;
        var contentTop = edges.Border.Top + edges.Padding.Top;
        var contentWidth = Math.Max(0, borderWidth - contentLeft - edges.Border.Right - edges.Padding.Right);
        var extrasHeight = contentTop + edges.Border.Bottom + edges.Padding.Bottom;
        var definiteHeight = LayoutHelpers.DefiniteContentBlockSize(box, edges, space);

        var columnGap = Gap(style.ColumnGap, contentWidth);
        var rowGap = Gap(style.RowGap, definiteHeight);
        var items = Items(box);
        var placement = GridPlacement.Place(style, items, contentWidth, RowSpace(style, definiteHeight, extrasHeight, space), columnGap, rowGap);

        // §12.1 step 1: the columns, from the items' width contributions.
        var columns = new Tracks(placement.Tracks[0], placement.Collapsed[0], columnGap, contentWidth);
        var widthContributions = items.Select(child => WidthContribution(child, context)).ToArray();
        columns.Size(placement.Areas[0], widthContributions, contentWidth, Stretches(style.JustifyContent));

        // Step 2: the rows, from the items' heights at the width of their column area.
        var widths = new float[items.Count];
        var results = new LayoutResult?[items.Count];
        var heightContributions = new IntrinsicSizes[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var child = items[i];
            var childEdges = BoxModel.ResolveEdges(child.Style, columns.AreaSize(placement.Areas[0][i]));
            widths[i] = ItemWidth(child, childEdges, columns.AreaSize(placement.Areas[0][i]), style, context);
            var result = context.LayoutChild(child, new ConstraintSpace(widths[i], null, columns.AreaSize(placement.Areas[0][i]), null)
            {
                IsFixedInlineSize = true,
            });
            results[i] = result;
            var outer = result.Fragment.Size.Height + childEdges.Margin.Top + childEdges.Margin.Bottom;
            heightContributions[i] = new IntrinsicSizes(outer, outer);
        }

        var rows = new Tracks(placement.Tracks[1], placement.Collapsed[1], rowGap, definiteHeight);
        rows.Size(placement.Areas[1], heightContributions, definiteHeight, style.AlignContent == AlignContent.Stretch);

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, definiteHeight ?? rows.Total, borderWidth);
        var innerHeight = Math.Max(0, borderHeight - extrasHeight);
        if (definiteHeight is null && Math.Abs(innerHeight - rows.Total) > Epsilon)
        {
            // min-height or max-height changed the container's height: the rows are sized again against it (§12.7.1, §12.8).
            rows.Size(placement.Areas[1], heightContributions, innerHeight, style.AlignContent == AlignContent.Stretch);
        }

        // §10.5: justify-content and align-content place the tracks in the content box.
        columns.Position(contentWidth, Distribution(style.JustifyContent));
        rows.Position(innerHeight, Distribution(style.AlignContent));

        var children = new List<Fragment>();
        float? firstBaseline = null;
        float? lastBaseline = null;
        var firstRow = int.MaxValue;
        var lastRow = -1;
        for (var i = 0; i < items.Count; i++)
        {
            var child = items[i];
            var (columnStart, columnEnd) = placement.Areas[0][i];
            var (rowStart, rowEnd) = placement.Areas[1][i];
            var areaX = columns.Start(columnStart);
            var areaWidth = columns.AreaSize(placement.Areas[0][i]);
            var areaY = rows.Start(rowStart);
            var areaHeight = rows.AreaSize(placement.Areas[1][i]);
            var childStyle = child.Style;
            var childEdges = BoxModel.ResolveEdges(childStyle, areaWidth);
            var margin = childEdges.Margin;

            // §11.3 and §10.4: the height, stretched or the item's own, and the block-axis position.
            var align = AlignOf(childStyle.AlignSelf, style.AlignItems);
            var autoTop = childStyle.MarginTop.Kind == LengthKind.Auto;
            var autoBottom = childStyle.MarginBottom.Kind == LengthKind.Auto;
            var stretch = align == Align.Stretch && childStyle.Height.Kind == LengthKind.Auto && !autoTop && !autoBottom;
            var result = results[i]!;
            var childSpace = new ConstraintSpace(widths[i], areaHeight, areaWidth, areaHeight) { IsFixedInlineSize = true };
            if (stretch)
            {
                var extras = childEdges.Border.Top + childEdges.Border.Bottom + childEdges.Padding.Top + childEdges.Padding.Bottom;
                var height = BoxModel.ResolveBlockSize(childStyle, childEdges,
                    Math.Max(0, areaHeight - margin.Top - margin.Bottom - extras), areaHeight);
                result = context.LayoutChild(child, childSpace with { AvailableBlockSize = height, IsFixedBlockSize = true });
            }
            else if (childStyle.Height.Kind == LengthKind.Percentage || childStyle.MinHeight.Kind == LengthKind.Percentage
                || childStyle.MaxHeight.Kind == LengthKind.Percentage)
            {
                // Percentages of the height resolve against the grid area now that the rows are sized.
                result = context.LayoutChild(child, childSpace with { AvailableBlockSize = null });
            }

            var fragment = result.Fragment;
            var freeY = areaHeight - fragment.Size.Height - margin.Top - margin.Bottom;
            var y = margin.Top + (autoTop && autoBottom ? Math.Max(0, freeY) / 2 : autoTop ? Math.Max(0, freeY)
                : autoBottom ? 0 : align switch
                {
                    Align.Center => freeY / 2,
                    Align.End => freeY,
                    _ => 0,
                });

            var justify = JustifyOf(childStyle.JustifySelf, style.JustifyItems);
            var autoLeft = childStyle.MarginLeft.Kind == LengthKind.Auto;
            var autoRight = childStyle.MarginRight.Kind == LengthKind.Auto;
            var freeX = areaWidth - fragment.Size.Width - margin.Left - margin.Right;
            var x = margin.Left + (autoLeft && autoRight ? Math.Max(0, freeX) / 2 : autoLeft ? Math.Max(0, freeX)
                : autoRight ? 0 : justify switch
                {
                    Align.Center => freeX / 2,
                    Align.End => freeX,
                    _ => 0,
                });

            var relative = LayoutHelpers.RelativeOffset(childStyle, areaWidth, areaHeight);
            var offset = new Point(contentLeft + areaX + x + relative.X, contentTop + areaY + y + relative.Y);
            children.Add(LayoutHelpers.MoveTo(fragment, offset));

            // §10.8 (simplified): the baselines of the first and of the last row's first item; else the parent synthesizes them.
            if (rowStart < firstRow)
            {
                firstRow = rowStart;
                firstBaseline = result.FirstBaseline is { } first ? offset.Y + first : null;
            }

            if (rowEnd - 1 > lastRow)
            {
                lastRow = rowEnd - 1;
                lastBaseline = result.LastBaseline is { } last ? offset.Y + last : null;
            }
        }

        // Absolutely positioned children: their static position is the start of the content box; the positioned layout
        // places them against their containing block.
        foreach (var child in box.Children.Where(IsOutOfFlow))
        {
            children.Add(PositionedLayout.Placeholder(child, new Point(contentLeft, contentTop)));
        }

        var boxFragment = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding,
            LayoutHelpers.InPaintOrder(box, children), LayoutHelpers.ClipsOverflow(style), box.Background)
        {
            // The grid's tracks overflow a scroll container even where no item lies in them (CSS Grid 2 §5.3), with the end
            // padding after them (without the scrollbar gutter).
            ScrollableOverflow = new Rect(contentLeft, contentTop, columns.Total + endPadding.X, rows.Total + endPadding.Y),
        };
        return new LayoutResult(boxFragment) { FirstBaseline = firstBaseline, LastBaseline = lastBaseline };
    }

    /// <summary>§12.1 under a min-content and a max-content constraint: the sums of the sized columns, plus gaps.</summary>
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

    private static (float Min, float Max) ContentSizes(Box box, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var style = box.Style;
        var items = Items(box);
        var gap = LayoutHelpers.FixedLength(style.ColumnGap);

        // auto-fill and auto-fit count against a definite width or max-width, else repeat once.
        var extras = LayoutHelpers.FixedInlineExtras(style);
        float? space = style.Width.Kind == LengthKind.Length ? Math.Max(0, style.Width.Value - (style.BoxSizing == BoxSizing.BorderBox ? extras : 0))
            : style.MaxWidth.Kind == LengthKind.Length ? Math.Max(0, style.MaxWidth.Value - (style.BoxSizing == BoxSizing.BorderBox ? extras : 0))
            : null;
        var placement = GridPlacement.Place(style, items, space, null, gap, 0);
        var contributions = items.Select(child => WidthContribution(child, context)).ToArray();

        var minContent = new Tracks(placement.Tracks[0], placement.Collapsed[0], gap, null);
        minContent.Size(placement.Areas[0], contributions, null, false, maxContent: false);
        var maxContent = new Tracks(placement.Tracks[0], placement.Collapsed[0], gap, null);
        maxContent.Size(placement.Areas[0], contributions, null, false, maxContent: true);
        return (minContent.Total, Math.Max(minContent.Total, maxContent.Total));
    }

    private static List<Box> Items(Box box) =>
        [.. box.Children.Where(c => !IsOutOfFlow(c)).OrderBy(c => c.Style.Order)];

    private static bool IsOutOfFlow(Box child) => child.Style.Position is Position.Absolute or Position.Fixed;

    // The outer min-content and max-content widths of an item: its intrinsic border-box widths plus fixed margins.
    private static IntrinsicSizes WidthContribution(Box child, ILayoutContext context)
    {
        var sizes = context.GetIntrinsicSizes(child);
        var margins = LayoutHelpers.FixedMargin(child.Style.MarginLeft) + LayoutHelpers.FixedMargin(child.Style.MarginRight);
        return new IntrinsicSizes(sizes.MinContent + margins, Math.Max(sizes.MinContent, sizes.MaxContent) + margins);
    }

    // The border-box width of an item in its column area: the specified width, stretched, or fit-content (§11.3).
    private static float ItemWidth(Box child, in BoxEdges edges, float areaWidth, ComputedStyle container, ILayoutContext context)
    {
        var style = child.Style;
        if (BoxModel.ResolveInlineSize(style, edges, areaWidth) is { } specified)
        {
            return specified;
        }

        var available = Math.Max(0, areaWidth - edges.Margin.Left - edges.Margin.Right);
        var stretch = JustifyOf(style.JustifySelf, container.JustifyItems) == Align.Stretch
            && style.MarginLeft.Kind != LengthKind.Auto && style.MarginRight.Kind != LengthKind.Auto && child is not ReplacedBox;
        if (stretch)
        {
            return BoxModel.ClampInlineSize(style, edges, available, areaWidth);
        }

        var sizes = context.GetIntrinsicSizes(child);
        var fit = Math.Min(Math.Max(sizes.MinContent, available), sizes.MaxContent);
        return BoxModel.ClampInlineSize(style, edges, fit, areaWidth);
    }

    // The definite content height that auto-fill rows count against: the height, else the max-height.
    private static float? RowSpace(ComputedStyle style, float? definiteHeight, float extrasHeight, in ConstraintSpace space)
    {
        if (definiteHeight is not null)
        {
            return definiteHeight;
        }

        var max = style.MaxHeight;
        if (space.IsContentBlockSize || max.Kind is not (LengthKind.Length or LengthKind.Percentage)
            || (max.Kind == LengthKind.Percentage && space.PercentageResolutionBlockSize is null))
        {
            return null;
        }

        var value = max.Resolve(space.PercentageResolutionBlockSize ?? 0);
        return Math.Max(0, style.BoxSizing == BoxSizing.BorderBox ? value - extrasHeight : value);
    }

    private static float Gap(LengthPercentage gap, float? basis) =>
        gap.IsPercentage ? basis is { } b ? gap.Resolve(b) : 0 : gap.Value;

    private static bool Stretches(JustifyContent justify) => justify is JustifyContent.Normal or JustifyContent.Stretch;

    private static Distribution Distribution(JustifyContent justify) => justify switch
    {
        JustifyContent.FlexEnd or JustifyContent.End or JustifyContent.Right => Grid.Distribution.End,
        JustifyContent.Center => Grid.Distribution.Center,
        JustifyContent.SpaceBetween => Grid.Distribution.Between,
        JustifyContent.SpaceAround => Grid.Distribution.Around,
        JustifyContent.SpaceEvenly => Grid.Distribution.Evenly,
        _ => Grid.Distribution.Start,
    };

    private static Distribution Distribution(AlignContent align) => align switch
    {
        AlignContent.FlexEnd or AlignContent.End => Grid.Distribution.End,
        AlignContent.Center => Grid.Distribution.Center,
        AlignContent.SpaceBetween => Grid.Distribution.Between,
        AlignContent.SpaceAround => Grid.Distribution.Around,
        AlignContent.SpaceEvenly => Grid.Distribution.Evenly,
        _ => Grid.Distribution.Start,
    };

    private static Align AlignOf(AlignSelf self, AlignItems items) => self switch
    {
        AlignSelf.Auto => items switch
        {
            AlignItems.Stretch => Align.Stretch,
            AlignItems.Center => Align.Center,
            AlignItems.End or AlignItems.FlexEnd or AlignItems.SelfEnd => Align.End,
            _ => Align.Start,
        },
        AlignSelf.Stretch => Align.Stretch,
        AlignSelf.Center => Align.Center,
        AlignSelf.End or AlignSelf.FlexEnd or AlignSelf.SelfEnd => Align.End,
        _ => Align.Start,
    };

    private static Align JustifyOf(JustifySelf self, JustifyItems items) => self switch
    {
        JustifySelf.Auto => items switch
        {
            JustifyItems.Stretch => Align.Stretch,
            JustifyItems.Center => Align.Center,
            JustifyItems.End or JustifyItems.FlexEnd or JustifyItems.SelfEnd or JustifyItems.Right => Align.End,
            _ => Align.Start,
        },
        JustifySelf.Stretch => Align.Stretch,
        JustifySelf.Center => Align.Center,
        JustifySelf.End or JustifySelf.FlexEnd or JustifySelf.SelfEnd or JustifySelf.Right => Align.End,
        _ => Align.Start,
    };

    private enum Align : byte { Stretch, Start, Center, End }
}

internal enum Distribution : byte { Start, End, Center, Between, Around, Evenly }
