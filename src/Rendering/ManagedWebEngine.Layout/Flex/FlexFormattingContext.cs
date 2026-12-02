using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

using ManagedWebEngine.Layout.Positioned;

namespace ManagedWebEngine.Layout.Flex;

/// <summary>
/// Flex layout (CSS Flexible Box Layout Level 1, §9): lays out the flex items of a <see cref="FlexContainerBox"/> in one or
/// more flex lines along the main axis (flex-direction, flex-wrap, order, gaps), resolves their flexible lengths
/// (flex-grow, flex-shrink, flex-basis with min/max constraints and the automatic minimum size), and aligns them
/// (justify-content, auto margins, align-items/align-self, align-content).
/// </summary>
/// <remarks>
/// Items are laid out through <see cref="ILayoutContext.LayoutChild"/> with a fixed main size and, when stretched, a fixed
/// cross size. The text direction is taken as left to right; writing modes are out of scope.
/// A flex container establishes an independent formatting context: no margin collapses through it.
/// </remarks>
public sealed class FlexFormattingContext : IFormattingContext
{
    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(context);
        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var ctx = context;
        var borderWidth = LayoutHelpers.ResolveOwnInlineSize(box, edges, space, ctx, () => ComputeIntrinsicSizes(box, ctx));
        var contentLeft = edges.Border.Left + edges.Padding.Left;
        var contentTop = edges.Border.Top + edges.Padding.Top;
        var contentWidth = Math.Max(0, borderWidth - contentLeft - edges.Border.Right - edges.Padding.Right);
        var extrasHeight = contentTop + edges.Border.Bottom + edges.Padding.Bottom;
        var definiteHeight = LayoutHelpers.DefiniteContentBlockSize(box, edges, space);

        var isRow = style.FlexDirection is FlexDirection.Row or FlexDirection.RowReverse;
        var reverse = style.FlexDirection is FlexDirection.RowReverse or FlexDirection.ColumnReverse;
        var multiLine = style.FlexWrap != FlexWrap.NoWrap;
        var wrapReverse = style.FlexWrap == FlexWrap.WrapReverse;
        var columnGap = Resolve(style.ColumnGap, contentWidth);
        var rowGap = style.RowGap.IsPercentage ? definiteHeight is { } h ? style.RowGap.Value / 100f * h : 0 : style.RowGap.Value;
        var mainGap = isRow ? columnGap : rowGap;
        var crossGap = isRow ? rowGap : columnGap;
        var crossBasis = isRow ? definiteHeight : contentWidth;

        var items = new List<Item>();
        var outOfFlow = new List<Box>();
        foreach (var child in box.Children.OrderBy(c => c.Style.Order))
        {
            if (BoxTreeBuilder.IsOutOfFlow(child.Style))
            {
                // CSS Flexbox 1 §4.1: not a flex item; its static position is the content box's start corner.
                outOfFlow.Add(child);
                continue;
            }

            if (child.Style.Visibility == Visibility.Collapse)
            {
                continue;
            }

            items.Add(new Item(child, BoxModel.ResolveEdges(child.Style, contentWidth), isRow, reverse, wrapReverse, style.AlignItems));
        }

        // §9.2 and §9.3: flex base size, hypothetical main size and the automatic minimum size of every item.
        foreach (var item in items)
        {
            if (!isRow)
            {
                item.CrossSize = ColumnItemWidth(item, contentWidth, stretchToLine: !multiLine, context);
            }

            Measure(item, isRow, contentWidth, definiteHeight, context);
        }

        // §9.3: collect the items into flex lines.
        float lineLimit;
        if (isRow)
        {
            lineLimit = contentWidth;
        }
        else
        {
            var maxHeight = space.IsContentBlockSize ? float.PositiveInfinity
                : MaxSize(style.MaxHeight, style.BoxSizing, extrasHeight, space.PercentageResolutionBlockSize);
            lineLimit = definiteHeight ?? (float.IsPositiveInfinity(maxHeight) ? float.PositiveInfinity : Math.Max(0, maxHeight - extrasHeight));
        }

        var lines = new List<Line>();
        var current = new Line();
        var used = 0f;
        foreach (var item in items)
        {
            var outer = item.Hypothetical + item.MainMargins;
            if (multiLine && current.Items.Count > 0 && used + mainGap + outer > lineLimit + Epsilon)
            {
                lines.Add(current);
                current = new Line();
                used = 0;
            }

            used += (current.Items.Count > 0 ? mainGap : 0) + outer;
            current.Items.Add(item);
        }

        lines.Add(current);

        // The inner main size: the content width for rows; for columns the definite height, else the longest line.
        float innerMain;
        var borderHeight = 0f;
        if (isRow)
        {
            innerMain = contentWidth;
        }
        else
        {
            var longest = lines.Max(l => l.Items.Sum(i => i.Hypothetical + i.MainMargins) + mainGap * Math.Max(0, l.Items.Count - 1));
            borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, definiteHeight ?? longest, borderWidth);
            innerMain = Math.Max(0, borderHeight - extrasHeight);
        }

        // §9.7: resolve the flexible lengths per line.
        foreach (var line in lines)
        {
            ResolveFlexibleLengths(line.Items, innerMain - mainGap * Math.Max(0, line.Items.Count - 1));
        }

        // §9.4: the hypothetical cross size of every item, laid out with its used main size.
        foreach (var item in items)
        {
            if (isRow)
            {
                item.Result = context.LayoutChild(item.Box, new ConstraintSpace(item.Target, null, contentWidth, definiteHeight)
                {
                    IsFixedInlineSize = true,
                });
                item.CrossSize = item.Result.Fragment.Size.Height;
                item.Baseline = item.Result.FirstBaseline ?? item.CrossSize;
            }
            else
            {
                item.Result = LayoutColumnItem(item, item.CrossSize, contentWidth, definiteHeight, context);
            }
        }

        // §9.4: the cross size of every line; a single line with a definite cross size takes the container's.
        foreach (var line in lines)
        {
            var ascent = 0f;
            var descent = 0f;
            var largest = 0f;
            foreach (var item in line.Items)
            {
                var outer = item.CrossSize + item.CrossMargins;
                if (isRow && item.Align == Align.Baseline && !item.AutoCrossStart && !item.AutoCrossEnd)
                {
                    var baseline = item.BaselineFromCrossStart;
                    ascent = Math.Max(ascent, item.MarginCrossStart + baseline);
                    descent = Math.Max(descent, outer - item.MarginCrossStart - baseline);
                }
                else
                {
                    largest = Math.Max(largest, outer);
                }
            }

            line.Ascent = ascent;
            line.CrossSize = Math.Max(largest, ascent + descent);
        }

        if (!multiLine && crossBasis is { } definiteCross)
        {
            lines[0].CrossSize = definiteCross;
        }

        // The container's inner cross size.
        var linesCross = lines.Sum(l => l.CrossSize) + crossGap * (lines.Count - 1);
        float innerCross;
        if (isRow)
        {
            borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, linesCross, borderWidth);
            innerCross = Math.Max(0, borderHeight - extrasHeight);
            if (!multiLine)
            {
                lines[0].CrossSize = innerCross;
            }
        }
        else
        {
            innerCross = contentWidth;
        }

        // §9.4 step 15 and §9.6: align-content distributes the free cross space between multiple lines.
        var lineStart = 0f;
        var lineBetween = crossGap;
        if (multiLine)
        {
            var free = innerCross - linesCross;
            var alignContent = style.AlignContent switch
            {
                AlignContent.Start => wrapReverse ? AlignContent.FlexEnd : AlignContent.FlexStart,
                AlignContent.End => wrapReverse ? AlignContent.FlexStart : AlignContent.FlexEnd,
                var value => value,
            };
            if (alignContent == AlignContent.Stretch && free > 0)
            {
                foreach (var line in lines)
                {
                    line.CrossSize += free / lines.Count;
                }
            }

            (lineStart, var extra) = Distribute(alignContent switch
            {
                AlignContent.FlexEnd => Distribution.End,
                AlignContent.Center => Distribution.Center,
                AlignContent.SpaceBetween => Distribution.Between,
                AlignContent.SpaceAround => Distribution.Around,
                AlignContent.SpaceEvenly => Distribution.Evenly,
                _ => Distribution.Start,
            }, free, lines.Count);
            lineBetween += extra;
        }

        // §9.4 step 11: stretched items get the line's cross size and are laid out again.
        foreach (var line in lines)
        {
            foreach (var item in line.Items)
            {
                if (item.Align != Align.Stretch || item.AutoCrossStart || item.AutoCrossEnd || CrossSizeIsSpecified(item, isRow, definiteHeight))
                {
                    continue;
                }

                var stretched = ClampCross(item, isRow, line.CrossSize - item.CrossMargins, contentWidth, definiteHeight);
                if (isRow)
                {
                    item.Result = context.LayoutChild(item.Box, new ConstraintSpace(item.Target, stretched, contentWidth, definiteHeight)
                    {
                        IsFixedInlineSize = true,
                        IsFixedBlockSize = true,
                    });
                    item.CrossSize = stretched;
                    item.Baseline = item.Result.FirstBaseline ?? stretched;
                }
                else if (Math.Abs(stretched - item.CrossSize) > Epsilon)
                {
                    item.CrossSize = stretched;
                    item.Result = LayoutColumnItem(item, stretched, contentWidth, definiteHeight, context);
                }
            }
        }

        // §9.5 and §9.6: main axis (auto margins, justify-content) and cross axis (auto margins, align-self) alignment.
        var justify = style.JustifyContent switch
        {
            JustifyContent.Start or JustifyContent.Left => reverse ? JustifyContent.FlexEnd : JustifyContent.FlexStart,
            JustifyContent.End or JustifyContent.Right => reverse ? JustifyContent.FlexStart : JustifyContent.FlexEnd,
            var value => value,
        };
        var children = new List<Fragment>();
        float? firstBaseline = null;
        float? lastBaseline = null;
        var crossPosition = lineStart;
        for (var l = 0; l < lines.Count; l++)
        {
            var line = lines[l];
            PlaceMain(line.Items, innerMain, mainGap, justify);
            float? lineFirst = null;
            float? lineLast = null;
            float? firstItem = null;
            float? lastItem = null;
            foreach (var item in line.Items)
            {
                var main = reverse ? innerMain - item.MainPosition - item.Target : item.MainPosition;
                var cross = crossPosition + CrossOffset(item, line);
                if (wrapReverse)
                {
                    cross = innerCross - cross - item.CrossSize;
                }

                var x = isRow ? main : cross;
                var y = isRow ? cross : main;
                var relative = LayoutHelpers.RelativeOffset(item.Box.Style, contentWidth, definiteHeight);
                var offset = new Point(contentLeft + x + relative.X, contentTop + y + relative.Y);
                var result = item.Result!;
                children.Add(LayoutHelpers.MoveTo(result.Fragment, offset));

                // §8.5: the baseline of a baseline-aligned item, else of the first (last) item; without one the border-box bottom.
                var first = offset.Y + (result.FirstBaseline ?? result.Fragment.Size.Height);
                var last = offset.Y + (result.LastBaseline ?? result.Fragment.Size.Height);
                if (isRow && item.Align == Align.Baseline)
                {
                    lineFirst ??= first;
                    lineLast = last;
                }

                firstItem ??= first;
                lastItem = last;
            }

            if (l == 0)
            {
                firstBaseline = lineFirst ?? firstItem;
            }

            if (l == lines.Count - 1)
            {
                lastBaseline = lineLast ?? lastItem;
            }

            crossPosition += line.CrossSize + lineBetween;
        }

        foreach (var child in outOfFlow)
        {
            children.Add(PositionedLayout.Placeholder(child, new Point(contentLeft, contentTop)));
        }

        var fragment = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding,
            children, LayoutHelpers.ClipsOverflow(style), box.Background);
        return new LayoutResult(fragment) { FirstBaseline = firstBaseline, LastBaseline = lastBaseline };
    }

    /// <summary>
    /// §9.9: a single-line row container's min-content size is the sum of its items' min-content contributions, a multi-line
    /// one's the largest; the max-content size is their sum. A column container takes the largest contributions.
    /// </summary>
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
        var isRow = style.FlexDirection is FlexDirection.Row or FlexDirection.RowReverse;
        var gap = LayoutHelpers.FixedLength(style.ColumnGap);
        var min = 0f;
        var max = 0f;
        var count = 0;
        foreach (var child in box.Children)
        {
            if (child.Style.Visibility == Visibility.Collapse || BoxTreeBuilder.IsOutOfFlow(child.Style))
            {
                continue;
            }

            var sizes = context.GetIntrinsicSizes(child);
            var margins = LayoutHelpers.FixedMargin(child.Style.MarginLeft) + LayoutHelpers.FixedMargin(child.Style.MarginRight);
            var itemMin = sizes.MinContent + margins;
            var itemMax = Math.Max(sizes.MinContent, sizes.MaxContent) + margins;
            if (isRow)
            {
                var between = count > 0 ? gap : 0;
                min = style.FlexWrap == FlexWrap.NoWrap ? min + between + itemMin : Math.Max(min, itemMin);
                max += between + itemMax;
            }
            else
            {
                min = Math.Max(min, itemMin);
                max = Math.Max(max, itemMax);
            }

            count++;
        }

        return (min, max);
    }

    private const float Epsilon = 0.01f;

    // The border-box width of an item in a column container before its height is known: the specified width, the
    // container's width when it stretches in a single line, else fit-content (shrink-to-fit).
    private static float ColumnItemWidth(Item item, float contentWidth, bool stretchToLine, ILayoutContext context)
    {
        var available = Math.Max(0, contentWidth - item.CrossMargins);
        var style = LayoutHelpers.SizingStyle(item.Box, item.Edges, available, context);
        if (BoxModel.ResolveInlineSize(style, item.Edges, contentWidth) is { } specified)
        {
            return specified;
        }

        if (stretchToLine && item.Align == Align.Stretch && !item.AutoCrossStart && !item.AutoCrossEnd)
        {
            return BoxModel.ClampInlineSize(style, item.Edges, available, contentWidth);
        }

        var sizes = context.GetIntrinsicSizes(item.Box);
        var width = Math.Min(Math.Max(sizes.MinContent, available), sizes.MaxContent);
        return BoxModel.ClampInlineSize(style, item.Edges, width, contentWidth);
    }

    private static LayoutResult LayoutColumnItem(Item item, float width, float contentWidth, float? definiteHeight, ILayoutContext context) =>
        context.LayoutChild(item.Box, new ConstraintSpace(width, item.Target, contentWidth, definiteHeight)
        {
            IsFixedInlineSize = true,
            IsFixedBlockSize = true,
        });

    // The content size of an item along the main axis, without its own width/height and min/max: its min-content or
    // max-content width (rows) or its content height at its width (columns).
    private static float ContentMainSize(Item item, bool isRow, float contentWidth, float? definiteHeight, ILayoutContext context, bool min)
    {
        if (isRow)
        {
            var sizes = context.GetContentIntrinsicSizes(item.Box);
            return min ? sizes.MinContent : Math.Max(sizes.MinContent, sizes.MaxContent);
        }

        return context.LayoutChild(item.Box, new ConstraintSpace(item.CrossSize, null, contentWidth, definiteHeight)
        {
            IsFixedInlineSize = true,
            IsContentBlockSize = true,
        }).Fragment.Size.Height;
    }

    // §9.2 step 3 (flex base size), the min/max main sizes with §4.5 (automatic minimum size), and the hypothetical main size.
    private static void Measure(Item item, bool isRow, float contentWidth, float? definiteHeight, ILayoutContext context)
    {
        // Rows: the sizing keywords of width and min/max-width become lengths, fit-content against the line.
        var style = isRow ? LayoutHelpers.SizingStyle(item.Box, item.Edges, Math.Max(0, contentWidth - item.MainMargins), context) : item.Box.Style;
        var extras = item.MainExtras;
        float? mainBasis = isRow ? contentWidth : definiteHeight;
        var mainSizeProperty = isRow ? style.Width : style.Height;
        var specified = Size(mainSizeProperty, style.BoxSizing, extras, mainBasis);
        float? contentSize = null;
        float ContentSize() => contentSize ??= ContentMainSize(item, isRow, contentWidth, definiteHeight, context, min: false);

        var basis = style.FlexBasis;
        item.Base = basis.Kind switch
        {
            LengthKind.Length or LengthKind.Percentage when Size(basis, style.BoxSizing, extras, mainBasis) is { } fromBasis => fromBasis,
            LengthKind.Auto when specified is { } fromSize => fromSize,
            // content, auto without a definite size, and a percentage against an indefinite main size.
            _ => ContentSize(),
        };

        item.Max = MaxSize(isRow ? style.MaxWidth : style.MaxHeight, style.BoxSizing, extras, mainBasis);
        var minProperty = isRow ? style.MinWidth : style.MinHeight;
        if (Size(minProperty, style.BoxSizing, extras, mainBasis) is { } minSize)
        {
            item.Min = minSize;
        }
        else if (minProperty.Kind == LengthKind.Auto && !IsScrollContainer(style))
        {
            // §4.5: the content size suggestion, capped by a specified size suggestion and the max main size.
            var suggestion = isRow ? ContentMainSize(item, isRow, contentWidth, definiteHeight, context, min: true) : ContentSize();
            if (specified is { } specifiedSize)
            {
                suggestion = Math.Min(suggestion, specifiedSize);
            }

            item.Min = Math.Min(suggestion, item.Max);
        }
        else
        {
            item.Min = 0;
        }

        item.Min = Math.Max(item.Min, extras);
        item.Hypothetical = Clamp(item.Base, item.Min, item.Max);
    }

    // §9.7: grow or shrink the items of one line to fill the available main space, freezing items at their min/max.
    private static void ResolveFlexibleLengths(List<Item> items, float available)
    {
        var growing = items.Sum(i => i.Hypothetical + i.MainMargins) < available;
        foreach (var item in items)
        {
            var factor = growing ? item.Box.Style.FlexGrow : item.Box.Style.FlexShrink;
            item.Frozen = factor == 0 || (growing && item.Base > item.Hypothetical) || (!growing && item.Base < item.Hypothetical);
            item.Target = item.Frozen ? item.Hypothetical : item.Base;
        }

        var initialFree = available - items.Sum(i => (i.Frozen ? i.Target : i.Base) + i.MainMargins);
        while (items.Any(i => !i.Frozen))
        {
            var unfrozen = items.Where(i => !i.Frozen).ToList();
            var free = available - items.Sum(i => (i.Frozen ? i.Target : i.Base) + i.MainMargins);
            var factorSum = unfrozen.Sum(i => growing ? i.Box.Style.FlexGrow : i.Box.Style.FlexShrink);
            if (factorSum < 1)
            {
                var scaled = initialFree * factorSum;
                if (Math.Abs(scaled) < Math.Abs(free))
                {
                    free = scaled;
                }
            }

            if (growing)
            {
                foreach (var item in unfrozen)
                {
                    item.Target = item.Base + (factorSum > 0 ? free * item.Box.Style.FlexGrow / factorSum : 0);
                }
            }
            else
            {
                var scaledSum = unfrozen.Sum(i => i.Box.Style.FlexShrink * (i.Base - i.MainExtras));
                foreach (var item in unfrozen)
                {
                    var scaled = item.Box.Style.FlexShrink * (item.Base - item.MainExtras);
                    item.Target = item.Base + (scaledSum > 0 ? free * scaled / scaledSum : 0);
                }
            }

            var violation = 0f;
            foreach (var item in unfrozen)
            {
                var clamped = Clamp(item.Target, item.Min, item.Max);
                item.Violation = clamped - item.Target;
                violation += item.Violation;
                item.Target = clamped;
            }

            foreach (var item in unfrozen)
            {
                item.Frozen = Math.Abs(violation) < Epsilon || (violation > 0 && item.Violation > 0) || (violation < 0 && item.Violation < 0);
            }
        }
    }

    // Main-axis positions from main-start: auto margins take positive free space first, else justify-content distributes it.
    private static void PlaceMain(List<Item> items, float innerMain, float gap, JustifyContent justify)
    {
        var free = innerMain - items.Sum(i => i.Target + i.MainMargins) - gap * Math.Max(0, items.Count - 1);
        var autoCount = items.Sum(i => (i.AutoMainStart ? 1 : 0) + (i.AutoMainEnd ? 1 : 0));
        var autoMargin = free > 0 && autoCount > 0 ? free / autoCount : 0;
        var (start, between) = autoCount > 0 && free > 0 ? (0f, 0f) : Distribute(justify switch
        {
            JustifyContent.FlexEnd => Distribution.End,
            JustifyContent.Center => Distribution.Center,
            JustifyContent.SpaceBetween => Distribution.Between,
            JustifyContent.SpaceAround => Distribution.Around,
            JustifyContent.SpaceEvenly => Distribution.Evenly,
            _ => Distribution.Start,
        }, free, items.Count);

        var position = start;
        foreach (var item in items)
        {
            position += item.MarginMainStart + (item.AutoMainStart ? autoMargin : 0);
            item.MainPosition = position;
            position += item.Target + item.MarginMainEnd + (item.AutoMainEnd ? autoMargin : 0) + gap + between;
        }
    }

    // The item's border-box offset from the line's cross-start edge.
    private static float CrossOffset(Item item, Line line)
    {
        var free = line.CrossSize - item.CrossSize - item.CrossMargins;
        if (item.AutoCrossStart || item.AutoCrossEnd)
        {
            var share = Math.Max(0, free);
            return item.MarginCrossStart + (item.AutoCrossStart && item.AutoCrossEnd ? share / 2 : item.AutoCrossStart ? share : 0);
        }

        return item.Align switch
        {
            Align.FlexEnd => item.MarginCrossStart + free,
            Align.Center => item.MarginCrossStart + free / 2,
            Align.Baseline => line.Ascent - item.BaselineFromCrossStart,
            _ => item.MarginCrossStart,
        };
    }

    private enum Distribution : byte { Start, End, Center, Between, Around, Evenly }

    // The offset of the first element and the extra space between elements; the space-* values fall back as in
    // CSS Box Alignment (between to start, around and evenly to center) when the free space is negative.
    private static (float Start, float Between) Distribute(Distribution distribution, float free, int count) => distribution switch
    {
        Distribution.End => (free, 0),
        Distribution.Center => (free / 2, 0),
        Distribution.Between => free > 0 && count > 1 ? (0, free / (count - 1)) : (0, 0),
        Distribution.Around => free > 0 ? (free / count / 2, free / count) : (free / 2, 0),
        Distribution.Evenly => free > 0 ? (free / (count + 1), free / (count + 1)) : (free / 2, 0),
        _ => (0, 0),
    };

    // §4.5: only scroll containers lose the automatic minimum size; overflow: clip does not make one.
    private static bool IsScrollContainer(ComputedStyle style) =>
        style.OverflowX is Overflow.Hidden or Overflow.Scroll or Overflow.Auto
        || style.OverflowY is Overflow.Hidden or Overflow.Scroll or Overflow.Auto;

    private static bool CrossSizeIsSpecified(Item item, bool isRow, float? definiteHeight)
    {
        var style = item.Box.Style;
        return isRow
            ? style.Height.Kind == LengthKind.Length || (style.Height.Kind == LengthKind.Percentage && definiteHeight is not null)
            : style.Width.Kind is LengthKind.Length or LengthKind.Percentage || LayoutHelpers.IsSizingKeyword(style.Width.Kind);
    }

    // A stretched cross size clamped by the item's min/max cross size.
    private static float ClampCross(Item item, bool isRow, float size, float contentWidth, float? definiteHeight)
    {
        var style = item.Box.Style;
        if (!isRow)
        {
            return BoxModel.ClampInlineSize(style, item.Edges, size, contentWidth);
        }

        var extras = item.Edges.Border.Top + item.Edges.Border.Bottom + item.Edges.Padding.Top + item.Edges.Padding.Bottom;
        var min = Math.Max(Size(style.MinHeight, style.BoxSizing, extras, definiteHeight) ?? 0, extras);
        return Clamp(size, min, MaxSize(style.MaxHeight, style.BoxSizing, extras, definiteHeight));
    }

    // min wins over max.
    private static float Clamp(float value, float min, float max) => Math.Max(Math.Min(value, max), min);

    private static float Resolve(LengthPercentage value, float basis) => value.IsPercentage ? value.Value / 100f * basis : value.Value;

    // A width/height-like value as a border-box size; null for auto or a percentage against an indefinite basis.
    private static float? Size(LengthPercentageAuto value, BoxSizing boxSizing, float extras, float? basis) => value.Kind switch
    {
        LengthKind.Length => BorderBox(value.Value, boxSizing, extras),
        LengthKind.Percentage when basis is { } b => BorderBox(value.Value / 100f * b, boxSizing, extras),
        _ => null,
    };

    private static float MaxSize(MaxSize value, BoxSizing boxSizing, float extras, float? basis) => value.Kind switch
    {
        LengthKind.Length => BorderBox(value.Value, boxSizing, extras),
        LengthKind.Percentage when basis is { } b => BorderBox(value.Value / 100f * b, boxSizing, extras),
        _ => float.PositiveInfinity,
    };

    private static float BorderBox(float value, BoxSizing boxSizing, float extras) =>
        boxSizing == BoxSizing.BorderBox ? Math.Max(value, extras) : value + extras;

    private enum Align : byte { Stretch, FlexStart, FlexEnd, Center, Baseline }

    private sealed class Line
    {
        public List<Item> Items { get; } = [];

        public float CrossSize { get; set; }

        /// <summary>The largest distance from the line's cross-start edge to the baseline of a baseline-aligned item.</summary>
        public float Ascent { get; set; }
    }

    // One flex item with its margins mapped onto the main and cross axes (main-start and cross-start first).
    private sealed class Item
    {
        public Item(Box box, BoxEdges edges, bool isRow, bool reverse, bool wrapReverse, AlignItems alignItems)
        {
            Box = box;
            Edges = edges;
            WrapReverse = wrapReverse;
            var margin = edges.Margin;
            var auto = edges.AutoMargins;
            var (mainStart, mainEnd, autoMainStart, autoMainEnd) = isRow
                ? (margin.Left, margin.Right, auto.HasFlag(AutoMargins.Left), auto.HasFlag(AutoMargins.Right))
                : (margin.Top, margin.Bottom, auto.HasFlag(AutoMargins.Top), auto.HasFlag(AutoMargins.Bottom));
            var (crossStart, crossEnd, autoCrossStart, autoCrossEnd) = isRow
                ? (margin.Top, margin.Bottom, auto.HasFlag(AutoMargins.Top), auto.HasFlag(AutoMargins.Bottom))
                : (margin.Left, margin.Right, auto.HasFlag(AutoMargins.Left), auto.HasFlag(AutoMargins.Right));
            (MarginMainStart, MarginMainEnd, AutoMainStart, AutoMainEnd) = reverse
                ? (mainEnd, mainStart, autoMainEnd, autoMainStart)
                : (mainStart, mainEnd, autoMainStart, autoMainEnd);
            (MarginCrossStart, MarginCrossEnd, AutoCrossStart, AutoCrossEnd) = wrapReverse
                ? (crossEnd, crossStart, autoCrossEnd, autoCrossStart)
                : (crossStart, crossEnd, autoCrossStart, autoCrossEnd);
            MainExtras = isRow
                ? edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right
                : edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;

            var self = box.Style.AlignSelf switch
            {
                AlignSelf.Auto => alignItems switch
                {
                    AlignItems.Stretch => AlignSelf.Stretch,
                    AlignItems.FlexStart => AlignSelf.FlexStart,
                    AlignItems.FlexEnd => AlignSelf.FlexEnd,
                    AlignItems.Center => AlignSelf.Center,
                    AlignItems.Baseline => AlignSelf.Baseline,
                    AlignItems.Start => AlignSelf.Start,
                    AlignItems.End => AlignSelf.End,
                    AlignItems.SelfStart => AlignSelf.SelfStart,
                    _ => AlignSelf.SelfEnd,
                },
                var value => value,
            };
            // start/end follow the cross axis' direction, which only wrap-reverse flips here (left to right, no writing modes).
            Align = self switch
            {
                AlignSelf.Stretch => Align.Stretch,
                AlignSelf.FlexStart => Align.FlexStart,
                AlignSelf.FlexEnd => Align.FlexEnd,
                AlignSelf.Center => Align.Center,
                AlignSelf.Baseline => isRow ? Align.Baseline : Align.FlexStart,
                AlignSelf.Start or AlignSelf.SelfStart => wrapReverse ? Align.FlexEnd : Align.FlexStart,
                _ => wrapReverse ? Align.FlexStart : Align.FlexEnd,
            };
        }

        public Box Box { get; }

        public BoxEdges Edges { get; }

        public Align Align { get; }

        public float MarginMainStart { get; }

        public float MarginMainEnd { get; }

        public bool AutoMainStart { get; }

        public bool AutoMainEnd { get; }

        public float MarginCrossStart { get; }

        public float MarginCrossEnd { get; }

        public bool AutoCrossStart { get; }

        public bool AutoCrossEnd { get; }

        public float MainMargins => MarginMainStart + MarginMainEnd;

        public float CrossMargins => MarginCrossStart + MarginCrossEnd;

        /// <summary>Borders plus padding along the main axis.</summary>
        public float MainExtras { get; }

        /// <summary>Flex base size, border box.</summary>
        public float Base { get; set; }

        public float Min { get; set; }

        public float Max { get; set; }

        public float Hypothetical { get; set; }

        /// <summary>The used main size (border box) once flexible lengths are resolved.</summary>
        public float Target { get; set; }

        public bool Frozen { get; set; }

        public float Violation { get; set; }

        /// <summary>The border-box cross size.</summary>
        public float CrossSize { get; set; }

        /// <summary>The first baseline from the item's top border edge (rows).</summary>
        public float Baseline { get; set; }

        /// <summary>
        /// The baseline's distance from the item's cross-start border edge: from the top, or from the bottom with wrap-reverse,
        /// where the cross-start edge is the bottom (§8.3: the item with the largest such distance sits flush at the line's cross-start).
        /// </summary>
        public float BaselineFromCrossStart => WrapReverse ? CrossSize - Baseline : Baseline;

        private bool WrapReverse { get; }

        public float MainPosition { get; set; }

        public LayoutResult? Result { get; set; }
    }
}
