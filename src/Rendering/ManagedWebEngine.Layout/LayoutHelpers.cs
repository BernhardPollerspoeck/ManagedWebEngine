using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>Small pieces of layout the dispatcher and the flow contexts share.</summary>
internal static class LayoutHelpers
{
    /// <summary>
    /// The box's own border-box width: the parent's when fixed, else the specified width, else shrink-to-fit
    /// (CSS 2.2 §10.3.5) from the intrinsic sizes, which are border-box sizes.
    /// </summary>
    public static float ResolveOwnInlineSize(Box box, in BoxEdges edges, in ConstraintSpace space, ILayoutContext context, Func<IntrinsicSizes> intrinsic)
    {
        if (space.IsFixedInlineSize)
        {
            return space.AvailableInlineSize;
        }

        var style = SizingStyle(box, edges, space.AvailableInlineSize, context);
        if (BoxModel.ResolveInlineSize(style, edges, space.PercentageResolutionInlineSize) is { } specified)
        {
            return specified;
        }

        var sizes = intrinsic();
        var width = Math.Min(Math.Max(sizes.MinContent, space.AvailableInlineSize), sizes.MaxContent);
        return BoxModel.ClampInlineSize(style, edges, width, space.PercentageResolutionInlineSize);
    }

    public static bool IsSizingKeyword(LengthKind kind) =>
        kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentLength;

    /// <summary>
    /// The box's style with min-content, max-content and fit-content in width, min-width and max-width replaced by lengths
    /// (CSS Sizing 3 §3.2), and an auto width taken from a fixed height through aspect-ratio. fit-content fits into
    /// <paramref name="availableInlineSize"/>, the space for the border box. The box's own style when nothing applies.
    /// </summary>
    public static ComputedStyle SizingStyle(Box box, in BoxEdges edges, float availableInlineSize, ILayoutContext context)
    {
        var style = box.Style;
        if (style.Width.Kind == LengthKind.Auto && style.AspectRatio.Ratio > 0 && style.Height.Kind == LengthKind.Length)
        {
            // aspect-ratio applies to the box-sizing box, so the ratio maps height to width in the same box.
            var extrasW = edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;
            var extrasH = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
            var width = style.BoxSizing == BoxSizing.BorderBox
                ? Math.Max(style.Height.Value, extrasH) * style.AspectRatio.Ratio
                : style.Height.Value * style.AspectRatio.Ratio;
            style = style with { Width = new LengthPercentageAuto(style.BoxSizing == BoxSizing.BorderBox ? Math.Max(width, extrasW) : width, LengthKind.Length) };
        }

        if (!IsSizingKeyword(style.Width.Kind) && !IsSizingKeyword(style.MinWidth.Kind) && !IsSizingKeyword(style.MaxWidth.Kind))
        {
            return style;
        }

        var sizes = context.GetContentIntrinsicSizes(box);
        var fixedExtras = FixedInlineExtras(style);
        var realExtras = edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;
        var min = Math.Max(0, sizes.MinContent - fixedExtras);
        var max = Math.Max(min, sizes.MaxContent - fixedExtras);
        var sizingExtras = style.BoxSizing == BoxSizing.BorderBox ? realExtras : 0;

        // The keyword as a width value in the style's box-sizing; null for the other kinds.
        float? Value(LengthKind kind, float value) => kind switch
        {
            LengthKind.MinContent => min + sizingExtras,
            LengthKind.MaxContent => max + sizingExtras,
            LengthKind.FitContent => Math.Min(max, Math.Max(min, availableInlineSize - realExtras)) + sizingExtras,
            LengthKind.FitContentLength => Math.Min(max, Math.Max(min, value - sizingExtras)) + sizingExtras,
            _ => null,
        };

        if (Value(style.Width.Kind, style.Width.Value) is { } w)
        {
            style = style with { Width = new LengthPercentageAuto(w, LengthKind.Length) };
        }

        if (Value(style.MinWidth.Kind, style.MinWidth.Value) is { } minWidth)
        {
            style = style with { MinWidth = new LengthPercentageAuto(minWidth, LengthKind.Length) };
        }

        if (Value(style.MaxWidth.Kind, style.MaxWidth.Value) is { } maxWidth)
        {
            style = style with { MaxWidth = new MaxSize(maxWidth, LengthKind.Length) };
        }

        return style;
    }

    /// <summary>
    /// The border-box height: the parent's when fixed, the content height plus borders and padding when the parent measures
    /// the content height, else from the style and the content height.
    /// </summary>
    /// <remarks>
    /// With <paramref name="borderInlineSize"/>, an auto height of a box with aspect-ratio follows its width; the content
    /// can still make it taller unless the box is a scroll container (min-height: auto, CSS Sizing 4 §5.1).
    /// </remarks>
    public static float ResolveOwnBlockSize(Box box, in BoxEdges edges, in ConstraintSpace space, float contentHeight, float? borderInlineSize = null)
    {
        if (space.IsFixedBlockSize && space.AvailableBlockSize is { } fixedHeight)
        {
            return fixedHeight;
        }

        var extras = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        if (borderInlineSize is { } width && RatioContentBlockSize(box.Style, edges, width, space.PercentageResolutionBlockSize) is { } ratioHeight)
        {
            var height = ClipsOverflow(box.Style) || box.Style.MinHeight.Kind != LengthKind.Auto ? ratioHeight : Math.Max(ratioHeight, contentHeight);
            return space.IsContentBlockSize
                ? height + extras
                : BoxModel.ResolveBlockSize(box.Style, edges, height, space.PercentageResolutionBlockSize);
        }

        return space.IsContentBlockSize
            ? contentHeight + extras
            : BoxModel.ResolveBlockSize(box.Style, edges, contentHeight, space.PercentageResolutionBlockSize);
    }

    /// <summary>The content-box height from the border-box width through aspect-ratio; null without a ratio or with a definite height.</summary>
    public static float? RatioContentBlockSize(ComputedStyle style, in BoxEdges edges, float borderInlineSize, float? percentageBaseBlockSize)
    {
        var heightIsAuto = style.Height.Kind is not (LengthKind.Length or LengthKind.Percentage)
            || (style.Height.Kind == LengthKind.Percentage && percentageBaseBlockSize is null);
        if (style.AspectRatio.Ratio <= 0 || !heightIsAuto)
        {
            return null;
        }

        var extrasW = edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;
        var extrasH = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        return style.BoxSizing == BoxSizing.BorderBox
            ? Math.Max(0, borderInlineSize / style.AspectRatio.Ratio - extrasH)
            : Math.Max(0, borderInlineSize - extrasW) / style.AspectRatio.Ratio;
    }

    /// <summary>The definite content-box height of the box before its contents are laid out, null if it depends on them.</summary>
    public static float? DefiniteContentBlockSize(Box box, in BoxEdges edges, in ConstraintSpace space)
    {
        var extras = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        if (space.IsFixedBlockSize && space.AvailableBlockSize is { } fixedHeight)
        {
            return Math.Max(0, fixedHeight - extras);
        }

        if (space.IsContentBlockSize)
        {
            return null;
        }

        var height = box.Style.Height;
        var definite = height.Kind == LengthKind.Length
            || (height.Kind == LengthKind.Percentage && space.PercentageResolutionBlockSize is not null);
        return definite ? Math.Max(0, BoxModel.ResolveBlockSize(box.Style, edges, 0, space.PercentageResolutionBlockSize) - extras) : null;
    }

    /// <summary>Intrinsic size of a margin edge that does not depend on the containing block (percentages and auto count 0).</summary>
    public static float FixedMargin(LengthPercentageAuto margin) => margin.Kind == LengthKind.Length ? margin.Value : 0;

    public static float FixedLength(LengthPercentage value) => value.IsPercentage ? 0 : value.Value;

    /// <summary>Borders plus padding left and right that do not depend on the containing block.</summary>
    public static float FixedInlineExtras(ComputedStyle style) =>
        style.BorderLeftWidth + style.BorderRightWidth + FixedLength(style.PaddingLeft) + FixedLength(style.PaddingRight);

    /// <summary>A specified length width as a border-box width, for intrinsic sizes; null if auto or a percentage.</summary>
    public static float? FixedBorderBoxWidth(ComputedStyle style)
    {
        if (style.Width.Kind != LengthKind.Length)
        {
            return null;
        }

        var extras = FixedInlineExtras(style);
        return style.BoxSizing == BoxSizing.BorderBox ? Math.Max(style.Width.Value, extras) : style.Width.Value + extras;
    }

    /// <summary>Intrinsic sizes of the contents (border box without margins) with borders and padding but not the box's own width.</summary>
    public static IntrinsicSizes ApplyExtras(ComputedStyle style, float contentMin, float contentMax)
    {
        var extras = FixedInlineExtras(style);
        return new IntrinsicSizes(contentMin + extras, Math.Max(contentMin, contentMax) + extras);
    }

    /// <summary>Intrinsic sizes of the contents (border box without margins) with the box's own fixed width, borders and padding applied.</summary>
    public static IntrinsicSizes ApplyOwnWidth(ComputedStyle style, float contentMin, float contentMax)
    {
        if (FixedBorderBoxWidth(style) is { } fixedWidth)
        {
            return new IntrinsicSizes(fixedWidth, fixedWidth);
        }

        // CSS Sizing 3 §5.1: min-content and max-content contribute that size to both; fit-content(<length>) its clamped
        // length to the max-content contribution.
        var sizes = ApplyExtras(style, contentMin, contentMax);
        return style.Width.Kind switch
        {
            LengthKind.MinContent => new IntrinsicSizes(sizes.MinContent, sizes.MinContent),
            LengthKind.MaxContent => new IntrinsicSizes(sizes.MaxContent, sizes.MaxContent),
            LengthKind.FitContentLength => new IntrinsicSizes(sizes.MinContent,
                Math.Min(sizes.MaxContent, Math.Max(sizes.MinContent, style.BoxSizing == BoxSizing.BorderBox
                    ? style.Width.Value
                    : style.Width.Value + FixedInlineExtras(style)))),
            _ => sizes,
        };
    }

    /// <summary>The offset position: relative adds left/top (or subtracts right/bottom), percentages against the containing block.</summary>
    public static Point RelativeOffset(ComputedStyle style, float containingInlineSize, float? containingBlockSize)
    {
        if (style.Position != Position.Relative)
        {
            return default;
        }

        var x = style.Left.Kind != LengthKind.Auto ? style.Left.Resolve(containingInlineSize)
            : style.Right.Kind != LengthKind.Auto ? -style.Right.Resolve(containingInlineSize) : 0;
        var y = style.Top.Kind != LengthKind.Auto && (style.Top.Kind != LengthKind.Percentage || containingBlockSize is not null)
            ? style.Top.Resolve(containingBlockSize ?? 0)
            : style.Bottom.Kind != LengthKind.Auto && (style.Bottom.Kind != LengthKind.Percentage || containingBlockSize is not null)
                ? -style.Bottom.Resolve(containingBlockSize ?? 0) : 0;
        return new Point(x, y);
    }

    /// <summary>
    /// The children of a flex or grid container in the order-modified document order, the order they paint in: items and
    /// absolutely positioned children by order, those with an equal one in document order, with absolutely positioned children
    /// counted as order 0 (CSS Flexbox 1 §5.4; CSS Display 3 §3 for grid). The stacking contexts take the fragment order as tree order,
    /// so a positioned item after an absolutely positioned sibling paints above it (#1451). A fragment whose box is no child
    /// keeps its place after the fragment before it.
    /// </summary>
    public static List<Fragment> InPaintOrder(Box container, List<Fragment> children)
    {
        var rank = new Dictionary<Box, int>();
        foreach (var child in container.Children.OrderBy(c => BoxTreeBuilder.IsOutOfFlow(c.Style) ? 0 : c.Style.Order))
        {
            rank[child] = rank.Count;
        }

        var ranked = new List<(int Rank, Fragment Fragment)>(children.Count);
        var previous = -1;
        foreach (var child in children)
        {
            if (child is BoxFragment box && rank.TryGetValue(box.Box, out var own))
            {
                previous = own;
            }

            ranked.Add((previous, child));
        }

        return [.. ranked.OrderBy(r => r.Rank).Select(r => r.Fragment)];
    }

    /// <summary>The same fragment at another offset (fragments are immutable).</summary>
    public static BoxFragment MoveTo(BoxFragment fragment, Point offset) =>
        new(offset, fragment.Size, fragment.Box, fragment.Style, fragment.Border, fragment.Padding, fragment.Children,
            fragment.ClipsOverflow, fragment.Background)
        {
            IsScrollContainer = fragment.IsScrollContainer,
            ScrollableOverflow = fragment.ScrollableOverflow,
            ColumnRules = fragment.ColumnRules,
            VerticalScrollbarWidth = fragment.VerticalScrollbarWidth,
            HorizontalScrollbarHeight = fragment.HorizontalScrollbarHeight,
        };

    public static bool ClipsOverflow(ComputedStyle style) => style.OverflowX != Overflow.Visible || style.OverflowY != Overflow.Visible;

    /// <summary>A scroll container (CSS Overflow 3 §3): overflow hidden, scroll or auto in either axis (clip is none).</summary>
    public static bool IsScrollContainer(ComputedStyle style) =>
        style.OverflowX is Overflow.Hidden or Overflow.Scroll or Overflow.Auto
        || style.OverflowY is Overflow.Hidden or Overflow.Scroll or Overflow.Auto;

    /// <summary>
    /// The vertical scrollbar gutter the dispatcher reserves for <paramref name="box"/> while it lays it out (0 for none):
    /// the formatting context adds it to the right padding after resolving the box's width, so the content gets narrower
    /// and the border box keeps its size.
    /// </summary>
    public static BoxEdges WithScrollbarGutter(Box box, BoxEdges edges, ILayoutContext context) =>
        context is LayoutDispatcher dispatcher && dispatcher.GutterOf(box) is > 0 and var gutter
            ? edges with { Padding = edges.Padding with { Right = edges.Padding.Right + gutter } }
            : edges;

    /// <summary>
    /// A scroll container's fragment with its scrollable overflow measured again (after its children changed); the area the
    /// fragment already has (the tracks of a grid, or the overflow measured before) stays part of it.
    /// </summary>
    public static BoxFragment WithScrollableOverflow(BoxFragment fragment) => !fragment.IsScrollContainer ? fragment
        : new BoxFragment(fragment.Offset, fragment.Size, fragment.Box, fragment.Style, fragment.Border, fragment.Padding,
            fragment.Children, fragment.ClipsOverflow, fragment.Background)
        {
            IsScrollContainer = true,
            VerticalScrollbarWidth = fragment.VerticalScrollbarWidth,
            HorizontalScrollbarHeight = fragment.HorizontalScrollbarHeight,
            ScrollableOverflow = ScrollableOverflowOf(fragment),
            ColumnRules = fragment.ColumnRules,
        };

    /// <summary>
    /// The scrollable overflow rectangle of <paramref name="box"/> relative to its border box (CSS Overflow 3 §2.2): the
    /// scrollport united with the border boxes of the descendants (not inside a nested clipping box), with the end padding
    /// added after the in-flow content. A relatively positioned child gets the end padding at its place before the offset and
    /// counts with its offset border box without it; an absolutely positioned descendant counts without end padding, and only
    /// when its containing block is the box or inside it (a fixed one only inside a transformed box).
    /// </summary>
    public static Rect ScrollableOverflowOf(BoxFragment box)
    {
        var port = box.Scrollport;
        var right = port.X + port.Width;
        var bottom = port.Y + port.Height;
        var padded = new Extent();
        var unpadded = new Extent();
        var containsAbsolute = box.Style.Position != Position.Static || box.Style.HasTransform;
        var containsFixed = box.Style.HasTransform;
        var contentWidth = Math.Max(0, port.Width - box.Padding.Left - box.Padding.Right);
        var contentHeight = Math.Max(0, port.Height - box.Padding.Top - box.Padding.Bottom);
        foreach (var child in box.Children)
        {
            if (child is BoxFragment { Style.Position: Position.Relative } relative)
            {
                var shift = RelativeOffset(relative.Style, contentWidth, contentHeight);
                var inFlow = new Point(child.Offset.X - shift.X, child.Offset.Y - shift.Y);
                Extend(child, inFlow, containsAbsolute, containsFixed, ref padded, ref padded);
                Extend(child, child.Offset, containsAbsolute, containsFixed, ref unpadded, ref unpadded);
            }
            else
            {
                Extend(child, child.Offset, containsAbsolute, containsFixed, ref padded, ref unpadded);
            }
        }

        if (padded.Any)
        {
            right = Math.Max(right, padded.Right + box.Padding.Right);
            bottom = Math.Max(bottom, padded.Bottom + box.Padding.Bottom);
        }

        if (unpadded.Any)
        {
            right = Math.Max(right, unpadded.Right);
            bottom = Math.Max(bottom, unpadded.Bottom);
        }

        if (box.ScrollableOverflow is { Width: > 0 } or { Height: > 0 })
        {
            right = Math.Max(right, box.ScrollableOverflow.X + box.ScrollableOverflow.Width);
            bottom = Math.Max(bottom, box.ScrollableOverflow.Y + box.ScrollableOverflow.Height);
        }

        return new Rect(port.X, port.Y, right - port.X, bottom - port.Y);

        // inFlow collects the in-flow content (the end padding goes after it), outOfFlow the absolutely positioned boxes.
        static void Extend(Fragment fragment, Point origin, bool containsAbsolute, bool containsFixed, ref Extent inFlow,
            ref Extent outOfFlow)
        {
            if (fragment is BoxFragment { Style.Position: Position.Absolute or Position.Fixed } positioned
                && positioned.Box.ContentFormattingContext != FormattingContextKind.Internal)
            {
                var contained = positioned.Style.Position == Position.Absolute ? containsAbsolute : containsFixed;
                if (!contained)
                {
                    return;
                }

                // Its own descendants are placed against it, so they are part of the area too.
                ExtendBox(positioned, origin, true, containsFixed, ref outOfFlow, ref outOfFlow);
                return;
            }

            ExtendBox(fragment, origin, containsAbsolute, containsFixed, ref inFlow, ref outOfFlow);
        }

        static void ExtendBox(Fragment fragment, Point origin, bool containsAbsolute, bool containsFixed, ref Extent inFlow,
            ref Extent outOfFlow)
        {
            inFlow.Add(origin.X + fragment.Size.Width, origin.Y + fragment.Size.Height);
            IReadOnlyList<Fragment> children = fragment switch
            {
                BoxFragment { ClipsOverflow: true } => [],
                BoxFragment nested => nested.Children,
                // A line cut by text-overflow: ellipsis scrolls over its whole text (#1607).
                LineFragment line => (line.Unellipsized ?? line).Children,
                _ => [],
            };
            if (fragment is BoxFragment { Style: var style })
            {
                containsAbsolute |= style.Position != Position.Static || style.HasTransform;
                containsFixed |= style.HasTransform;
            }

            foreach (var child in children)
            {
                Extend(child, new Point(origin.X + child.Offset.X, origin.Y + child.Offset.Y), containsAbsolute, containsFixed,
                    ref inFlow, ref outOfFlow);
            }
        }
    }

    // The right and bottom edge of a set of rectangles (relative to the box's border box).
    private struct Extent
    {
        public bool Any;
        public float Right;
        public float Bottom;

        public void Add(float right, float bottom)
        {
            Right = Any ? Math.Max(Right, right) : right;
            Bottom = Any ? Math.Max(Bottom, bottom) : bottom;
            Any = true;
        }
    }

    public static FontQuery FontQueryOf(ComputedStyle style) => new(style.FontFamily, style.FontWeight, style.FontStyle switch
    {
        FontStyle.Italic => FontSlant.Italic,
        FontStyle.Oblique => FontSlant.Oblique,
        _ => FontSlant.Upright,
    }, (int)MathF.Round(style.FontStretch, MidpointRounding.AwayFromZero));

    public static ShapeOptions ShapeOptionsOf(ComputedStyle style) =>
        new(FontQueryOf(style), style.FontSize, style.Direction == Direction.Rtl ? TextDirection.Rtl : TextDirection.Ltr)
        {
            LetterSpacing = style.LetterSpacing,
            WordSpacing = style.WordSpacing,
            Features = FeaturesOf(style),
        };

    /// <summary>
    /// The OpenType features of font-variant-*, font-kerning and font-feature-settings, in that order, so that
    /// font-feature-settings wins (CSS Fonts 4, 7.2); null when the style asks for the font's defaults.
    /// </summary>
    public static IReadOnlyList<FontFeature>? FeaturesOf(ComputedStyle style)
    {
        if (style.FontVariantCaps == FontVariantCaps.Normal && style.FontVariantNumeric == FontVariantNumeric.Normal
            && style.FontVariantLigatures == FontVariantLigatures.Normal && style.FontKerning == FontKerning.Auto
            && style.FontFeatureSettings.Count == 0)
        {
            return null;
        }

        var features = new List<FontFeature>();
        switch (style.FontVariantCaps)
        {
            case FontVariantCaps.SmallCaps:
                features.Add(new("smcp", 1));
                break;
            case FontVariantCaps.AllSmallCaps:
                features.Add(new("c2sc", 1));
                features.Add(new("smcp", 1));
                break;
            case FontVariantCaps.PetiteCaps:
                features.Add(new("pcap", 1));
                break;
            case FontVariantCaps.AllPetiteCaps:
                features.Add(new("c2pc", 1));
                features.Add(new("pcap", 1));
                break;
            case FontVariantCaps.Unicase:
                features.Add(new("unic", 1));
                break;
            case FontVariantCaps.TitlingCaps:
                features.Add(new("titl", 1));
                break;
        }

        var numeric = style.FontVariantNumeric;
        AddIf(numeric.HasFlag(FontVariantNumeric.LiningNums), "lnum", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.OldstyleNums), "onum", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.ProportionalNums), "pnum", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.TabularNums), "tnum", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.DiagonalFractions), "frac", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.StackedFractions), "afrc", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.Ordinal), "ordn", 1);
        AddIf(numeric.HasFlag(FontVariantNumeric.SlashedZero), "zero", 1);

        var ligatures = style.FontVariantLigatures;
        var none = ligatures.HasFlag(FontVariantLigatures.NoLigatures);
        AddIf(ligatures.HasFlag(FontVariantLigatures.CommonLigatures), "liga", 1);
        AddIf(ligatures.HasFlag(FontVariantLigatures.CommonLigatures), "clig", 1);
        AddIf(none || ligatures.HasFlag(FontVariantLigatures.NoCommonLigatures), "liga", 0);
        AddIf(none || ligatures.HasFlag(FontVariantLigatures.NoCommonLigatures), "clig", 0);
        AddIf(ligatures.HasFlag(FontVariantLigatures.DiscretionaryLigatures), "dlig", 1);
        AddIf(none || ligatures.HasFlag(FontVariantLigatures.NoDiscretionaryLigatures), "dlig", 0);
        AddIf(ligatures.HasFlag(FontVariantLigatures.HistoricalLigatures), "hlig", 1);
        AddIf(none || ligatures.HasFlag(FontVariantLigatures.NoHistoricalLigatures), "hlig", 0);
        AddIf(ligatures.HasFlag(FontVariantLigatures.Contextual), "calt", 1);
        AddIf(none || ligatures.HasFlag(FontVariantLigatures.NoContextual), "calt", 0);

        AddIf(style.FontKerning == FontKerning.Normal, "kern", 1);
        AddIf(style.FontKerning == FontKerning.None, "kern", 0);

        foreach (var setting in style.FontFeatureSettings)
        {
            features.Add(new(setting.Tag, setting.Value));
        }

        return features;

        void AddIf(bool condition, string tag, int value)
        {
            if (condition)
            {
                features.Add(new(tag, value));
            }
        }
    }

    public static FontMetrics MetricsOf(ComputedStyle style, IFontSystem fonts) => fonts.Match(FontQueryOf(style)).GetMetrics(style.FontSize);

    /// <summary>The used line-height in px; normal is ascent + descent + line gap of the font.</summary>
    public static float LineHeightOf(ComputedStyle style, in FontMetrics metrics) => style.LineHeight.Kind switch
    {
        LineHeightKind.Number => style.LineHeight.Value * style.FontSize,
        LineHeightKind.Length => style.LineHeight.Value,
        _ => metrics.Ascent + metrics.Descent + metrics.LineGap,
    };
}
