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
    public static float ResolveOwnInlineSize(Box box, in BoxEdges edges, in ConstraintSpace space, Func<IntrinsicSizes> intrinsic)
    {
        if (space.IsFixedInlineSize)
        {
            return space.AvailableInlineSize;
        }

        if (BoxModel.ResolveInlineSize(box.Style, edges, space.PercentageResolutionInlineSize) is { } specified)
        {
            return specified;
        }

        var sizes = intrinsic();
        var width = Math.Min(Math.Max(sizes.MinContent, space.AvailableInlineSize), sizes.MaxContent);
        return BoxModel.ClampInlineSize(box.Style, edges, width, space.PercentageResolutionInlineSize);
    }

    /// <summary>
    /// The border-box height: the parent's when fixed, the content height plus borders and padding when the parent measures
    /// the content height, else from the style and the content height.
    /// </summary>
    public static float ResolveOwnBlockSize(Box box, in BoxEdges edges, in ConstraintSpace space, float contentHeight)
    {
        if (space.IsFixedBlockSize && space.AvailableBlockSize is { } fixedHeight)
        {
            return fixedHeight;
        }

        return space.IsContentBlockSize
            ? contentHeight + edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom
            : BoxModel.ResolveBlockSize(box.Style, edges, contentHeight, space.PercentageResolutionBlockSize);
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
        return FixedBorderBoxWidth(style) is { } fixedWidth ? new IntrinsicSizes(fixedWidth, fixedWidth) : ApplyExtras(style, contentMin, contentMax);
    }

    /// <summary>The offset position: relative adds left/top (or subtracts right/bottom), percentages against the containing block.</summary>
    public static Point RelativeOffset(ComputedStyle style, float containingInlineSize, float? containingBlockSize)
    {
        if (style.Position != Position.Relative)
        {
            return default;
        }

        var x = style.Left.Kind != LengthKind.Auto ? Resolve(style.Left, containingInlineSize)
            : style.Right.Kind != LengthKind.Auto ? -Resolve(style.Right, containingInlineSize) : 0;
        var y = style.Top.Kind != LengthKind.Auto && (style.Top.Kind != LengthKind.Percentage || containingBlockSize is not null)
            ? Resolve(style.Top, containingBlockSize ?? 0)
            : style.Bottom.Kind != LengthKind.Auto && (style.Bottom.Kind != LengthKind.Percentage || containingBlockSize is not null)
                ? -Resolve(style.Bottom, containingBlockSize ?? 0) : 0;
        return new Point(x, y);
    }

    private static float Resolve(LengthPercentageAuto value, float basis) =>
        value.Kind == LengthKind.Percentage ? value.Value / 100f * basis : value.Value;

    /// <summary>The same fragment at another offset (fragments are immutable).</summary>
    public static BoxFragment MoveTo(BoxFragment fragment, Point offset) =>
        new(offset, fragment.Size, fragment.Box, fragment.Style, fragment.Border, fragment.Padding, fragment.Children,
            fragment.ClipsOverflow, fragment.Background);

    public static bool ClipsOverflow(ComputedStyle style) => style.OverflowX != Overflow.Visible || style.OverflowY != Overflow.Visible;

    public static FontQuery FontQueryOf(ComputedStyle style) => new(style.FontFamily, style.FontWeight, style.FontStyle switch
    {
        FontStyle.Italic => FontSlant.Italic,
        FontStyle.Oblique => FontSlant.Oblique,
        _ => FontSlant.Upright,
    });

    public static ShapeOptions ShapeOptionsOf(ComputedStyle style) =>
        new(FontQueryOf(style), style.FontSize, style.Direction == Direction.Rtl ? TextDirection.Rtl : TextDirection.Ltr)
        {
            LetterSpacing = style.LetterSpacing,
            WordSpacing = style.WordSpacing,
        };

    public static FontMetrics MetricsOf(ComputedStyle style, IFontSystem fonts) => fonts.Match(FontQueryOf(style)).GetMetrics(style.FontSize);

    /// <summary>The used line-height in px; normal is ascent + descent + line gap of the font.</summary>
    public static float LineHeightOf(ComputedStyle style, in FontMetrics metrics) => style.LineHeight.Kind switch
    {
        LineHeightKind.Number => style.LineHeight.Value * style.FontSize,
        LineHeightKind.Length => style.LineHeight.Value,
        _ => metrics.Ascent + metrics.Descent + metrics.LineGap,
    };
}
