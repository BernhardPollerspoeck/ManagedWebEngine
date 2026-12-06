using System.Globalization;
using AngleSharp.Css.Dom;
using ManagedWebEngine.Primitives;
using AsColor = AngleSharp.Css.Values.CssColorValue;
using AsShadow = AngleSharp.Css.Values.CssShadowValue;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Maps AngleSharp's longhand declarations to the own <see cref="Declaration"/>s. AngleSharp has expanded the shorthands;
/// colors come from its typed color value, everything else from its normalized serialization. Values the own model
/// cannot express (math functions outside lengths, unknown keywords) drop the declaration (design 4.3.1 and Q7); values
/// with var() stay unresolved and custom properties are kept (#1144, <see cref="UnresolvedDeclarations"/>). The background
/// longhands take comma-separated layer lists: one layer is the value itself, several a <see cref="CssList"/> with comma separator.
/// </summary>
internal static partial class DeclarationMapper
{
    private static readonly Dictionary<string, PropertyId> Properties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["display"] = PropertyId.Display,
        ["position"] = PropertyId.Position,
        ["float"] = PropertyId.Float,
        ["clear"] = PropertyId.Clear,
        ["top"] = PropertyId.Top,
        ["right"] = PropertyId.Right,
        ["bottom"] = PropertyId.Bottom,
        ["left"] = PropertyId.Left,
        ["z-index"] = PropertyId.ZIndex,
        ["visibility"] = PropertyId.Visibility,
        ["opacity"] = PropertyId.Opacity,
        ["filter"] = PropertyId.Filter,
        ["backdrop-filter"] = PropertyId.BackdropFilter,
        ["mix-blend-mode"] = PropertyId.MixBlendMode,
        ["isolation"] = PropertyId.Isolation,
        ["overflow-x"] = PropertyId.OverflowX,
        ["overflow-y"] = PropertyId.OverflowY,
        ["box-sizing"] = PropertyId.BoxSizing,
        ["width"] = PropertyId.Width,
        ["height"] = PropertyId.Height,
        ["min-width"] = PropertyId.MinWidth,
        ["min-height"] = PropertyId.MinHeight,
        ["max-width"] = PropertyId.MaxWidth,
        ["max-height"] = PropertyId.MaxHeight,
        ["margin-top"] = PropertyId.MarginTop,
        ["margin-right"] = PropertyId.MarginRight,
        ["margin-bottom"] = PropertyId.MarginBottom,
        ["margin-left"] = PropertyId.MarginLeft,
        ["padding-top"] = PropertyId.PaddingTop,
        ["padding-right"] = PropertyId.PaddingRight,
        ["padding-bottom"] = PropertyId.PaddingBottom,
        ["padding-left"] = PropertyId.PaddingLeft,
        ["border-top-width"] = PropertyId.BorderTopWidth,
        ["border-right-width"] = PropertyId.BorderRightWidth,
        ["border-bottom-width"] = PropertyId.BorderBottomWidth,
        ["border-left-width"] = PropertyId.BorderLeftWidth,
        ["border-top-style"] = PropertyId.BorderTopStyle,
        ["border-right-style"] = PropertyId.BorderRightStyle,
        ["border-bottom-style"] = PropertyId.BorderBottomStyle,
        ["border-left-style"] = PropertyId.BorderLeftStyle,
        ["border-top-color"] = PropertyId.BorderTopColor,
        ["border-right-color"] = PropertyId.BorderRightColor,
        ["border-bottom-color"] = PropertyId.BorderBottomColor,
        ["border-left-color"] = PropertyId.BorderLeftColor,
        ["border-top-left-radius"] = PropertyId.BorderTopLeftRadius,
        ["border-top-right-radius"] = PropertyId.BorderTopRightRadius,
        ["border-bottom-right-radius"] = PropertyId.BorderBottomRightRadius,
        ["border-bottom-left-radius"] = PropertyId.BorderBottomLeftRadius,
        ["font-family"] = PropertyId.FontFamily,
        ["font-size"] = PropertyId.FontSize,
        ["font-weight"] = PropertyId.FontWeight,
        ["font-style"] = PropertyId.FontStyle,
        ["line-height"] = PropertyId.LineHeight,
        ["color"] = PropertyId.Color,
        ["text-align"] = PropertyId.TextAlign,
        ["text-decoration-line"] = PropertyId.TextDecorationLine,
        ["text-decoration-color"] = PropertyId.TextDecorationColor,
        ["text-decoration-style"] = PropertyId.TextDecorationStyle,
        ["text-transform"] = PropertyId.TextTransform,
        ["text-indent"] = PropertyId.TextIndent,
        ["white-space-collapse"] = PropertyId.WhiteSpaceCollapse,
        ["text-wrap-mode"] = PropertyId.TextWrapMode,
        ["word-break"] = PropertyId.WordBreak,
        ["overflow-wrap"] = PropertyId.OverflowWrap,
        ["word-wrap"] = PropertyId.OverflowWrap,
        ["letter-spacing"] = PropertyId.LetterSpacing,
        ["word-spacing"] = PropertyId.WordSpacing,
        ["vertical-align"] = PropertyId.VerticalAlign,
        ["direction"] = PropertyId.Direction,
        ["unicode-bidi"] = PropertyId.UnicodeBidi,
        ["background-color"] = PropertyId.BackgroundColor,
        ["background-image"] = PropertyId.BackgroundImage,
        ["background-repeat"] = PropertyId.BackgroundRepeat,
        ["background-position-x"] = PropertyId.BackgroundPositionX,
        ["background-position-y"] = PropertyId.BackgroundPositionY,
        ["background-size"] = PropertyId.BackgroundSize,
        ["background-clip"] = PropertyId.BackgroundClip,
        ["background-origin"] = PropertyId.BackgroundOrigin,
        ["background-attachment"] = PropertyId.BackgroundAttachment,
        ["list-style-type"] = PropertyId.ListStyleType,
        ["list-style-position"] = PropertyId.ListStylePosition,
        ["list-style-image"] = PropertyId.ListStyleImage,
        ["counter-reset"] = PropertyId.CounterReset,
        ["counter-increment"] = PropertyId.CounterIncrement,
        ["counter-set"] = PropertyId.CounterSet,
        ["quotes"] = PropertyId.Quotes,
        ["flex-direction"] = PropertyId.FlexDirection,
        ["flex-wrap"] = PropertyId.FlexWrap,
        ["justify-content"] = PropertyId.JustifyContent,
        ["align-items"] = PropertyId.AlignItems,
        ["align-self"] = PropertyId.AlignSelf,
        ["align-content"] = PropertyId.AlignContent,
        ["flex-grow"] = PropertyId.FlexGrow,
        ["flex-shrink"] = PropertyId.FlexShrink,
        ["flex-basis"] = PropertyId.FlexBasis,
        ["order"] = PropertyId.Order,
        ["row-gap"] = PropertyId.RowGap,
        ["column-gap"] = PropertyId.ColumnGap,
        ["border-collapse"] = PropertyId.BorderCollapse,
        ["border-spacing"] = PropertyId.BorderSpacing,
        ["table-layout"] = PropertyId.TableLayout,
        ["caption-side"] = PropertyId.CaptionSide,
        ["empty-cells"] = PropertyId.EmptyCells,
        ["content"] = PropertyId.Content,
        ["object-fit"] = PropertyId.ObjectFit,
        ["box-shadow"] = PropertyId.BoxShadow,
        ["text-shadow"] = PropertyId.TextShadow,

        // Grid; AngleSharp expands grid, grid-template, grid-area, grid-row, grid-column and place-* into these.
        ["grid-template-columns"] = PropertyId.GridTemplateColumns,
        ["grid-template-rows"] = PropertyId.GridTemplateRows,
        ["grid-template-areas"] = PropertyId.GridTemplateAreas,
        ["grid-auto-columns"] = PropertyId.GridAutoColumns,
        ["grid-auto-rows"] = PropertyId.GridAutoRows,
        ["grid-auto-flow"] = PropertyId.GridAutoFlow,
        ["grid-row-start"] = PropertyId.GridRowStart,
        ["grid-row-end"] = PropertyId.GridRowEnd,
        ["grid-column-start"] = PropertyId.GridColumnStart,
        ["grid-column-end"] = PropertyId.GridColumnEnd,
        ["justify-items"] = PropertyId.JustifyItems,
        ["justify-self"] = PropertyId.JustifySelf,
        ["aspect-ratio"] = PropertyId.AspectRatio,
        ["object-position"] = PropertyId.ObjectPosition,
        ["text-overflow"] = PropertyId.TextOverflow,
        ["line-clamp"] = PropertyId.LineClamp,
        ["-webkit-line-clamp"] = PropertyId.WebkitLineClamp,
        ["-webkit-box-orient"] = PropertyId.WebkitBoxOrient,
        ["transform"] = PropertyId.Transform,
        ["transform-origin"] = PropertyId.TransformOrigin,
        ["translate"] = PropertyId.Translate,
        ["rotate"] = PropertyId.Rotate,
        ["scale"] = PropertyId.Scale,
        ["perspective"] = PropertyId.Perspective,
        ["perspective-origin"] = PropertyId.PerspectiveOrigin,
        ["transform-style"] = PropertyId.TransformStyle,
        ["backface-visibility"] = PropertyId.BackfaceVisibility,
        ["outline-width"] = PropertyId.OutlineWidth,
        ["outline-style"] = PropertyId.OutlineStyle,
        ["outline-color"] = PropertyId.OutlineColor,
        ["outline-offset"] = PropertyId.OutlineOffset,
        ["cursor"] = PropertyId.Cursor,
        ["font-stretch"] = PropertyId.FontStretch,
        ["font-variant-caps"] = PropertyId.FontVariantCaps,
        ["font-variant-numeric"] = PropertyId.FontVariantNumeric,
        ["font-variant-ligatures"] = PropertyId.FontVariantLigatures,
        ["font-feature-settings"] = PropertyId.FontFeatureSettings,
        ["font-kerning"] = PropertyId.FontKerning,
        ["appearance"] = PropertyId.Appearance,
        ["user-select"] = PropertyId.UserSelect,
        ["pointer-events"] = PropertyId.PointerEvents,
        ["container-type"] = PropertyId.ContainerType,
        ["container-name"] = PropertyId.ContainerName,
        ["fill"] = PropertyId.Fill,
        ["stroke"] = PropertyId.Stroke,
        ["stroke-width"] = PropertyId.StrokeWidth,
        ["stroke-linecap"] = PropertyId.StrokeLinecap,
        ["stroke-linejoin"] = PropertyId.StrokeLinejoin,
        ["stroke-dasharray"] = PropertyId.StrokeDasharray,
        ["fill-opacity"] = PropertyId.FillOpacity,
        ["stroke-opacity"] = PropertyId.StrokeOpacity,
        ["fill-rule"] = PropertyId.FillRule,
        ["column-count"] = PropertyId.ColumnCount,
        ["column-width"] = PropertyId.ColumnWidth,
        ["column-fill"] = PropertyId.ColumnFill,
        ["column-span"] = PropertyId.ColumnSpan,
        ["column-rule-width"] = PropertyId.ColumnRuleWidth,
        ["column-rule-style"] = PropertyId.ColumnRuleStyle,
        ["column-rule-color"] = PropertyId.ColumnRuleColor,
        ["break-before"] = PropertyId.BreakBefore,
        ["break-after"] = PropertyId.BreakAfter,
        ["break-inside"] = PropertyId.BreakInside,
        ["writing-mode"] = PropertyId.WritingMode,
        ["text-orientation"] = PropertyId.TextOrientation,
        ["margin-block-start"] = PropertyId.MarginBlockStart,
        ["margin-block-end"] = PropertyId.MarginBlockEnd,
        ["margin-inline-start"] = PropertyId.MarginInlineStart,
        ["margin-inline-end"] = PropertyId.MarginInlineEnd,
        ["padding-block-start"] = PropertyId.PaddingBlockStart,
        ["padding-block-end"] = PropertyId.PaddingBlockEnd,
        ["padding-inline-start"] = PropertyId.PaddingInlineStart,
        ["padding-inline-end"] = PropertyId.PaddingInlineEnd,
        ["inset-block-start"] = PropertyId.InsetBlockStart,
        ["inset-block-end"] = PropertyId.InsetBlockEnd,
        ["inset-inline-start"] = PropertyId.InsetInlineStart,
        ["inset-inline-end"] = PropertyId.InsetInlineEnd,
        ["inline-size"] = PropertyId.InlineSize,
        ["block-size"] = PropertyId.BlockSize,
        ["min-inline-size"] = PropertyId.MinInlineSize,
        ["min-block-size"] = PropertyId.MinBlockSize,
        ["max-inline-size"] = PropertyId.MaxInlineSize,
        ["max-block-size"] = PropertyId.MaxBlockSize,
    };

    // The flow-relative shorthands (CSS Logical Properties 1, §4): one value sets both longhands, two set start and end.
    private static readonly Dictionary<string, (PropertyId Start, PropertyId End)> LogicalShorthands = new(StringComparer.Ordinal)
    {
        ["margin-block"] = (PropertyId.MarginBlockStart, PropertyId.MarginBlockEnd),
        ["margin-inline"] = (PropertyId.MarginInlineStart, PropertyId.MarginInlineEnd),
        ["padding-block"] = (PropertyId.PaddingBlockStart, PropertyId.PaddingBlockEnd),
        ["padding-inline"] = (PropertyId.PaddingInlineStart, PropertyId.PaddingInlineEnd),
        ["inset-block"] = (PropertyId.InsetBlockStart, PropertyId.InsetBlockEnd),
        ["inset-inline"] = (PropertyId.InsetInlineStart, PropertyId.InsetInlineEnd),
        ["border-block-width"] = (PropertyId.BorderBlockStartWidth, PropertyId.BorderBlockEndWidth),
        ["border-inline-width"] = (PropertyId.BorderInlineStartWidth, PropertyId.BorderInlineEndWidth),
        ["border-block-style"] = (PropertyId.BorderBlockStartStyle, PropertyId.BorderBlockEndStyle),
        ["border-inline-style"] = (PropertyId.BorderInlineStartStyle, PropertyId.BorderInlineEndStyle),
        ["border-block-color"] = (PropertyId.BorderBlockStartColor, PropertyId.BorderBlockEndColor),
        ["border-inline-color"] = (PropertyId.BorderInlineStartColor, PropertyId.BorderInlineEndColor),
    };

    // The flow-relative border longhands (CSS Logical Properties 1, §4.6); their values parse as those of the top side.
    private static readonly Dictionary<string, PropertyId> LogicalBorderLonghands = new(StringComparer.Ordinal)
    {
        ["border-block-start-width"] = PropertyId.BorderBlockStartWidth,
        ["border-block-end-width"] = PropertyId.BorderBlockEndWidth,
        ["border-inline-start-width"] = PropertyId.BorderInlineStartWidth,
        ["border-inline-end-width"] = PropertyId.BorderInlineEndWidth,
        ["border-block-start-style"] = PropertyId.BorderBlockStartStyle,
        ["border-block-end-style"] = PropertyId.BorderBlockEndStyle,
        ["border-inline-start-style"] = PropertyId.BorderInlineStartStyle,
        ["border-inline-end-style"] = PropertyId.BorderInlineEndStyle,
        ["border-block-start-color"] = PropertyId.BorderBlockStartColor,
        ["border-block-end-color"] = PropertyId.BorderBlockEndColor,
        ["border-inline-start-color"] = PropertyId.BorderInlineStartColor,
        ["border-inline-end-color"] = PropertyId.BorderInlineEndColor,
    };

    // The flow-relative border shorthands: width, style and color of each side they set, in that order.
    private static readonly Dictionary<string, PropertyId[]> LogicalBorderShorthands = new(StringComparer.Ordinal)
    {
        ["border-block-start"] = [PropertyId.BorderBlockStartWidth, PropertyId.BorderBlockStartStyle, PropertyId.BorderBlockStartColor],
        ["border-block-end"] = [PropertyId.BorderBlockEndWidth, PropertyId.BorderBlockEndStyle, PropertyId.BorderBlockEndColor],
        ["border-inline-start"] = [PropertyId.BorderInlineStartWidth, PropertyId.BorderInlineStartStyle, PropertyId.BorderInlineStartColor],
        ["border-inline-end"] = [PropertyId.BorderInlineEndWidth, PropertyId.BorderInlineEndStyle, PropertyId.BorderInlineEndColor],
        ["border-block"] =
        [
            PropertyId.BorderBlockStartWidth, PropertyId.BorderBlockStartStyle, PropertyId.BorderBlockStartColor,
            PropertyId.BorderBlockEndWidth, PropertyId.BorderBlockEndStyle, PropertyId.BorderBlockEndColor,
        ],
        ["border-inline"] =
        [
            PropertyId.BorderInlineStartWidth, PropertyId.BorderInlineStartStyle, PropertyId.BorderInlineStartColor,
            PropertyId.BorderInlineEndWidth, PropertyId.BorderInlineEndStyle, PropertyId.BorderInlineEndColor,
        ],
    };

    private static readonly HashSet<string> BorderStyleKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset",
    };

    private static readonly HashSet<PropertyId> GridTrackProperties =
    [
        PropertyId.GridTemplateColumns, PropertyId.GridTemplateRows, PropertyId.GridAutoColumns, PropertyId.GridAutoRows,
    ];

    private static readonly HashSet<PropertyId> GridLineProperties =
    [
        PropertyId.GridRowStart, PropertyId.GridRowEnd, PropertyId.GridColumnStart, PropertyId.GridColumnEnd,
    ];

    // The longhands of the font-variant shorthand (CSS Fonts 4, 6.11), in the order it resets them.
    private static readonly PropertyId[] FontVariantLonghands =
        [PropertyId.FontVariantCaps, PropertyId.FontVariantNumeric, PropertyId.FontVariantLigatures];

    // Properties whose unitless numbers stay numbers; elsewhere a unitless 0 is the length 0px.
    private static readonly HashSet<PropertyId> NumberProperties =
    [
        PropertyId.Opacity, PropertyId.FlexGrow, PropertyId.FlexShrink, PropertyId.LineHeight, PropertyId.FontWeight,
        PropertyId.Scale, PropertyId.StrokeWidth, PropertyId.StrokeDasharray, PropertyId.FillOpacity, PropertyId.StrokeOpacity,
    ];

    // Background longhands with one value per layer (CSS Backgrounds 3, §3); background-repeat is combined in Map.
    private static readonly HashSet<PropertyId> LayerProperties =
    [
        PropertyId.BackgroundImage, PropertyId.BackgroundPositionX, PropertyId.BackgroundPositionY, PropertyId.BackgroundSize,
        PropertyId.BackgroundClip, PropertyId.BackgroundOrigin, PropertyId.BackgroundAttachment,
    ];

    private static readonly HashSet<PropertyId> LengthProperties =
    [
        PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left, PropertyId.Width, PropertyId.Height,
        PropertyId.MinWidth, PropertyId.MinHeight, PropertyId.MaxWidth, PropertyId.MaxHeight,
        PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft,
        PropertyId.PaddingTop, PropertyId.PaddingRight, PropertyId.PaddingBottom, PropertyId.PaddingLeft,
        PropertyId.BorderTopWidth, PropertyId.BorderRightWidth, PropertyId.BorderBottomWidth, PropertyId.BorderLeftWidth,
        PropertyId.FontSize, PropertyId.LineHeight, PropertyId.TextIndent, PropertyId.LetterSpacing, PropertyId.WordSpacing,
        PropertyId.VerticalAlign, PropertyId.FlexBasis, PropertyId.RowGap, PropertyId.ColumnGap,
        PropertyId.BorderTopLeftRadius, PropertyId.BorderTopRightRadius, PropertyId.BorderBottomRightRadius,
        PropertyId.BorderBottomLeftRadius, PropertyId.BackgroundPositionX, PropertyId.BackgroundPositionY,
        PropertyId.BorderSpacing,
        PropertyId.OutlineWidth, PropertyId.OutlineOffset, PropertyId.ColumnWidth, PropertyId.ColumnRuleWidth,
        PropertyId.ScrollPaddingTop, PropertyId.ScrollPaddingRight, PropertyId.ScrollPaddingBottom, PropertyId.ScrollPaddingLeft,
        PropertyId.ScrollMarginTop, PropertyId.ScrollMarginRight, PropertyId.ScrollMarginBottom, PropertyId.ScrollMarginLeft,
        PropertyId.MarginBlockStart, PropertyId.MarginBlockEnd, PropertyId.MarginInlineStart, PropertyId.MarginInlineEnd,
        PropertyId.PaddingBlockStart, PropertyId.PaddingBlockEnd, PropertyId.PaddingInlineStart, PropertyId.PaddingInlineEnd,
        PropertyId.InsetBlockStart, PropertyId.InsetBlockEnd, PropertyId.InsetInlineStart, PropertyId.InsetInlineEnd,
        PropertyId.InlineSize, PropertyId.BlockSize, PropertyId.MinInlineSize, PropertyId.MinBlockSize,
        PropertyId.MaxInlineSize, PropertyId.MaxBlockSize,
    ];

    public static DeclarationBlock Map(ICssStyleDeclaration style, Url baseUrl)
    {
        var result = new List<Declaration>();
        List<CustomPropertyDeclaration>? customProperties = null;
        string? repeatX = null, repeatY = null;
        var repeatImportant = false;
        foreach (var property in style)
        {
            if (UnresolvedDeclarations.IsCustomProperty(property.Name))
            {
                (customProperties ??= []).Add(UnresolvedDeclarations.Custom(property));
                continue;
            }

            var name = property.Name.ToLowerInvariant();
            var text = property.Value?.Trim() ?? string.Empty;
            if (UnresolvedDeclarations.Of(name, text, style, baseUrl) is { } unresolved)
            {
                AddUnresolved(result, name, unresolved, property.IsImportant);
                continue;
            }

            switch (name)
            {
                case "background-repeat-x" or "background-repeat-y":
                    if (name.EndsWith('x'))
                    {
                        repeatX = text;
                    }
                    else
                    {
                        repeatY = text;
                    }

                    repeatImportant = property.IsImportant;

                    // Added where it stands, so that a later background shorthand still overrides it.
                    if (repeatX is not null && repeatY is not null)
                    {
                        if (CombineRepeat(repeatX, repeatY) is { } repeat)
                        {
                            result.Add(new Declaration(PropertyId.BackgroundRepeat, repeat, repeatImportant));
                        }

                        repeatX = repeatY = null;
                    }

                    continue;
                case "white-space":
                    AddWhiteSpace(result, text, property.IsImportant);
                    continue;
                case "overflow":
                    AddOverflow(result, text, property.IsImportant);
                    continue;
                case "background":
                    AddBackground(result, text, property.IsImportant, baseUrl);
                    continue;
                case "font-variant":
                    AddFontVariant(result, text, property.IsImportant);
                    continue;
                case "list-style":
                    AddListStyle(result, text, property.IsImportant, baseUrl);
                    continue;
                case "container" or "container-type" or "container-name":
                    AddContainer(result, name, text, property.IsImportant);
                    continue;
                case "transition":
                    AddTransition(result, text, property.IsImportant);
                    continue;
                case "animation":
                    AddAnimation(result, text, property.IsImportant);
                    continue;
                case var shorthand when LogicalShorthands.TryGetValue(shorthand, out var longhands):
                    AddLogicalPair(result, longhands.Start, longhands.End, text, property.IsImportant, baseUrl);
                    continue;
                case var border when LogicalBorderShorthands.TryGetValue(border, out var borderLonghands):
                    AddLogicalBorder(result, borderLonghands, text, property.IsImportant, baseUrl);
                    continue;
                case var border when LogicalBorderLonghands.TryGetValue(border, out var borderId):
                    if (MapValue(ParseAs(borderId), text, null, baseUrl) is { } borderValue)
                    {
                        result.Add(new Declaration(borderId, borderValue, property.IsImportant));
                    }

                    continue;
            }

            if (AddMasking(result, name, text, property.IsImportant, baseUrl) || AddScroll(result, name, text, property.IsImportant, baseUrl))
            {
                continue;
            }

            if (AnimationProperties.TryGetValue(name, out var animationId))
            {
                if (MapAnimationLonghand(animationId, text) is { } animationValue)
                {
                    result.Add(new Declaration(animationId, animationValue, property.IsImportant));
                }

                continue;
            }

            if (Properties.TryGetValue(name, out var id) && MapValue(id, text, property.RawValue, baseUrl) is { } value)
            {
                result.Add(new Declaration(id, value, property.IsImportant));
            }
        }

        return customProperties is null ? new DeclarationBlock(result) : new DeclarationBlock(result) { CustomProperties = customProperties };
    }

    // A value with var() (#1144): every longhand the name stands for gets the unresolved value.
    private static void AddUnresolved(List<Declaration> result, string name, CssUnresolved value, bool important)
    {
        switch (name)
        {
            case "background-repeat-x" or "background-repeat-y":
                if (!result.Exists(d => d.Property == PropertyId.BackgroundRepeat && d.Value == value))
                {
                    result.Add(new Declaration(PropertyId.BackgroundRepeat, value, important));
                }

                break;
            case "font-variant":
                // Not expanded by AngleSharp (taken out of its declaration factory): every longhand of the shorthand.
                foreach (var longhand in FontVariantLonghands)
                {
                    result.Add(new Declaration(longhand, value, important));
                }

                break;
            case "background":
                // Not expanded by AngleSharp (BackgroundDeclarationFactory): every longhand of the shorthand.
                foreach (var longhand in (PropertyId[])[PropertyId.BackgroundColor, .. LayerProperties, PropertyId.BackgroundRepeat])
                {
                    result.Add(new Declaration(longhand, value, important));
                }

                break;
            case "transition":
                result.AddRange(TransitionLonghands.Select(longhand => new Declaration(longhand, value, important)));
                break;
            case "animation":
                result.AddRange(AnimationLonghands.Select(longhand => new Declaration(longhand, value, important)));
                break;
            case "list-style":
                result.Add(new Declaration(PropertyId.ListStyleType, value, important));
                result.Add(new Declaration(PropertyId.ListStylePosition, value, important));
                result.Add(new Declaration(PropertyId.ListStyleImage, value, important));
                break;
            case "mask" or "-webkit-mask":
                result.AddRange(MaskLonghands.Select(longhand => new Declaration(longhand, value, important)));
                break;
            case "mask-position" or "-webkit-mask-position":
                result.Add(new Declaration(PropertyId.MaskPositionX, value, important));
                result.Add(new Declaration(PropertyId.MaskPositionY, value, important));
                break;
            case "white-space":
                result.Add(new Declaration(PropertyId.WhiteSpaceCollapse, value, important));
                result.Add(new Declaration(PropertyId.TextWrapMode, value, important));
                break;
            case "overflow":
                result.Add(new Declaration(PropertyId.OverflowX, value, important));
                result.Add(new Declaration(PropertyId.OverflowY, value, important));
                break;
            case "container":
                result.Add(new Declaration(PropertyId.ContainerName, value, important));
                result.Add(new Declaration(PropertyId.ContainerType, value, important));
                break;
            case "scroll-behavior":
                result.Add(new Declaration(PropertyId.ScrollBehavior, value, important));
                break;
            case "scroll-snap-type":
                result.Add(new Declaration(PropertyId.ScrollSnapType, value, important));
                break;
            case "scroll-snap-align":
                result.Add(new Declaration(PropertyId.ScrollSnapAlign, value, important));
                break;
            case "scroll-snap-stop":
                result.Add(new Declaration(PropertyId.ScrollSnapStop, value, important));
                break;
            case var scrollBox when ScrollBoxProperties.TryGetValue(scrollBox, out var sides):
                result.AddRange(sides.Select(side => new Declaration(side, value, important)));
                break;
            case var shorthand when LogicalShorthands.TryGetValue(shorthand, out var pair):
                result.Add(new Declaration(pair.Start, value, important));
                result.Add(new Declaration(pair.End, value, important));
                break;
            case var border when LogicalBorderShorthands.TryGetValue(border, out var borderLonghands):
                result.AddRange(borderLonghands.Select(longhand => new Declaration(longhand, value, important)));
                break;
            case var border when LogicalBorderLonghands.TryGetValue(border, out var borderId):
                result.Add(new Declaration(borderId, value, important));
                break;
            default:
                if (Properties.TryGetValue(name, out var id) || AnimationProperties.TryGetValue(name, out id) || MaskProperties.TryGetValue(name, out id))
                {
                    result.Add(new Declaration(id, value, important));
                }

                break;
        }
    }

    private static CssValue? MapValue(PropertyId id, string text, ICssValue? raw, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            return wide;
        }

        // var() never reaches here from Map (it keeps such values unresolved); a substituted value has none left.
        if (UnresolvedDeclarations.Contains(text))
        {
            return null;
        }

        // A font shorthand without a stretch part leaves the longhand empty: it resets it to its initial value.
        if (text.Length == 0 && id == PropertyId.FontStretch)
        {
            return new CssWideKeyword(Css.WideKeyword.Initial);
        }

        if (LayerProperties.Contains(id))
        {
            return MapLayers(id, text, baseUrl);
        }

        if (GridTrackProperties.Contains(id) || GridLineProperties.Contains(id) || id == PropertyId.GridTemplateAreas)
        {
            return MapGrid(id, text);
        }

        // calc(), min(), max(), clamp() only where a length or percentage can stand (tickets #1125, #1145).
        if (CalcParser.IsMath(text) && !LengthProperties.Contains(id))
        {
            return null;
        }

        switch (id)
        {
            // CSS UI 4, §5.3: a UA that cannot invert uses currentcolor instead.
            case PropertyId.OutlineColor when text.Equals("invert", StringComparison.OrdinalIgnoreCase):
                return new CssKeyword(Keyword.CurrentColor);
            case PropertyId.Color or PropertyId.BackgroundColor or PropertyId.TextDecorationColor or PropertyId.OutlineColor
                or PropertyId.ColumnRuleColor or PropertyId.BorderTopColor or PropertyId.BorderRightColor or PropertyId.BorderBottomColor or PropertyId.BorderLeftColor:
                return MapColor(text, raw);
            case PropertyId.PointerEvents:
                // CSS UI 4 has auto and none; the SVG values (visiblePainted, fill, stroke, all, ...) are treated as auto.
                return text.ToLowerInvariant() switch
                {
                    "none" => new CssKeyword(Keyword.None),
                    "auto" or "visiblepainted" or "visiblefill" or "visiblestroke" or "visible" or "painted" or "fill" or "stroke"
                        or "all" or "bounding-box" => new CssKeyword(Keyword.Auto),
                    _ => null,
                };
            case PropertyId.Cursor:
                // Image cursors are not supported: url() entries are skipped and the mandatory fallback keyword is used.
                return MapKeyword(text.Split(',')[^1].Trim());
            case PropertyId.FontFamily:
                return MapFontFamily(text);
            case PropertyId.Fill or PropertyId.Stroke:
                return MapSvgPaint(text);
            case PropertyId.StrokeDasharray:
                // Commas and spaces both separate the dashes (SVG 2 §13.5.6).
                text = text.Replace(',', ' ');
                break;
            case PropertyId.Content:
                return MapContent(text);
            case PropertyId.CounterReset or PropertyId.CounterIncrement or PropertyId.CounterSet:
                return MapCounters(id, text);
            case PropertyId.Quotes:
                return MapQuotes(text);
            case PropertyId.ListStyleImage:
                return MapImage(text, baseUrl);
            case PropertyId.BoxShadow or PropertyId.TextShadow:
                return MapShadows(id, text, raw);
            case PropertyId.Width or PropertyId.Height or PropertyId.MinWidth or PropertyId.MinHeight or PropertyId.MaxWidth or PropertyId.MaxHeight
                when text.StartsWith("fit-content(", StringComparison.OrdinalIgnoreCase) && text.EndsWith(')'):
                return MapToken(id, text[12..^1].Trim()) is CssLength limit ? new CssFitContent(limit) : null;
            case PropertyId.AspectRatio:
                return MapAspectRatio(text);
            case PropertyId.Transform:
                return MapTransform(text);
            case PropertyId.Filter or PropertyId.BackdropFilter:
                return MapFilter(text);
            case PropertyId.MixBlendMode:
                return MapKeyword(text) is { Value: Keyword.Normal or (>= Keyword.Multiply and <= Keyword.Luminosity) } blend ? blend : null;
            case PropertyId.Isolation:
                return MapKeyword(text) is { Value: Keyword.Auto or Keyword.Isolate } isolation ? isolation : null;
            case PropertyId.Rotate:
                return MapRotate(text);
            case PropertyId.Translate when text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y, var z]:
                // The third value is the z component, a length (CSS Transforms 2, §4).
                return MapTransformArgument(x) is { } tx && IsLengthPercentage(tx) && MapTransformArgument(y) is { } ty && IsLengthPercentage(ty)
                    && MapTransformArgument(z) is { } tz && IsLength(tz)
                    ? new CssList([tx, ty, tz], ListSeparator.Space)
                    : null;
            case PropertyId.Scale when text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var x, var y, var z]:
                return MapTransformArgument(x) is { } sx && IsScale(sx) && MapTransformArgument(y) is { } sy && IsScale(sy)
                    && MapTransformArgument(z) is { } sz && IsScale(sz)
                    ? new CssList([sx, sy, sz], ListSeparator.Space)
                    : null;
            case PropertyId.Translate or PropertyId.Scale when text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 3:
                return null;
            case PropertyId.Perspective:
                return MapKeyword(text) is { Value: Keyword.None } noPerspective ? noPerspective
                    : MapTransformArgument(text) is { } distance && IsLength(distance) && distance is not CssLength { Value: < 0 } ? distance : null;
            case PropertyId.TransformStyle:
                return MapKeyword(text) is { Value: Keyword.Flat or Keyword.Preserve3D } style ? style : null;
            case PropertyId.BackfaceVisibility:
                return MapKeyword(text) is { Value: Keyword.Visible or Keyword.Hidden } visibility ? visibility : null;
            case PropertyId.FontFeatureSettings:
                return MapFeatureSettings(text);
            // The legacy display values of WebKit exist only with their prefix (ticket #1291).
            case PropertyId.Display when text.StartsWith('-'):
                return text.ToLowerInvariant() switch
                {
                    "-webkit-box" => new CssKeyword(Keyword.WebkitBox),
                    "-webkit-inline-box" => new CssKeyword(Keyword.WebkitInlineBox),
                    _ => null,
                };
            case PropertyId.Display when MapKeyword(text) is { Value: Keyword.WebkitBox or Keyword.WebkitInlineBox }:
                return null;
            case PropertyId.LineClamp or PropertyId.WebkitLineClamp:
                // none | <integer [1,∞]> (CSS Overflow 4 §4.3, only the integer form of the shorthand).
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var lines)
                    ? lines > 0 ? new CssInteger(lines) : null
                    : MapKeyword(text) is { Value: Keyword.None } noClamp ? noClamp : null;
            case PropertyId.WebkitBoxOrient:
                return MapKeyword(text) is { Value: Keyword.Vertical or Keyword.Horizontal } orient ? orient : null;
            case PropertyId.ColumnCount:
                // A positive integer or auto (CSS Multicol 1, 3.2).
                return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                    ? count > 0 ? new CssInteger(count) : null
                    : MapKeyword(text) is { Value: Keyword.Auto } countAuto ? countAuto : null;
            case PropertyId.ColumnWidth when MapKeyword(text) is { } columnWidthKeyword:
                return columnWidthKeyword.Value == Keyword.Auto ? columnWidthKeyword : null;
            case PropertyId.ColumnFill:
                return MapKeyword(text) is { Value: Keyword.Auto or Keyword.Balance or Keyword.BalanceAll } fill ? fill : null;
            case PropertyId.ColumnSpan:
                return MapKeyword(text) is { Value: Keyword.None or Keyword.All } span ? span : null;
            case PropertyId.BreakBefore or PropertyId.BreakAfter:
                return MapKeyword(text) is { Value: Keyword.Auto or Keyword.Avoid or Keyword.AvoidPage or Keyword.Page or Keyword.Left
                    or Keyword.Right or Keyword.Recto or Keyword.Verso or Keyword.AvoidColumn or Keyword.Column } breakBetween ? breakBetween : null;
            case PropertyId.BreakInside:
                return MapKeyword(text) is { Value: Keyword.Auto or Keyword.Avoid or Keyword.AvoidPage or Keyword.AvoidColumn } breakInside ? breakInside : null;
            case PropertyId.ZIndex or PropertyId.Order:
                return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                    ? new CssInteger(integer)
                    : MapKeyword(text);
        }

        var tokens = SplitTopLevel(text);
        if (tokens.Count == 1)
        {
            return MapToken(id, tokens[0]);
        }

        var items = new List<CssValue>(tokens.Count);
        foreach (var token in tokens)
        {
            if (MapToken(id, token) is not { } item)
            {
                return null;
            }

            items.Add(item);
        }

        return new CssList(items, ListSeparator.Space);
    }

    /// <summary>A length token (media feature values); null if the text is not a length.</summary>
    public static CssLength? MapLength(string text) => MapToken(PropertyId.Width, text) as CssLength;

    private static CssValue? MapToken(PropertyId id, string token)
    {
        if (token.Contains('(', StringComparison.Ordinal))
        {
            return CalcParser.Parse(token, MapLength);
        }

        if (TryParseDimension(token, out var number, out var unit))
        {
            if (unit.Length == 0)
            {
                return NumberProperties.Contains(id) ? new CssNumber(number) : number == 0 ? new CssLength(0, LengthUnit.Px) : null;
            }

            if (unit == "%")
            {
                return new CssPercentage(number);
            }

            return LengthUnitOf(unit) is { } lengthUnit ? new CssLength(number, lengthUnit) : null;
        }

        return MapKeyword(token);
    }

    // The grid properties. The grid shorthand leaves the longhands it resets empty: they take their initial value.
    private static CssValue? MapGrid(PropertyId id, string text)
    {
        if (text.Length == 0)
        {
            return new CssWideKeyword(Css.WideKeyword.Initial);
        }

        if (id == PropertyId.GridTemplateAreas)
        {
            return MapKeyword(text) is CssKeyword { Value: Keyword.None } none ? none : MapAreaStrings(text);
        }

        if (GridLineProperties.Contains(id))
        {
            return MapGridLine(text);
        }

        return text.Contains("calc(", StringComparison.OrdinalIgnoreCase) ? null : MapTrackList(text);
    }

    // "a a" "b c": the strings as CssString items.
    private static CssValue? MapAreaStrings(string text)
    {
        var items = new List<CssValue>();
        var rest = text.AsSpan().Trim();
        while (rest.Length > 0)
        {
            var quote = rest[0];
            if (quote is not ('"' or '\''))
            {
                return null;
            }

            var end = rest[1..].IndexOf(quote);
            if (end < 0)
            {
                return null;
            }

            items.Add(new CssString(rest.Slice(1, end).ToString()));
            rest = rest[(end + 2)..].TrimStart();
        }

        return items.Count == 1 ? items[0] : new CssList(items, ListSeparator.Space);
    }

    // auto | <integer> | <custom-ident> | span, each as one item: span 2 name is [span, 2, name].
    private static CssValue? MapGridLine(string text)
    {
        var items = new List<CssValue>();
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                items.Add(new CssInteger(number));
            }
            else if (token.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new CssKeyword(Keyword.Auto));
            }
            else if (token.Equals("span", StringComparison.OrdinalIgnoreCase))
            {
                items.Add(new CssKeyword(Keyword.Span));
            }
            else if (IsIdent(token))
            {
                items.Add(new CssCustomIdent(token));
            }
            else
            {
                return null;
            }
        }

        return items.Count switch
        {
            0 => null,
            1 => items[0],
            _ => new CssList(items, ListSeparator.Space),
        };
    }

    // A track list: sizes, [names], minmax(...) and repeat(...) separated by spaces; none and auto as keywords.
    private static CssValue? MapTrackList(string text)
    {
        var items = new List<CssValue>();
        foreach (var part in SplitTopLevel(text, ' '))
        {
            if (MapTrackItem(part) is not { } item)
            {
                return null;
            }

            items.Add(item);
        }

        return items.Count switch
        {
            0 => null,
            1 => items[0],
            _ => new CssList(items, ListSeparator.Space),
        };
    }

    private static CssValue? MapTrackItem(string token)
    {
        if (token.StartsWith('[') && token.EndsWith(']'))
        {
            var names = token[1..^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return names.All(IsIdent) ? new CssLineNames(names) : null;
        }

        var open = token.IndexOf('(', StringComparison.Ordinal);
        if (open > 0 && token.EndsWith(')'))
        {
            var name = token[..open].ToLowerInvariant();
            if (name is not ("minmax" or "repeat"))
            {
                return null;
            }

            var arguments = new List<CssValue>();
            foreach (var argument in SplitTopLevel(token[(open + 1)..^1], ','))
            {
                if (MapTrackList(argument) is not { } value)
                {
                    return null;
                }

                arguments.Add(value);
            }

            return new CssFunction(name, arguments);
        }

        if (TryParseDimension(token, out var number, out var unit) && unit == "fr")
        {
            return number >= 0 ? new CssFlex(number) : null;
        }

        if (int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var integer))
        {
            // The repetition count of repeat(); a plain 0 elsewhere is the length 0px, which the computer accepts too.
            return new CssInteger(integer);
        }

        return MapToken(PropertyId.Width, token);
    }

    // Splits at the separator outside parentheses and brackets; the parts are trimmed and never empty.
    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : separator;
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                var part = text[start..i].Trim();
                if (part.Length > 0)
                {
                    parts.Add(part);
                }

                start = i + 1;
            }
        }

        return parts;
    }

    private static bool IsIdent(string token) =>
        token.Length > 0 && (char.IsAsciiLetter(token[0]) || token[0] is '_' or '-' && token.Length > 1 && !char.IsAsciiDigit(token[1]))
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // Splits at spaces outside parentheses, so "calc(10% + 2px) 4px" is two tokens.
    private static List<string> SplitTopLevel(string text)
    {
        var tokens = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != ' ')
            {
                depth += text[i] == '(' ? 1 : text[i] == ')' ? -1 : 0;
                continue;
            }

            if (i < text.Length && depth > 0)
            {
                continue;
            }

            if (i > start)
            {
                tokens.Add(text[start..i]);
            }

            start = i + 1;
        }

        return tokens;
    }

    private static CssValue? MapColor(string text, ICssValue? raw)
    {
        if (text.Equals("currentcolor", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.CurrentColor);
        }

        // Without AngleSharp's value (the flow-relative border properties, which it does not know) the text is parsed.
        return raw is AsColor color ? new CssColorValue(new Color(color.R, color.G, color.B, color.A))
            : raw is null ? GradientParser.ParseColor(text)
            : null;
    }

    // fill and stroke (SVG 2 §13.2): AngleSharp does not know them, so the color is parsed from the text. url(#id) keeps
    // only the fragment (paint servers are elements of the same document); its fallback is dropped.
    private static CssValue? MapSvgPaint(string text)
    {
        if (text.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            var end = text.IndexOf(')', StringComparison.Ordinal);
            var reference = end < 0 ? string.Empty : text[4..end].Trim().Trim('"', '\'').Trim();
            // The parser may hand the URL over resolved against the document; only the fragment counts.
            var hash = reference.IndexOf('#', StringComparison.Ordinal);
            return hash >= 0 && hash < reference.Length - 1 ? new CssFunction("url", [new CssString(reference[(hash + 1)..])]) : null;
        }

        return MapKeyword(text) is { Value: Keyword.None } none ? none : GradientParser.ParseColor(text);
    }

    private static CssValue? MapFontFamily(string text)
    {
        var items = new List<CssValue>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Unquote(part) is { } quoted)
            {
                items.Add(new CssString(quoted));
            }
            else if (MapKeyword(part) is CssKeyword { Value: Keyword.Serif or Keyword.SansSerif or Keyword.Monospace or Keyword.Cursive or Keyword.Fantasy or Keyword.SystemUi } generic)
            {
                items.Add(generic);
            }
            else
            {
                items.Add(new CssCustomIdent(part));
            }
        }

        return items.Count == 0 ? null : new CssList(items, ListSeparator.Comma);
    }

    /// <summary>A comma-separated layer list; one invalid layer drops the declaration.</summary>
    private static CssValue? MapLayers(PropertyId id, string text, Url baseUrl)
    {
        var layers = GradientParser.Split(text, ',');
        var items = new List<CssValue>(layers.Count);
        foreach (var layer in layers)
        {
            CssValue? item;
            if (id == PropertyId.BackgroundImage)
            {
                item = MapImage(layer, baseUrl);
            }
            else if (layer.Contains("calc(", StringComparison.OrdinalIgnoreCase))
            {
                item = null;
            }
            else
            {
                var tokens = layer.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var mapped = tokens.Select(token => MapToken(id, token)).ToList();
                item = mapped.Contains(null) ? null : mapped.Count == 1 ? mapped[0] : new CssList(mapped!, ListSeparator.Space);
            }

            if (item is null)
            {
                return null;
            }

            items.Add(item);
        }

        return items.Count switch
        {
            0 => null,
            1 => items[0],
            _ => new CssList(items, ListSeparator.Comma),
        };
    }

    private static CssValue? MapImage(string text, Url baseUrl)
    {
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        if (text.Contains("gradient(", StringComparison.OrdinalIgnoreCase))
        {
            return GradientParser.Parse(text);
        }

        if (!text.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !text.EndsWith(')'))
        {
            return null;
        }

        var inner = text[4..^1].Trim();
        var href = Unquote(inner) ?? inner;
        return Url.TryParse(href, baseUrl, out var url) && url is not null ? new CssUrl(url) : null;
    }

    /// <summary>
    /// box-shadow and text-shadow: none, or a comma list of shadows, each a space list of an optional inset keyword,
    /// two to four lengths (x, y, blur, spread) and the colour (currentcolor where the colour is missing).
    /// </summary>
    private static CssValue? MapShadows(PropertyId id, string text, ICssValue? raw)
    {
        if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        if (raw is not IEnumerable<ICssValue> list)
        {
            return null;
        }

        var shadows = new List<CssValue>();
        foreach (var item in list)
        {
            if (item is not AsShadow shadow || MapShadow(id, shadow) is not { } mapped)
            {
                return null;
            }

            shadows.Add(mapped);
        }

        return shadows.Count == 0 ? null : new CssList(shadows, ListSeparator.Comma);
    }

    private static CssList? MapShadow(PropertyId id, AsShadow shadow)
    {
        // text-shadow has neither spread nor inset (CSS Text Decoration 3, §4).
        if (id == PropertyId.TextShadow && (shadow.IsInset || shadow.SpreadRadius is not null))
        {
            return null;
        }

        var items = new List<CssValue>(6);
        if (shadow.IsInset)
        {
            items.Add(new CssKeyword(Keyword.Inset));
        }

        foreach (var length in new[] { shadow.OffsetX, shadow.OffsetY, shadow.BlurRadius, shadow.SpreadRadius })
        {
            if (length is null)
            {
                continue;
            }

            if (MapToken(PropertyId.Width, length.CssText) is not CssLength mapped)
            {
                return null;
            }

            items.Add(mapped);
        }

        // AngleSharp serializes a given colour as rgba(); currentcolor and a missing colour both mean currentcolor.
        items.Add(shadow.CssText.Contains("rgba(", StringComparison.OrdinalIgnoreCase) && shadow.Color is AsColor color
            ? new CssColorValue(new Color(color.R, color.G, color.B, color.A))
            : new CssKeyword(Keyword.CurrentColor));
        return new CssList(items, ListSeparator.Space);
    }

    // aspect-ratio: auto | <ratio> | auto <ratio>; a ratio is CssList [width, height] with the slash separator.
    private static CssValue? MapAspectRatio(string text)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var auto = tokens.Length > 0 && tokens[0].Equals("auto", StringComparison.OrdinalIgnoreCase);
        var ratioText = auto ? string.Join(string.Empty, tokens[1..]) : string.Join(string.Empty, tokens);
        if (ratioText.Length == 0)
        {
            return auto ? new CssKeyword(Keyword.Auto) : null;
        }

        var parts = ratioText.Split('/');
        if (parts.Length > 2 || !TryParseNumber(parts[0], out var width))
        {
            return null;
        }

        var height = 1f;
        if (parts.Length == 2 && !TryParseNumber(parts[1], out height))
        {
            return null;
        }

        if (width < 0 || height < 0)
        {
            return null;
        }

        var ratio = new CssList([new CssNumber(width), new CssNumber(height)], ListSeparator.Slash);
        return auto ? new CssList([new CssKeyword(Keyword.Auto), ratio], ListSeparator.Space) : ratio;
    }

    private static bool TryParseNumber(string text, out float number) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number);

    /// <summary>
    /// rotate (CSS Transforms 2, §4): none, an angle, or an axis (x, y, z or three numbers) with an angle in either order. An
    /// axis becomes a space-separated <see cref="CssList"/> of three numbers and the angle.
    /// </summary>
    private static CssValue? MapRotate(string text)
    {
        if (MapKeyword(text) is { Value: Keyword.None } none)
        {
            return none;
        }

        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens is [var single])
        {
            return MapTransformArgument(single) is { } angle && IsAngle(angle) ? angle : null;
        }

        // The angle comes first or last; the rest is the axis.
        var angleFirst = MapTransformArgument(tokens[0]) is CssAngle;
        var angleToken = angleFirst ? tokens[0] : tokens[^1];
        var axis = angleFirst ? tokens[1..] : tokens[..^1];
        if (MapTransformArgument(angleToken) is not { } rotation || !IsAngle(rotation))
        {
            return null;
        }

        CssValue[]? numbers = axis switch
        {
            [var name] => name.ToLowerInvariant() switch
            {
                "x" => [new CssNumber(1), new CssNumber(0), new CssNumber(0)],
                "y" => [new CssNumber(0), new CssNumber(1), new CssNumber(0)],
                "z" => [new CssNumber(0), new CssNumber(0), new CssNumber(1)],
                _ => null,
            },
            [_, _, _] when axis.Select(MapTransformArgument).OfType<CssNumber>().ToArray() is { Length: 3 } values => values,
            _ => null,
        };
        return numbers is null ? null : new CssList([.. numbers, rotation], ListSeparator.Space);
    }

    /// <summary>
    /// transform: none, or a list of the transform functions (CSS Transforms 1, §12 and 2, §12), each a
    /// <see cref="CssFunction"/> with its arguments; one function stands alone, several form a space-separated
    /// <see cref="CssList"/>. Unknown functions and wrong arguments drop the declaration.
    /// </summary>
    private static CssValue? MapTransform(string text)
    {
        if (MapKeyword(text) is { Value: Keyword.None } none)
        {
            return none;
        }

        var functions = new List<CssValue>();
        var rest = text.Trim();
        while (rest.Length > 0)
        {
            var open = rest.IndexOf('(', StringComparison.Ordinal);
            var close = rest.IndexOf(')', StringComparison.Ordinal);
            if (open <= 0 || close < open)
            {
                return null;
            }

            var name = rest[..open].Trim().ToLowerInvariant();
            var arguments = new List<CssValue>();
            foreach (var part in rest[(open + 1)..close].Split(',', StringSplitOptions.TrimEntries))
            {
                var argument = name == "perspective" && part.Equals("none", StringComparison.OrdinalIgnoreCase)
                    ? new CssKeyword(Keyword.None)
                    : MapTransformArgument(part);
                if (argument is null)
                {
                    return null;
                }

                arguments.Add(argument);
            }

            if (!IsValidTransform(name, arguments))
            {
                return null;
            }

            functions.Add(new CssFunction(name, arguments));
            rest = rest[(close + 1)..].TrimStart();
        }

        return functions.Count switch
        {
            0 => null,
            1 => functions[0],
            _ => new CssList(functions, ListSeparator.Space),
        };
    }

    /// <summary>
    /// filter and backdrop-filter: none, or a list of the filter functions (Filter Effects 1, §13), each a
    /// <see cref="CssFunction"/>; one function stands alone, several form a space-separated <see cref="CssList"/>. The amount
    /// functions take a number or percentage (missing: the default of the function), hue-rotate an angle, blur a length;
    /// drop-shadow's arguments are two or three lengths and the colour (currentcolor where it is missing). A url() reference
    /// (SVG filter elements are not supported) makes the whole value none. Wrong arguments drop the declaration.
    /// </summary>
    private static CssValue? MapFilter(string text)
    {
        if (MapKeyword(text) is { Value: Keyword.None } none)
        {
            return none;
        }

        var functions = new List<CssValue>();
        var url = false;
        foreach (var token in SplitTopLevel(text))
        {
            var open = token.IndexOf('(', StringComparison.Ordinal);
            if (open <= 0 || !token.EndsWith(')'))
            {
                return null;
            }

            var name = token[..open].Trim().ToLowerInvariant();
            var inner = token[(open + 1)..^1].Trim();
            if (name == "url")
            {
                url = true;
                continue;
            }

            if (MapFilterFunction(name, inner) is not { } function)
            {
                return null;
            }

            functions.Add(function);
        }

        if (url)
        {
            return new CssKeyword(Keyword.None);
        }

        return functions.Count switch
        {
            0 => null,
            1 => functions[0],
            _ => new CssList(functions, ListSeparator.Space),
        };
    }

    private static CssFunction? MapFilterFunction(string name, string inner)
    {
        switch (name)
        {
            case "blur":
                if (inner.Length == 0)
                {
                    return new CssFunction(name, [new CssLength(0, LengthUnit.Px)]);
                }

                return MapToken(PropertyId.Width, inner) is CssLength { Value: >= 0 } radius ? new CssFunction(name, [radius]) : null;
            case "hue-rotate":
                if (inner.Length == 0)
                {
                    return new CssFunction(name, [new CssAngle(0, AngleUnit.Deg)]);
                }

                return MapTransformArgument(inner) is { } angle && IsAngle(angle) ? new CssFunction(name, [angle]) : null;
            case "brightness" or "contrast" or "grayscale" or "invert" or "opacity" or "saturate" or "sepia":
                if (inner.Length == 0)
                {
                    return new CssFunction(name, [new CssNumber(1)]);
                }

                return MapTransformArgument(inner) is { } amount and (CssNumber { Value: >= 0 } or CssPercentage { Value: >= 0 })
                    ? new CssFunction(name, [amount])
                    : null;
            case "drop-shadow":
                return MapDropShadow(inner);
            default:
                return null;
        }
    }

    // drop-shadow(<color>? && <length>{2,3}): the lengths in order, then the colour.
    private static CssFunction? MapDropShadow(string inner)
    {
        var lengths = new List<CssValue>(3);
        CssValue? color = null;
        var lengthsBeforeColor = 0;
        foreach (var token in SplitTopLevel(inner))
        {
            if (MapToken(PropertyId.Width, token) is CssLength length)
            {
                // The lengths stand together: none after the colour once lengths came before it.
                if (color is not null && lengthsBeforeColor > 0)
                {
                    return null;
                }

                lengths.Add(length);
            }
            else if (color is null && GradientParser.ParseColor(token) is { } parsed)
            {
                color = parsed;
                lengthsBeforeColor = lengths.Count;
            }
            else
            {
                return null;
            }
        }

        if (lengths.Count is < 2 or > 3 || lengths is [_, _, CssLength { Value: < 0 }])
        {
            return null;
        }

        return new CssFunction("drop-shadow", [.. lengths, color ?? new CssKeyword(Keyword.CurrentColor)]);
    }

    private static CssValue? MapTransformArgument(string token)
    {
        if (!TryParseDimension(token, out var number, out var unit))
        {
            return null;
        }

        return unit switch
        {
            "" => new CssNumber(number),
            "%" => new CssPercentage(number),
            "deg" => new CssAngle(number, AngleUnit.Deg),
            "rad" => new CssAngle(number, AngleUnit.Rad),
            "grad" => new CssAngle(number, AngleUnit.Grad),
            "turn" => new CssAngle(number, AngleUnit.Turn),
            _ => LengthUnitOf(unit) is { } lengthUnit ? new CssLength(number, lengthUnit) : null,
        };
    }

    private static bool IsValidTransform(string name, List<CssValue> arguments) => name switch
    {
        "translate" => arguments.Count is 1 or 2 && arguments.TrueForAll(IsLengthPercentage),
        "translatex" or "translatey" => arguments is [var length] && IsLengthPercentage(length),
        "scale" => arguments.Count is 1 or 2 && arguments.TrueForAll(IsScale),
        "scalex" or "scaley" => arguments is [var factor] && IsScale(factor),
        "rotate" or "skewx" or "skewy" => arguments is [var angle] && IsAngle(angle),
        "skew" => arguments.Count is 1 or 2 && arguments.TrueForAll(IsAngle),
        "matrix" => arguments.Count == 6 && arguments.TrueForAll(a => a is CssNumber),
        "translate3d" => arguments is [var x, var y, var z] && IsLengthPercentage(x) && IsLengthPercentage(y) && IsLength(z),
        "translatez" => arguments is [var z] && IsLength(z),
        "scale3d" => arguments.Count == 3 && arguments.TrueForAll(IsScale),
        "scalez" => arguments is [var factor] && IsScale(factor),
        "rotate3d" => arguments is [CssNumber, CssNumber, CssNumber, var angle] && IsAngle(angle),
        "rotatex" or "rotatey" or "rotatez" => arguments is [var angle] && IsAngle(angle),
        "perspective" => arguments is [var distance] && (distance is CssKeyword { Value: Keyword.None } || (IsLength(distance) && distance is not CssLength { Value: < 0 })),
        "matrix3d" => arguments.Count == 16 && arguments.TrueForAll(a => a is CssNumber),
        _ => false,
    };

    // A length (no percentage) for the z components and perspective; a unitless zero counts.
    private static bool IsLength(CssValue value) => value is CssLength or CssNumber { Value: 0 };

    // A unitless zero is a valid length and a valid angle (CSS Values 4, §5.1.1 and §7.1).
    private static bool IsLengthPercentage(CssValue value) => value is CssLength or CssPercentage or CssNumber { Value: 0 };

    private static bool IsAngle(CssValue value) => value is CssAngle or CssNumber { Value: 0 };

    private static bool IsScale(CssValue value) => value is CssNumber or CssPercentage;

    /// <summary>
    /// font-feature-settings: normal, or a comma list of a quoted four-letter tag with an optional value (on, off or an
    /// integer; 1 without one). Each item is a space list of the tag string and its integer value.
    /// </summary>
    private static CssValue? MapFeatureSettings(string text)
    {
        if (text.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.Normal);
        }

        var items = new List<CssValue>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tokens = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length is < 1 or > 2 || Unquote(tokens[0]) is not { Length: 4 } tag || !tag.All(c => c is >= ' ' and <= '~'))
            {
                return null;
            }

            int? value = tokens.Length == 1 ? 1 : tokens[1].ToLowerInvariant() switch
            {
                "on" => 1,
                "off" => 0,
                var number => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var integer) ? integer : null,
            };
            if (value is null)
            {
                return null;
            }

            items.Add(new CssList([new CssString(tag), new CssInteger(value.Value)], ListSeparator.Space));
        }

        return items.Count == 0 ? null : new CssList(items, ListSeparator.Comma);
    }

    /// <summary>
    /// The font-variant shorthand (CSS Fonts 4): normal or none, or keywords of font-variant-caps, -numeric and
    /// -ligatures. Every longhand it does not name is reset to normal; an empty value (from the font shorthand) resets all.
    /// </summary>
    private static void AddFontVariant(List<Declaration> result, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            foreach (var longhand in FontVariantLonghands)
            {
                result.Add(new Declaration(longhand, wide, important));
            }

            return;
        }

        var normal = new CssKeyword(Keyword.Normal);
        if (text.Length == 0 || text.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var longhand in FontVariantLonghands)
            {
                result.Add(new Declaration(longhand, normal, important));
            }

            return;
        }

        if (text.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            result.Add(new Declaration(PropertyId.FontVariantCaps, normal, important));
            result.Add(new Declaration(PropertyId.FontVariantNumeric, normal, important));
            result.Add(new Declaration(PropertyId.FontVariantLigatures, new CssKeyword(Keyword.None), important));
            return;
        }

        CssKeyword? caps = null;
        var numeric = new List<CssValue>();
        var ligatures = new List<CssValue>();
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (MapKeyword(token))
            {
                case { Value: Keyword.SmallCaps or Keyword.AllSmallCaps or Keyword.PetiteCaps or Keyword.AllPetiteCaps
                    or Keyword.Unicase or Keyword.TitlingCaps } keyword when caps is null:
                    caps = keyword;
                    break;
                case { Value: Keyword.LiningNums or Keyword.OldstyleNums or Keyword.ProportionalNums or Keyword.TabularNums
                    or Keyword.DiagonalFractions or Keyword.StackedFractions or Keyword.Ordinal or Keyword.SlashedZero } keyword:
                    numeric.Add(keyword);
                    break;
                case { Value: Keyword.CommonLigatures or Keyword.NoCommonLigatures or Keyword.DiscretionaryLigatures
                    or Keyword.NoDiscretionaryLigatures or Keyword.HistoricalLigatures or Keyword.NoHistoricalLigatures
                    or Keyword.Contextual or Keyword.NoContextual } keyword:
                    ligatures.Add(keyword);
                    break;
                default:
                    // Other font-variant longhands (east-asian, position, alternates) are not supported: drop the declaration.
                    return;
            }
        }

        result.Add(new Declaration(PropertyId.FontVariantCaps, caps ?? normal, important));
        result.Add(new Declaration(PropertyId.FontVariantNumeric, Group(numeric), important));
        result.Add(new Declaration(PropertyId.FontVariantLigatures, Group(ligatures), important));

        CssValue Group(List<CssValue> items) => items.Count switch
        {
            0 => normal,
            1 => items[0],
            _ => new CssList(items, ListSeparator.Space),
        };
    }

    private static void AddWhiteSpace(List<Declaration> result, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.Add(new Declaration(PropertyId.WhiteSpaceCollapse, wide, important));
            result.Add(new Declaration(PropertyId.TextWrapMode, wide, important));
            return;
        }

        // CSS Text 4: white-space is the shorthand of white-space-collapse and text-wrap-mode.
        (Keyword Collapse, Keyword Wrap)? pair = text.ToLowerInvariant() switch
        {
            "normal" => (Keyword.Collapse, Keyword.Wrap),
            "pre" => (Keyword.Preserve, Keyword.Nowrap),
            "nowrap" => (Keyword.Collapse, Keyword.Nowrap),
            "pre-wrap" => (Keyword.Preserve, Keyword.Wrap),
            "pre-line" => (Keyword.PreserveBreaks, Keyword.Wrap),
            "break-spaces" => (Keyword.BreakSpaces, Keyword.Wrap),
            _ => null,
        };
        if (pair is { } p)
        {
            result.Add(new Declaration(PropertyId.WhiteSpaceCollapse, new CssKeyword(p.Collapse), important));
            result.Add(new Declaration(PropertyId.TextWrapMode, new CssKeyword(p.Wrap), important));
        }
    }

    // container-type: normal | size | inline-size; container-name: none | <custom-ident>+; the shorthand container:
    // <container-name> [ / <container-type> ]? (CSS Conditional 5, 6.2-6.4).
    private static void AddContainer(List<Declaration> result, string name, string text, bool important)
    {
        if (WideKeyword(text) is { } wide)
        {
            if (name is "container" or "container-name")
            {
                result.Add(new Declaration(PropertyId.ContainerName, wide, important));
            }

            if (name is "container" or "container-type")
            {
                result.Add(new Declaration(PropertyId.ContainerType, wide, important));
            }

            return;
        }

        var (names, type) = name switch
        {
            "container-type" => ((CssValue?)null, ContainerTypeOf(text)),
            "container-name" => (ContainerNamesOf(text), null),
            _ => text.IndexOf('/', StringComparison.Ordinal) is var slash and >= 0
                ? (ContainerNamesOf(text[..slash]), ContainerTypeOf(text[(slash + 1)..]))
                : (ContainerNamesOf(text), new CssCustomIdent("normal")),
        };
        if ((name == "container" && (names is null || type is null)) || (names is null && type is null))
        {
            return;
        }

        if (names is not null)
        {
            result.Add(new Declaration(PropertyId.ContainerName, names, important));
        }

        if (type is not null)
        {
            result.Add(new Declaration(PropertyId.ContainerType, type, important));
        }
    }

    private static CssValue? ContainerTypeOf(string text) => text.Trim().ToLowerInvariant() switch
    {
        "normal" => new CssCustomIdent("normal"),
        "size" => new CssCustomIdent("size"),
        "inline-size" => new CssCustomIdent("inline-size"),
        _ => null,
    };

    private static CssValue? ContainerNamesOf(string text)
    {
        var names = text.Split((char[])[' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (names is [var single] && single.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        // The CSS-wide keywords, default, none, and, or and not are no container names.
        if (names.Length == 0 || names.Any(n => !char.IsAsciiLetter(n[0]) && n[0] is not '-' and not '_'
            || n.ToLowerInvariant() is "none" or "and" or "or" or "not" or "default" or "initial" or "inherit" or "unset"))
        {
            return null;
        }

        return new CssList(names.Select(n => (CssValue)new CssCustomIdent(n)).ToList(), ListSeparator.Space);
    }

    private static void AddOverflow(List<Declaration> result, string text, bool important)
    {
        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        CssValue? x = tokens.Length is 1 or 2 ? (CssValue?)WideKeyword(tokens[0]) ?? MapKeyword(tokens[0]) : null;
        CssValue? y = tokens.Length == 2 ? MapKeyword(tokens[1]) : x;
        if (x is not null && y is not null)
        {
            result.Add(new Declaration(PropertyId.OverflowX, x, important));
            result.Add(new Declaration(PropertyId.OverflowY, y, important));
        }
    }

    private static CssValue? CombineRepeat(string x, string y)
    {
        if (WideKeyword(x) is { } wide)
        {
            return wide;
        }

        var xs = GradientParser.Split(x, ',');
        var ys = GradientParser.Split(y, ',');
        if (xs.Count != ys.Count || xs.Count == 0)
        {
            return null;
        }

        if (xs.Count > 1)
        {
            var layers = new List<CssValue>(xs.Count);
            for (var i = 0; i < xs.Count; i++)
            {
                if (CombineRepeat(xs[i], ys[i]) is not { } layer || layer is CssWideKeyword)
                {
                    return null;
                }

                layers.Add(layer);
            }

            return new CssList(layers, ListSeparator.Comma);
        }

        var repeatX = x.Equals("repeat", StringComparison.OrdinalIgnoreCase);
        var repeatY = y.Equals("repeat", StringComparison.OrdinalIgnoreCase);
        if (x.Equals(y, StringComparison.OrdinalIgnoreCase))
        {
            return MapKeyword(x);
        }

        return (repeatX, repeatY) switch
        {
            (true, false) when y.Equals("no-repeat", StringComparison.OrdinalIgnoreCase) => new CssKeyword(Keyword.RepeatX),
            (false, true) when x.Equals("no-repeat", StringComparison.OrdinalIgnoreCase) => new CssKeyword(Keyword.RepeatY),
            _ => new CssList([MapKeyword(x)!, MapKeyword(y)!], ListSeparator.Space),
        };
    }

    private static CssWideKeyword? WideKeyword(string text) => text.ToLowerInvariant() switch
    {
        "initial" => new CssWideKeyword(Css.WideKeyword.Initial),
        "inherit" => new CssWideKeyword(Css.WideKeyword.Inherit),
        "unset" => new CssWideKeyword(Css.WideKeyword.Unset),
        _ => null,
    };

    // margin-inline, padding-block, border-inline-width, ...: "a" sets start and end to a, "a b" start to a and end to b.
    private static void AddLogicalPair(List<Declaration> result, PropertyId start, PropertyId end, string text, bool important, Url baseUrl)
    {
        var parts = SplitTopLevel(text);
        if (parts.Count is < 1 or > 2 || (parts.Count == 2 && WideKeyword(text) is not null))
        {
            return;
        }

        if (MapValue(ParseAs(start), parts[0], null, baseUrl) is { } first && MapValue(ParseAs(end), parts[^1], null, baseUrl) is { } second)
        {
            result.Add(new Declaration(start, first, important));
            result.Add(new Declaration(end, second, important));
        }
    }

    // border-block-start, border-inline, ...: a width, a style and a color in any order, each optional; what is left out
    // is reset to its initial value, as the border shorthand does.
    private static void AddLogicalBorder(List<Declaration> result, PropertyId[] longhands, string text, bool important, Url baseUrl)
    {
        CssValue? width = null, style = null, color = null;
        if (WideKeyword(text) is { } wide)
        {
            width = style = color = wide;
        }
        else
        {
            foreach (var token in SplitTopLevel(text))
            {
                if (style is null && BorderStyleKeywords.Contains(token) && MapValue(PropertyId.BorderTopStyle, token, null, baseUrl) is { } styleValue)
                {
                    style = styleValue;
                }
                else if (width is null && MapValue(PropertyId.BorderTopWidth, token, null, baseUrl) is { } widthValue)
                {
                    width = widthValue;
                }
                else if (color is null && MapValue(PropertyId.BorderTopColor, token, null, baseUrl) is { } colorValue)
                {
                    color = colorValue;
                }
                else
                {
                    return;
                }
            }
        }

        var initial = new CssWideKeyword(Css.WideKeyword.Initial);
        for (var i = 0; i < longhands.Length; i++)
        {
            var part = (i % 3) switch { 0 => width, 1 => style, _ => color };
            result.Add(new Declaration(longhands[i], part ?? initial, important));
        }
    }

    // The flow-relative border longhands parse their values as the top side's.
    private static PropertyId ParseAs(PropertyId id) => id switch
    {
        >= PropertyId.BorderBlockStartWidth and <= PropertyId.BorderInlineEndWidth => PropertyId.BorderTopWidth,
        >= PropertyId.BorderBlockStartStyle and <= PropertyId.BorderInlineEndStyle => PropertyId.BorderTopStyle,
        >= PropertyId.BorderBlockStartColor and <= PropertyId.BorderInlineEndColor => PropertyId.BorderTopColor,
        _ => id,
    };

    private static CssKeyword? MapKeyword(string token)
    {
        if (token.Length == 0 || !char.IsAsciiLetter(token[0]))
        {
            return null;
        }

        var name = token.Replace("-", string.Empty, StringComparison.Ordinal);
        return Enum.TryParse<Keyword>(name, ignoreCase: true, out var keyword) && !int.TryParse(name, out _)
            ? new CssKeyword(keyword)
            : null;
    }

    private static bool TryParseDimension(string token, out float number, out string unit)
    {
        var end = 0;
        while (end < token.Length && (char.IsAsciiDigit(token[end]) || token[end] is '.' or '-' or '+' || (token[end] is 'e' or 'E' && end > 0 && end + 1 < token.Length && (char.IsAsciiDigit(token[end + 1]) || token[end + 1] is '-' or '+'))))
        {
            end++;
        }

        unit = token[end..].ToLowerInvariant();
        return float.TryParse(token[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static LengthUnit? LengthUnitOf(string unit) => unit switch
    {
        "px" => LengthUnit.Px,
        "em" => LengthUnit.Em,
        "rem" => LengthUnit.Rem,
        "ex" => LengthUnit.Ex,
        "ch" => LengthUnit.Ch,
        "vw" => LengthUnit.Vw,
        "vh" => LengthUnit.Vh,
        "vmin" => LengthUnit.VMin,
        "vmax" => LengthUnit.VMax,
        "pt" => LengthUnit.Pt,
        "pc" => LengthUnit.Pc,
        "cm" => LengthUnit.Cm,
        "mm" => LengthUnit.Mm,
        "in" => LengthUnit.In,
        "q" => LengthUnit.Q,

        // The container query units, renamed by CssNesting.HideContainerUnits so AngleSharp keeps them (#1242).
        "dvw" => LengthUnit.Cqw,
        "dvh" => LengthUnit.Cqh,
        "lvw" => LengthUnit.Cqi,
        "lvh" => LengthUnit.Cqb,
        "dvmin" => LengthUnit.CqMin,
        "dvmax" => LengthUnit.CqMax,
        _ => null,
    };

    private static string? Unquote(string text) =>
        text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0]
            ? text[1..^1].Replace("\\" + text[0], text[0].ToString(), StringComparison.Ordinal)
            : null;
}
