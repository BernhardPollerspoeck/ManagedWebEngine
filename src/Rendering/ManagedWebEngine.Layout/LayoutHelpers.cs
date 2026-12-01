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
