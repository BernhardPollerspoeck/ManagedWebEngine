using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Turns the cascaded values of one element into its <see cref="ComputedStyle"/>: inheritance, initial/inherit/unset,
/// lengths to px (percentages kept where layout resolves them), keywords to enums, currentcolor, border widths of
/// none/hidden borders, colspan/rowspan and blockification (CSS Display 2.7).
/// </summary>
internal static partial class StyleComputer
{
    private const float MediumBorder = 3;

    private enum Side { Top, Right, Bottom, Left }

    /// <param name="cascadeOrder">The place of each cascaded value in cascade order (higher wins): decides between a flow-relative
    /// property and the physical one it maps to; without it the flow-relative one wins.</param>
    public static ComputedStyle Compute(Element element, ComputedStyle? parent, Dictionary<PropertyId, CssValue> values, StyleContext context, bool isPseudo,
        IReadOnlyDictionary<PropertyId, int>? cascadeOrder = null)
    {
        var environment = context.Environment;

        // The cq units of this style refer to the containers above the element; a pseudo-element's own element can be one.
        context.ContainerQueryStart = isPseudo ? element : element.ParentElement;
        var parentStyle = parent ?? (ComputedStyle.Initial with { FontSize = environment.DefaultFontSizePx });
        var style = parent is null ? parentStyle : ComputedStyle.InheritFrom(parent);

        // Font size first: em lengths of every other property refer to it.
        var isRoot = parent is null && !isPseudo;
        var rootFontSize = environment.DefaultFontSizePx;
        if (values.TryGetValue(PropertyId.FontSize, out var fontSizeValue))
        {
            var fontSize = FontSize(fontSizeValue, parentStyle, new Lengths(parentStyle.FontSize, isRoot ? rootFontSize : RootFontSize(context, rootFontSize), environment)
            {
                Context = context,
            });
            if (fontSize is { } size)
            {
                style = style with { FontSize = size };
            }
        }

        var lengths = new Lengths(style.FontSize, isRoot ? style.FontSize : RootFontSize(context, rootFontSize), environment)
        {
            Context = context,
        };
        float[] borderWidths = [MediumBorder, MediumBorder, MediumBorder, MediumBorder];
        bool[] borderCurrentColor = [true, true, true, true];
        var decorationCurrentColor = true;
        var backgroundCurrentColor = false;
        CssValue? boxShadow = null, textShadow = null, filter = null, backdropFilter = null;
        Dictionary<PropertyId, CssValue>? layerValues = null;
        var outlineWidth = MediumBorder;
        var outlineCurrentColor = true;
        var columnRuleWidth = MediumBorder;
        var columnRuleCurrentColor = true;

        values = ResolveFlowRelative(values, parentStyle, cascadeOrder);
        foreach (var (property, value) in values)
        {
            if (property == PropertyId.FontSize)
            {
                continue;
            }

            if (IsLayerProperty(property))
            {
                (layerValues ??= [])[property] = value;
                continue;
            }

            if (value is CssWideKeyword wide)
            {
                var inherited = ComputedStyle.IsInherited(property);
                var fromParent = wide.Value == WideKeyword.Inherit || (wide.Value == WideKeyword.Unset && inherited);
                var source = fromParent ? parentStyle : ComputedStyle.Initial;
                style = Copy(style, source, property);
                if (BorderSide(property, "Width") is { } widthSide)
                {
                    borderWidths[(int)widthSide] = fromParent ? WidthOf(parentStyle, widthSide) : MediumBorder;
                }
                else if (BorderSide(property, "Color") is { } colorSide)
                {
                    borderCurrentColor[(int)colorSide] = !fromParent;
                }
                else if (property == PropertyId.TextDecorationColor)
                {
                    decorationCurrentColor = !fromParent;
                }
                else if (property == PropertyId.BackgroundColor)
                {
                    backgroundCurrentColor = false;
                }
                else if (property == PropertyId.OutlineWidth)
                {
                    outlineWidth = fromParent ? parentStyle.OutlineWidth : MediumBorder;
                }
                else if (property == PropertyId.OutlineColor)
                {
                    outlineCurrentColor = !fromParent;
                }
                else if (property == PropertyId.ColumnRuleWidth)
                {
                    columnRuleWidth = fromParent ? parentStyle.ColumnRuleWidth : MediumBorder;
                }
                else if (property == PropertyId.ColumnRuleColor)
                {
                    columnRuleCurrentColor = !fromParent;
                }

                continue;
            }

            switch (property)
            {
                case PropertyId.BorderTopWidth or PropertyId.BorderRightWidth or PropertyId.BorderBottomWidth or PropertyId.BorderLeftWidth:
                    if (BorderWidth(value, lengths) is { } width)
                    {
                        borderWidths[(int)BorderSide(property, "Width")!.Value] = width;
                    }

                    break;
                case PropertyId.BorderTopColor or PropertyId.BorderRightColor or PropertyId.BorderBottomColor or PropertyId.BorderLeftColor:
                    var side = BorderSide(property, "Color")!.Value;
                    if (value is CssKeyword { Value: Keyword.CurrentColor })
                    {
                        borderCurrentColor[(int)side] = true;
                    }
                    else if (value is CssColorValue borderColor)
                    {
                        borderCurrentColor[(int)side] = false;
                        style = side switch
                        {
                            Side.Top => style with { BorderTopColor = borderColor.Value },
                            Side.Right => style with { BorderRightColor = borderColor.Value },
                            Side.Bottom => style with { BorderBottomColor = borderColor.Value },
                            _ => style with { BorderLeftColor = borderColor.Value },
                        };
                    }

                    break;
                case PropertyId.BackgroundColor when value is CssKeyword { Value: Keyword.CurrentColor }:
                    backgroundCurrentColor = true;
                    break;
                case PropertyId.BackgroundColor:
                    backgroundCurrentColor = false;
                    style = Apply(style, property, value, parentStyle, lengths, isPseudo);
                    break;
                case PropertyId.TextDecorationColor:
                    if (value is CssKeyword { Value: Keyword.CurrentColor })
                    {
                        decorationCurrentColor = true;
                    }
                    else if (value is CssColorValue decorationColor)
                    {
                        decorationCurrentColor = false;
                        style = style with { TextDecorationColor = decorationColor.Value };
                    }

                    break;
                case PropertyId.BoxShadow:
                    boxShadow = value;
                    break;
                case PropertyId.TextShadow:
                    textShadow = value;
                    break;
                case PropertyId.Filter:
                    filter = value;
                    break;
                case PropertyId.BackdropFilter:
                    backdropFilter = value;
                    break;
                case PropertyId.OutlineWidth:
                    if (BorderWidth(value, lengths) is { } outline)
                    {
                        outlineWidth = outline;
                    }

                    break;
                case PropertyId.OutlineColor:
                    if (value is CssKeyword { Value: Keyword.CurrentColor })
                    {
                        outlineCurrentColor = true;
                    }
                    else if (value is CssColorValue outlineColor)
                    {
                        outlineCurrentColor = false;
                        style = style with { OutlineColor = outlineColor.Value };
                    }

                    break;
                case PropertyId.ColumnRuleWidth:
                    if (BorderWidth(value, lengths) is { } rule)
                    {
                        columnRuleWidth = rule;
                    }

                    break;
                case PropertyId.ColumnRuleColor:
                    if (value is CssKeyword { Value: Keyword.CurrentColor })
                    {
                        columnRuleCurrentColor = true;
                    }
                    else if (value is CssColorValue ruleColor)
                    {
                        columnRuleCurrentColor = false;
                        style = style with { ColumnRuleColor = ruleColor.Value };
                    }

                    break;
                default:
                    style = Apply(style, property, value, parentStyle, lengths, isPseudo);
                    break;
            }
        }

        // Shadows last: currentcolor in a shadow is the element's computed color.
        if (boxShadow is not null && Shadows(boxShadow, lengths, style.Color) is { } boxShadows)
        {
            style = style with { BoxShadow = boxShadows };
        }

        if (textShadow is not null && Shadows(textShadow, lengths, style.Color) is { } textShadows)
        {
            style = style with { TextShadow = textShadows };
        }

        // Filters too: currentcolor in drop-shadow() is the element's computed color.
        if (filter is not null && Filters(filter, lengths, style.Color) is { } filters)
        {
            style = style with { Filter = filters };
        }

        if (backdropFilter is not null && Filters(backdropFilter, lengths, style.Color) is { } backdropFilters)
        {
            style = style with { BackdropFilter = backdropFilters };
        }

        // currentcolor inherits as the keyword (CSS Color 4, §6.4): inherited shadows take this element's own color.
        style = style with { BoxShadow = WithCurrentColor(style.BoxShadow, style.Color), TextShadow = WithCurrentColor(style.TextShadow, style.Color) };

        style = style with
        {
            BorderTopWidth = Visible(style.BorderTopStyle) ? borderWidths[0] : 0,
            BorderRightWidth = Visible(style.BorderRightStyle) ? borderWidths[1] : 0,
            BorderBottomWidth = Visible(style.BorderBottomStyle) ? borderWidths[2] : 0,
            BorderLeftWidth = Visible(style.BorderLeftStyle) ? borderWidths[3] : 0,
            BorderTopColor = borderCurrentColor[0] ? style.Color : style.BorderTopColor,
            BorderRightColor = borderCurrentColor[1] ? style.Color : style.BorderRightColor,
            BorderBottomColor = borderCurrentColor[2] ? style.Color : style.BorderBottomColor,
            BorderLeftColor = borderCurrentColor[3] ? style.Color : style.BorderLeftColor,
            TextDecorationColor = decorationCurrentColor ? style.Color : style.TextDecorationColor,
            BackgroundColor = backgroundCurrentColor ? style.Color : style.BackgroundColor,
            OutlineWidth = style.OutlineStyle != OutlineStyle.None ? outlineWidth : 0,
            OutlineColor = outlineCurrentColor ? style.Color : style.OutlineColor,
            ColumnRuleWidth = Visible(style.ColumnRuleStyle) ? columnRuleWidth : 0,
            ColumnRuleColor = columnRuleCurrentColor ? style.Color : style.ColumnRuleColor,
        };

        if (layerValues is not null)
        {
            if (layerValues.Keys.Any(property => !IsMaskLayerProperty(property)))
            {
                style = style with { BackgroundLayers = BackgroundLayers(layerValues, parentStyle, lengths, style.Color) };
            }

            if (layerValues.Keys.Any(IsMaskLayerProperty))
            {
                style = style with { MaskLayers = MaskLayers(layerValues, parentStyle, lengths, style.Color) };
            }
        }

        if (!isPseudo && element.IsHtml && element.LocalName is "td" or "th")
        {
            style = style with { ColumnSpan = Span(element.GetAttribute("colspan"), 1, 1000), RowSpan = Span(element.GetAttribute("rowspan"), 0, 65534) };
        }

        var blockify = isRoot || parent?.Display.Inside is DisplayInside.Flex or DisplayInside.Grid || style.Float != Float.None
            || style.Position is Position.Absolute or Position.Fixed;
        return blockify ? style with { Display = Blockify(style.Display) } : style;
    }

    /// <summary>Absolute lengths to px (CSS Values 4, 6.2); null for relative units.</summary>
    public static float? AbsoluteToPx(CssLength length) => length.Unit switch
    {
        LengthUnit.Px => length.Value,
        LengthUnit.Pt => length.Value * 96 / 72,
        LengthUnit.Pc => length.Value * 16,
        LengthUnit.In => length.Value * 96,
        LengthUnit.Cm => length.Value * 96 / 2.54f,
        LengthUnit.Mm => length.Value * 96 / 25.4f,
        LengthUnit.Q => length.Value * 96 / 101.6f,
        _ => null,
    };

    private static float RootFontSize(StyleContext context, float fallback) =>
        context.Root is { } root && ElementStyle.Of(root) is { } rootStyle ? rootStyle.Style.FontSize : fallback;

    // The lengths of font-size refer to the parent's font size.
    private static float? FontSize(CssValue value, ComputedStyle parent, Lengths lengths)
    {
        var medium = lengths.Environment.DefaultFontSizePx;
        return value switch
        {
            CssKeyword { Value: var keyword } => keyword switch
            {
                Keyword.XxSmall => medium * 3 / 5,
                Keyword.XSmall => medium * 3 / 4,
                Keyword.Small => medium * 8 / 9,
                Keyword.Medium => medium,
                Keyword.Large => medium * 6 / 5,
                Keyword.XLarge => medium * 3 / 2,
                Keyword.XxLarge => medium * 2,
                Keyword.Larger => parent.FontSize * 1.2f,
                Keyword.Smaller => parent.FontSize / 1.2f,
                _ => null,
            },
            CssPercentage percentage => parent.FontSize * percentage.Value / 100,
            CssMath math => Math.Max(0, lengths.Compute(math.Expression).Resolve(parent.FontSize)),

            // Font size is handled before the main loop, so its CSS-wide keywords are resolved here: initial is medium.
            CssWideKeyword { Value: WideKeyword.Initial } => medium,
            CssWideKeyword => parent.FontSize,
            _ => lengths.Px(value) is { } px ? Math.Max(0, px) : null,
        };
    }

    private static ComputedStyle Apply(ComputedStyle s, PropertyId property, CssValue value, ComputedStyle parent, Lengths lengths, bool isPseudo)
    {
        switch (property)
        {
            case PropertyId.Display:
                return DisplayOf(value) is { } display ? s with { Display = display } : s;
            case PropertyId.Position:
                return Enum<Position>(value) is { } position ? s with { Position = position } : s;
            case PropertyId.Float:
                return Enum<Float>(value) is { } @float ? s with { Float = @float } : s;
            case PropertyId.Clear:
                return Enum<Clear>(value) is { } clear ? s with { Clear = clear } : s;
            case PropertyId.Top:
                return lengths.Lpa(value) is { } top ? s with { Top = top } : s;
            case PropertyId.Right:
                return lengths.Lpa(value) is { } right ? s with { Right = right } : s;
            case PropertyId.Bottom:
                return lengths.Lpa(value) is { } bottom ? s with { Bottom = bottom } : s;
            case PropertyId.Left:
                return lengths.Lpa(value) is { } left ? s with { Left = left } : s;
            case PropertyId.ZIndex:
                return value switch
                {
                    CssInteger integer => s with { ZIndex = integer.Value },
                    CssKeyword { Value: Keyword.Auto } => s with { ZIndex = null },
                    _ => s,
                };
            case PropertyId.Visibility:
                return Enum<Visibility>(value) is { } visibility ? s with { Visibility = visibility } : s;
            case PropertyId.Opacity:
                return value switch
                {
                    CssNumber number => s with { Opacity = Math.Clamp(number.Value, 0, 1) },
                    CssPercentage percentage => s with { Opacity = Math.Clamp(percentage.Value / 100, 0, 1) },
                    _ => s,
                };
            case PropertyId.OverflowX:
                return Enum<Overflow>(value) is { } overflowX ? s with { OverflowX = overflowX } : s;
            case PropertyId.OverflowY:
                return Enum<Overflow>(value) is { } overflowY ? s with { OverflowY = overflowY } : s;
            case PropertyId.BoxSizing:
                return Enum<BoxSizing>(value) is { } boxSizing ? s with { BoxSizing = boxSizing } : s;
            case PropertyId.Width:
                return lengths.Size(value) is { } width ? s with { Width = width } : s;
            case PropertyId.Height:
                return lengths.Size(value) is { } height ? s with { Height = height } : s;
            case PropertyId.MinWidth:
                return lengths.Size(value) is { } minWidth ? s with { MinWidth = minWidth } : s;
            case PropertyId.MinHeight:
                return lengths.Size(value) is { } minHeight ? s with { MinHeight = minHeight } : s;
            case PropertyId.MaxWidth:
                return lengths.MaxSizeOf(value) is { } maxWidth ? s with { MaxWidth = maxWidth } : s;
            case PropertyId.MaxHeight:
                return lengths.MaxSizeOf(value) is { } maxHeight ? s with { MaxHeight = maxHeight } : s;
            case PropertyId.MarginTop:
                return lengths.Lpa(value) is { } marginTop ? s with { MarginTop = marginTop } : s;
            case PropertyId.MarginRight:
                return lengths.Lpa(value) is { } marginRight ? s with { MarginRight = marginRight } : s;
            case PropertyId.MarginBottom:
                return lengths.Lpa(value) is { } marginBottom ? s with { MarginBottom = marginBottom } : s;
            case PropertyId.MarginLeft:
                return lengths.Lpa(value) is { } marginLeft ? s with { MarginLeft = marginLeft } : s;
            case PropertyId.PaddingTop:
                return lengths.Lp(value, nonNegative: true) is { } paddingTop ? s with { PaddingTop = paddingTop } : s;
            case PropertyId.PaddingRight:
                return lengths.Lp(value, nonNegative: true) is { } paddingRight ? s with { PaddingRight = paddingRight } : s;
            case PropertyId.PaddingBottom:
                return lengths.Lp(value, nonNegative: true) is { } paddingBottom ? s with { PaddingBottom = paddingBottom } : s;
            case PropertyId.PaddingLeft:
                return lengths.Lp(value, nonNegative: true) is { } paddingLeft ? s with { PaddingLeft = paddingLeft } : s;
            case PropertyId.BorderTopStyle:
                return Enum<BorderStyle>(value) is { } topStyle ? s with { BorderTopStyle = topStyle } : s;
            case PropertyId.BorderRightStyle:
                return Enum<BorderStyle>(value) is { } rightStyle ? s with { BorderRightStyle = rightStyle } : s;
            case PropertyId.BorderBottomStyle:
                return Enum<BorderStyle>(value) is { } bottomStyle ? s with { BorderBottomStyle = bottomStyle } : s;
            case PropertyId.BorderLeftStyle:
                return Enum<BorderStyle>(value) is { } leftStyle ? s with { BorderLeftStyle = leftStyle } : s;
            case PropertyId.BorderTopLeftRadius:
                return lengths.Radius(value) is { } topLeft ? s with { BorderTopLeftRadius = topLeft } : s;
            case PropertyId.BorderTopRightRadius:
                return lengths.Radius(value) is { } topRight ? s with { BorderTopRightRadius = topRight } : s;
            case PropertyId.BorderBottomRightRadius:
                return lengths.Radius(value) is { } bottomRight ? s with { BorderBottomRightRadius = bottomRight } : s;
            case PropertyId.BorderBottomLeftRadius:
                return lengths.Radius(value) is { } bottomLeft ? s with { BorderBottomLeftRadius = bottomLeft } : s;
            case PropertyId.FontFamily:
                return FontFamily(value) is { } families ? s with { FontFamily = families } : s;
            case PropertyId.FontWeight:
                return FontWeight(value, parent.FontWeight) is { } weight ? s with { FontWeight = weight } : s;
            case PropertyId.FontStyle:
                return Enum<FontStyle>(value) is { } fontStyle ? s with { FontStyle = fontStyle } : s;
            case PropertyId.FontStretch:
                return FontStretch(value) is { } stretch ? s with { FontStretch = stretch } : s;
            case PropertyId.FontVariantCaps:
                return Enum<FontVariantCaps>(value) is { } caps ? s with { FontVariantCaps = caps } : s;
            case PropertyId.FontVariantNumeric:
                return VariantNumeric(value) is { } numeric ? s with { FontVariantNumeric = numeric } : s;
            case PropertyId.FontVariantLigatures:
                return VariantLigatures(value) is { } ligatures ? s with { FontVariantLigatures = ligatures } : s;
            case PropertyId.FontFeatureSettings:
                return FeatureSettings(value) is { } features ? s with { FontFeatureSettings = features } : s;
            case PropertyId.FontKerning:
                return Enum<FontKerning>(value) is { } kerning ? s with { FontKerning = kerning } : s;
            case PropertyId.LineHeight:
                return value switch
                {
                    CssKeyword { Value: Keyword.Normal } => s with { LineHeight = new LineHeight(LineHeightKind.Normal, 0) },
                    CssNumber number when number.Value >= 0 => s with { LineHeight = new LineHeight(LineHeightKind.Number, number.Value) },
                    CssPercentage percentage when percentage.Value >= 0 => s with { LineHeight = new LineHeight(LineHeightKind.Length, s.FontSize * percentage.Value / 100) },
                    CssMath math => s with { LineHeight = new LineHeight(LineHeightKind.Length, Math.Max(0, lengths.Compute(math.Expression).Resolve(s.FontSize))) },
                    _ when lengths.Px(value) is { } px && px >= 0 => s with { LineHeight = new LineHeight(LineHeightKind.Length, px) },
                    _ => s,
                };
            case PropertyId.Color:
                return value switch
                {
                    CssColorValue color => s with { Color = color.Value },
                    CssKeyword { Value: Keyword.CurrentColor } => s with { Color = parent.Color },
                    _ => s,
                };
            case PropertyId.TextAlign:
                return Enum<TextAlign>(value) is { } textAlign ? s with { TextAlign = textAlign } : s;
            case PropertyId.TextDecorationLine:
                return DecorationLine(value) is { } line ? s with { TextDecorationLine = line } : s;
            case PropertyId.TextDecorationStyle:
                return Enum<TextDecorationStyle>(value) is { } decorationStyle ? s with { TextDecorationStyle = decorationStyle } : s;
            case PropertyId.TextTransform:
                return Enum<TextTransform>(value) is { } transform ? s with { TextTransform = transform } : s;
            case PropertyId.TextIndent:
                return lengths.Lp(value) is { } indent ? s with { TextIndent = indent } : s;
            case PropertyId.WhiteSpaceCollapse:
                return Enum<WhiteSpaceCollapse>(value) is { } collapse ? s with { WhiteSpaceCollapse = collapse } : s;
            case PropertyId.TextWrapMode:
                return Enum<TextWrapMode>(value) is { } wrapMode ? s with { TextWrapMode = wrapMode } : s;
            case PropertyId.WordBreak:
                return Enum<WordBreak>(value) is { } wordBreak ? s with { WordBreak = wordBreak } : s;
            case PropertyId.OverflowWrap:
                return Enum<OverflowWrap>(value) is { } overflowWrap ? s with { OverflowWrap = overflowWrap } : s;
            case PropertyId.LetterSpacing:
                return Spacing(value, lengths) is { } letterSpacing ? s with { LetterSpacing = letterSpacing } : s;
            case PropertyId.WordSpacing:
                return Spacing(value, lengths) is { } wordSpacing ? s with { WordSpacing = wordSpacing } : s;
            case PropertyId.VerticalAlign:
                return VerticalAlignOf(value, lengths) is { } verticalAlign ? s with { VerticalAlign = verticalAlign } : s;
            case PropertyId.Direction:
                return Enum<Direction>(value) is { } direction ? s with { Direction = direction } : s;
            case PropertyId.UnicodeBidi:
                return Enum<UnicodeBidi>(value) is { } unicodeBidi ? s with { UnicodeBidi = unicodeBidi } : s;
            case PropertyId.WritingMode:
                return Enum<WritingMode>(value) is { } writingMode ? s with { WritingMode = writingMode } : s;
            case PropertyId.TextOrientation:
                return Enum<TextOrientation>(value) is { } textOrientation ? s with { TextOrientation = textOrientation } : s;
            case PropertyId.BackgroundColor:
                return value switch
                {
                    CssColorValue color => s with { BackgroundColor = color.Value },
                    _ => s,
                };
            case PropertyId.ListStyleType:
                return ListStyle(value) is { } listStyle ? s with { ListStyleType = listStyle } : s;
            case PropertyId.ListStylePosition:
                return Enum<ListStylePosition>(value) is { } listPosition ? s with { ListStylePosition = listPosition } : s;
            case PropertyId.ListStyleImage:
                return Image(value, lengths, s.Color) is (true, var listImage) ? s with { ListStyleImage = listImage } : s;
            case PropertyId.CounterReset:
                return CountersOf(value, 0) is { } resets ? s with { CounterReset = resets } : s;
            case PropertyId.CounterIncrement:
                return CountersOf(value, 1) is { } increments ? s with { CounterIncrement = increments } : s;
            case PropertyId.CounterSet:
                return CountersOf(value, 0) is { } sets ? s with { CounterSet = sets } : s;
            case PropertyId.Quotes:
                return value switch
                {
                    CssKeyword { Value: Keyword.Auto } => s with { Quotes = null },
                    CssKeyword { Value: Keyword.None } => s with { Quotes = [] },
                    CssList list => s with { Quotes = list.Items.OfType<CssString>().Select(q => q.Value).ToArray() },
                    _ => s,
                };
            case PropertyId.FlexDirection:
                return Enum<FlexDirection>(value) is { } flexDirection ? s with { FlexDirection = flexDirection } : s;
            case PropertyId.FlexWrap:
                return Enum<FlexWrap>(value) is { } flexWrap ? s with { FlexWrap = flexWrap } : s;
            case PropertyId.JustifyContent:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { JustifyContent = JustifyContent.Normal }
                    : Enum<JustifyContent>(value) is { } justify ? s with { JustifyContent = justify } : s;
            case PropertyId.AlignItems:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { AlignItems = AlignItems.Stretch }
                    : Enum<AlignItems>(value) is { } alignItems ? s with { AlignItems = alignItems } : s;
            case PropertyId.AlignSelf:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { AlignSelf = AlignSelf.Stretch }
                    : Enum<AlignSelf>(value) is { } alignSelf ? s with { AlignSelf = alignSelf } : s;
            case PropertyId.AlignContent:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { AlignContent = AlignContent.Stretch }
                    : Enum<AlignContent>(value) is { } alignContent ? s with { AlignContent = alignContent } : s;
            case PropertyId.FlexGrow:
                return value is CssNumber { Value: >= 0 } grow ? s with { FlexGrow = grow.Value } : s;
            case PropertyId.FlexShrink:
                return value is CssNumber { Value: >= 0 } shrink ? s with { FlexShrink = shrink.Value } : s;
            case PropertyId.FlexBasis:
                return value is CssKeyword { Value: Keyword.Content } ? s with { FlexBasis = new LengthPercentageAuto(0, LengthKind.Content) }
                    : lengths.Lpa(value, nonNegative: true) is { } basis ? s with { FlexBasis = basis } : s;
            case PropertyId.Order:
                return value is CssInteger order ? s with { Order = order.Value } : s;
            case PropertyId.RowGap:
                return Gap(value, lengths) is { } rowGap ? s with { RowGap = rowGap } : s;
            case PropertyId.ColumnGap:
                return Gap(value, lengths) is { } columnGap
                    ? s with { ColumnGap = columnGap, ColumnGapIsNormal = value is CssKeyword { Value: Keyword.Normal } }
                    : s;
            // Grid
            case PropertyId.GridTemplateColumns:
                return GridTemplate(value, lengths) is { } templateColumns ? s with { GridTemplateColumns = templateColumns } : s;
            case PropertyId.GridTemplateRows:
                return GridTemplate(value, lengths) is { } templateRows ? s with { GridTemplateRows = templateRows } : s;
            case PropertyId.GridTemplateAreas:
                return value is CssKeyword { Value: Keyword.None } ? s with { GridTemplateAreas = null }
                    : GridAreas(value) is { } areas ? s with { GridTemplateAreas = areas } : s;
            case PropertyId.GridAutoColumns:
                return GridAutoTracks(value, lengths) is { } autoColumns ? s with { GridAutoColumns = autoColumns } : s;
            case PropertyId.GridAutoRows:
                return GridAutoTracks(value, lengths) is { } autoRows ? s with { GridAutoRows = autoRows } : s;
            case PropertyId.GridAutoFlow:
                return GridFlow(value) is { } flow ? s with { GridAutoFlow = flow } : s;
            case PropertyId.GridRowStart:
                return GridLineOf(value) is { } rowStart ? s with { GridRowStart = rowStart } : s;
            case PropertyId.GridRowEnd:
                return GridLineOf(value) is { } rowEnd ? s with { GridRowEnd = rowEnd } : s;
            case PropertyId.GridColumnStart:
                return GridLineOf(value) is { } columnStart ? s with { GridColumnStart = columnStart } : s;
            case PropertyId.GridColumnEnd:
                return GridLineOf(value) is { } columnEnd ? s with { GridColumnEnd = columnEnd } : s;
            case PropertyId.JustifyItems:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { JustifyItems = JustifyItems.Stretch }
                    : Enum<JustifyItems>(value) is { } justifyItems ? s with { JustifyItems = justifyItems } : s;
            case PropertyId.JustifySelf:
                return value is CssKeyword { Value: Keyword.Normal } ? s with { JustifySelf = JustifySelf.Stretch }
                    : Enum<JustifySelf>(value) is { } justifySelf ? s with { JustifySelf = justifySelf } : s;
            case PropertyId.BorderCollapse:
                return Enum<BorderCollapse>(value) is { } borderCollapse ? s with { BorderCollapse = borderCollapse } : s;
            case PropertyId.BorderSpacing:
                return value switch
                {
                    CssList { Items: [var h, var v] } when lengths.Px(h) is { } hp && lengths.Px(v) is { } vp && hp >= 0 && vp >= 0 =>
                        s with { BorderSpacingHorizontal = hp, BorderSpacingVertical = vp },
                    _ when lengths.Px(value) is { } px && px >= 0 => s with { BorderSpacingHorizontal = px, BorderSpacingVertical = px },
                    _ => s,
                };
            case PropertyId.TableLayout:
                return Enum<TableLayout>(value) is { } tableLayout ? s with { TableLayout = tableLayout } : s;
            case PropertyId.CaptionSide:
                return Enum<CaptionSide>(value) is { } captionSide ? s with { CaptionSide = captionSide } : s;
            case PropertyId.EmptyCells:
                return Enum<EmptyCells>(value) is { } emptyCells ? s with { EmptyCells = emptyCells } : s;
            case PropertyId.Content:
                return isPseudo ? s with { Content = ContentOf(value) } : s;
            case PropertyId.ObjectFit:
                return Enum<ObjectFit>(value) is { } objectFit ? s with { ObjectFit = objectFit } : s;
            case PropertyId.AspectRatio:
                return AspectRatioOf(value) is { } aspectRatio ? s with { AspectRatio = aspectRatio } : s;
            case PropertyId.ObjectPosition:
                return ObjectPositionOf(value, lengths) is { } objectPosition ? s with { ObjectPositionX = objectPosition.X, ObjectPositionY = objectPosition.Y } : s;
            case PropertyId.TextOverflow:
                return Enum<TextOverflow>(value) is { } textOverflow ? s with { TextOverflow = textOverflow } : s;
            case PropertyId.LineClamp:
                return value switch
                {
                    CssInteger { Value: > 0 } lines => s with { LineClamp = lines.Value },
                    CssKeyword { Value: Keyword.None } => s with { LineClamp = null },
                    _ => s,
                };
            case PropertyId.WebkitLineClamp:
                return value switch
                {
                    CssInteger { Value: > 0 } lines => s with { WebkitLineClamp = lines.Value },
                    CssKeyword { Value: Keyword.None } => s with { WebkitLineClamp = null },
                    _ => s,
                };
            case PropertyId.WebkitBoxOrient:
                return value switch
                {
                    CssKeyword { Value: Keyword.Vertical } => s with { WebkitBoxOrient = BoxOrient.Vertical },
                    CssKeyword { Value: Keyword.Horizontal } => s with { WebkitBoxOrient = BoxOrient.Horizontal },
                    _ => s,
                };
            case PropertyId.Transform:
                return value is CssKeyword { Value: Keyword.None } ? s with { Transform = [] }
                    : TransformList(value, lengths) is { } functions ? s with { Transform = functions } : s;
            case PropertyId.ClipPath:
                return value is CssKeyword { Value: Keyword.None } ? s with { ClipPath = null }
                    : ClipPathOf(value, lengths) is { } clipPath ? s with { ClipPath = clipPath } : s;
            case PropertyId.TransformOrigin:
                return Origin(value, lengths) is var (originX, originY)
                    ? s with
                    {
                        TransformOriginX = originX,
                        TransformOriginY = originY,
                        TransformOriginZ = value is CssList { Items: [_, _, var originZ] } ? lengths.Px(originZ) ?? 0 : 0,
                    }
                    : s;
            case PropertyId.Perspective:
                return value is CssKeyword { Value: Keyword.None } ? s with { Perspective = null }
                    : value is CssNumber { Value: 0 } ? s with { Perspective = 0 }
                    : lengths.Px(value) is { } perspective and >= 0 ? s with { Perspective = perspective } : s;
            case PropertyId.PerspectiveOrigin:
                return Origin(value, lengths) is var (perspectiveX, perspectiveY)
                    ? s with { PerspectiveOriginX = perspectiveX, PerspectiveOriginY = perspectiveY }
                    : s;
            case PropertyId.TransformStyle:
                return Enum<TransformStyle>(value) is { } transformStyle ? s with { TransformStyle = transformStyle } : s;
            case PropertyId.BackfaceVisibility:
                return Enum<BackfaceVisibility>(value) is { } backface ? s with { BackfaceVisibility = backface } : s;
            case PropertyId.Translate:
                return value switch
                {
                    CssKeyword { Value: Keyword.None } => s with { Translate = null },
                    CssList { Items: [{ } translateX, { } translateY, { } translateZ] } when TransformLength(translateX, lengths) is { } tx
                        && TransformLength(translateY, lengths) is { } ty && ZLength(translateZ, lengths) is { } tz =>
                        s with { Translate = new TranslateTransform(tx, ty, tz) },
                    CssList { Items: [{ } translateX, { } translateY] } when TransformLength(translateX, lengths) is { } tx && TransformLength(translateY, lengths) is { } ty =>
                        s with { Translate = new TranslateTransform(tx, ty) },
                    _ when TransformLength(value, lengths) is { } tx => s with { Translate = new TranslateTransform(tx, new LengthPercentage(0, false)) },
                    _ => s,
                };
            case PropertyId.Rotate:
                return value switch
                {
                    CssKeyword { Value: Keyword.None } => s with { Rotate = null },
                    CssList { Items: [CssNumber ax, CssNumber ay, CssNumber az, { } angle] } when Degrees(angle) is { } axisDegrees =>
                        s with { Rotate = new RotateTransform(axisDegrees, ax.Value, ay.Value, az.Value) },
                    _ when Degrees(value) is { } degrees => s with { Rotate = new RotateTransform(degrees) },
                    _ => s,
                };
            case PropertyId.Scale:
                return value switch
                {
                    CssKeyword { Value: Keyword.None } => s with { Scale = null },
                    CssList { Items: [{ } scaleX, { } scaleY, { } scaleZ] } when Factor(scaleX) is { } sx && Factor(scaleY) is { } sy && Factor(scaleZ) is { } sz =>
                        s with { Scale = new ScaleTransform(sx, sy, sz) },
                    CssList { Items: [{ } scaleX, { } scaleY] } when Factor(scaleX) is { } sx && Factor(scaleY) is { } sy => s with { Scale = new ScaleTransform(sx, sy) },
                    _ when Factor(value) is { } factor => s with { Scale = new ScaleTransform(factor, factor) },
                    _ => s,
                };
            case PropertyId.OutlineStyle:
                return Enum<OutlineStyle>(value) is { } outlineStyle ? s with { OutlineStyle = outlineStyle } : s;
            case PropertyId.OutlineOffset:
                return lengths.Px(value) is { } outlineOffset ? s with { OutlineOffset = outlineOffset } : s;
            case PropertyId.Cursor:
                return Enum<Cursor>(value) is { } cursor ? s with { Cursor = cursor } : s;
            case PropertyId.Appearance:
                return Enum<Appearance>(value) is { } appearance ? s with { Appearance = appearance } : s;
            case PropertyId.UserSelect:
                return Enum<UserSelect>(value) is { } userSelect ? s with { UserSelect = userSelect } : s;
            case PropertyId.PointerEvents:
                return Enum<PointerEvents>(value) is { } pointerEvents ? s with { PointerEvents = pointerEvents } : s;
            case PropertyId.ScrollBehavior:
                return value is CssCustomIdent { Value: var behavior }
                    ? s with { ScrollBehavior = behavior == "smooth" ? ScrollBehavior.Smooth : ScrollBehavior.Auto }
                    : s;
            case PropertyId.ScrollSnapStop:
                return value is CssCustomIdent { Value: var stop }
                    ? s with { ScrollSnapStop = stop == "always" ? ScrollSnapStop.Always : ScrollSnapStop.Normal }
                    : s;
            case PropertyId.ScrollSnapType:
                return value is CssCustomIdent { Value: var snapType } ? SnapType(s, snapType) : s;
            case PropertyId.ScrollSnapAlign:
                return value is CssCustomIdent { Value: var align } && align.Split(' ') is [var block, var inline]
                    && System.Enum.TryParse<ScrollSnapAlign>(block, ignoreCase: true, out var blockAlign)
                    && System.Enum.TryParse<ScrollSnapAlign>(inline, ignoreCase: true, out var inlineAlign)
                    ? s with { ScrollSnapAlignBlock = blockAlign, ScrollSnapAlignInline = inlineAlign }
                    : s;
            case PropertyId.ScrollPaddingTop:
                return lengths.Lp(value, nonNegative: true) is { } scrollPaddingTop ? s with { ScrollPaddingTop = scrollPaddingTop } : s;
            case PropertyId.ScrollPaddingRight:
                return lengths.Lp(value, nonNegative: true) is { } scrollPaddingRight ? s with { ScrollPaddingRight = scrollPaddingRight } : s;
            case PropertyId.ScrollPaddingBottom:
                return lengths.Lp(value, nonNegative: true) is { } scrollPaddingBottom ? s with { ScrollPaddingBottom = scrollPaddingBottom } : s;
            case PropertyId.ScrollPaddingLeft:
                return lengths.Lp(value, nonNegative: true) is { } scrollPaddingLeft ? s with { ScrollPaddingLeft = scrollPaddingLeft } : s;
            case PropertyId.ScrollMarginTop:
                return lengths.Px(value) is { } scrollMarginTop ? s with { ScrollMarginTop = scrollMarginTop } : s;
            case PropertyId.ScrollMarginRight:
                return lengths.Px(value) is { } scrollMarginRight ? s with { ScrollMarginRight = scrollMarginRight } : s;
            case PropertyId.ScrollMarginBottom:
                return lengths.Px(value) is { } scrollMarginBottom ? s with { ScrollMarginBottom = scrollMarginBottom } : s;
            case PropertyId.ScrollMarginLeft:
                return lengths.Px(value) is { } scrollMarginLeft ? s with { ScrollMarginLeft = scrollMarginLeft } : s;
            case PropertyId.MixBlendMode:
                return Enum<BlendMode>(value) is { } blendMode ? s with { MixBlendMode = blendMode } : s;
            case PropertyId.Isolation:
                return Enum<Isolation>(value) is { } isolation ? s with { Isolation = isolation } : s;
            case PropertyId.ColumnCount:
                return value switch
                {
                    CssInteger { Value: > 0 } count => s with { ColumnCount = count.Value },
                    CssKeyword { Value: Keyword.Auto } => s with { ColumnCount = null },
                    _ => s,
                };
            case PropertyId.ColumnWidth:
                return value is CssKeyword { Value: Keyword.Auto } ? s with { ColumnWidth = null }
                    : lengths.Px(value) is { } columnWidth && columnWidth >= 0 ? s with { ColumnWidth = columnWidth } : s;
            case PropertyId.ColumnFill:
                return Enum<ColumnFill>(value) is { } columnFill ? s with { ColumnFill = columnFill } : s;
            case PropertyId.ColumnSpan:
                return value is CssKeyword { Value: var span and (Keyword.All or Keyword.None) } ? s with { ColumnSpanAll = span == Keyword.All } : s;
            case PropertyId.ColumnRuleStyle:
                return Enum<BorderStyle>(value) is { } ruleStyle ? s with { ColumnRuleStyle = ruleStyle } : s;
            case PropertyId.BreakBefore:
                return Enum<BreakBetween>(value) is { } breakBefore ? s with { BreakBefore = breakBefore } : s;
            case PropertyId.BreakAfter:
                return Enum<BreakBetween>(value) is { } breakAfter ? s with { BreakAfter = breakAfter } : s;
            case PropertyId.BreakInside:
                return Enum<BreakInside>(value) is { } breakInside ? s with { BreakInside = breakInside } : s;
            case PropertyId.ContainerType:
                return value is CssCustomIdent { Value: var containerType } ? s with
                {
                    ContainerType = containerType switch
                    {
                        "size" => ContainerType.Size,
                        "inline-size" => ContainerType.InlineSize,
                        _ => ContainerType.Normal,
                    },
                } : s;
            case PropertyId.ContainerName:
                return value switch
                {
                    CssKeyword { Value: Keyword.None } => s with { ContainerName = [] },
                    CssList list => s with { ContainerName = list.Items.OfType<CssCustomIdent>().Select(i => i.Value).ToArray() },
                    _ => s,
                };
            case PropertyId.Fill:
                return SvgPaintOf(value) is { } fill ? s with { Fill = fill } : s;
            case PropertyId.Stroke:
                return SvgPaintOf(value) is { } stroke ? s with { Stroke = stroke } : s;
            case PropertyId.StrokeWidth:
                return (value is CssNumber userUnits ? userUnits.Value : lengths.Px(value)) is { } strokeWidth && strokeWidth >= 0
                    ? s with { StrokeWidth = strokeWidth }
                    : s;
            case PropertyId.StrokeLinecap:
                return Enum<StrokeLinecap>(value) is { } linecap ? s with { StrokeLinecap = linecap } : s;
            case PropertyId.StrokeLinejoin:
                return Enum<StrokeLinejoin>(value) is { } linejoin ? s with { StrokeLinejoin = linejoin } : s;
            case PropertyId.StrokeDasharray:
                return DashArray(value, lengths) is { } dashes ? s with { StrokeDasharray = dashes.Length == 0 ? null : dashes } : s;
            case PropertyId.FillOpacity or PropertyId.StrokeOpacity:
                float? alpha = value switch
                {
                    CssNumber alphaNumber => Math.Clamp(alphaNumber.Value, 0, 1),
                    CssPercentage alphaPercentage => Math.Clamp(alphaPercentage.Value / 100, 0, 1),
                    _ => null,
                };
                return alpha is not { } a ? s : property == PropertyId.FillOpacity ? s with { FillOpacity = a } : s with { StrokeOpacity = a };
            case PropertyId.FillRule:
                return Enum<FillRule>(value) is { } fillRule ? s with { FillRule = fillRule } : s;
            case >= PropertyId.TransitionProperty and <= PropertyId.AnimationDelay when value is CssList { Items.Count: > 0 } list:
                return ApplyAnimationProperty(s, property, list.Items);
            default:
                return s;
        }
    }

    // The transition and animation longhands (#1184): the parser's comma list, item by item; an item of another type keeps
    // the property as it was.
    private static ComputedStyle ApplyAnimationProperty(ComputedStyle s, PropertyId property, IReadOnlyList<CssValue> items)
    {
        List<T>? Each<T>(Func<CssValue, T?> map) where T : struct
        {
            var result = new List<T>(items.Count);
            foreach (var item in items)
            {
                if (map(item) is not { } mapped)
                {
                    return null;
                }

                result.Add(mapped);
            }

            return result;
        }

        static float? Ms(CssValue value) => value is CssTime time ? time.Milliseconds : null;

        switch (property)
        {
            case PropertyId.TransitionProperty:
                if (items is [CssKeyword { Value: Keyword.None }])
                {
                    return s with { TransitionProperty = [] };
                }

                return items.All(i => i is CssIdent) ? s with { TransitionProperty = [.. items.Select(i => ((CssIdent)i).Value)] } : s;
            case PropertyId.AnimationName:
                return items.All(i => i is CssIdent or CssKeyword { Value: Keyword.None })
                    ? s with { AnimationName = [.. items.Select(i => (i as CssIdent)?.Value)] }
                    : s;
            case PropertyId.TransitionTimingFunction or PropertyId.AnimationTimingFunction:
                if (!items.All(i => i is CssEasing))
                {
                    return s;
                }

                var easings = items.Select(i => ((CssEasing)i).Value).ToList();
                return property == PropertyId.TransitionTimingFunction
                    ? s with { TransitionTimingFunction = easings }
                    : s with { AnimationTimingFunction = easings };
            case PropertyId.TransitionDuration:
                return Each(Ms) is { } transitionDuration ? s with { TransitionDuration = transitionDuration } : s;
            case PropertyId.TransitionDelay:
                return Each(Ms) is { } transitionDelay ? s with { TransitionDelay = transitionDelay } : s;
            case PropertyId.AnimationDuration:
                return Each(Ms) is { } animationDuration ? s with { AnimationDuration = animationDuration } : s;
            case PropertyId.AnimationDelay:
                return Each(Ms) is { } animationDelay ? s with { AnimationDelay = animationDelay } : s;
            case PropertyId.AnimationIterationCount:
                return Each<float>(v => v switch
                {
                    CssKeyword { Value: Keyword.Infinite } => float.PositiveInfinity,
                    CssNumber number => number.Value,
                    _ => null,
                }) is { } counts ? s with { AnimationIterationCount = counts } : s;
            case PropertyId.AnimationDirection:
                return Each<AnimationDirection>(v => v switch
                {
                    CssKeyword { Value: Keyword.Normal } => AnimationDirection.Normal,
                    CssKeyword { Value: Keyword.Reverse } => AnimationDirection.Reverse,
                    CssKeyword { Value: Keyword.Alternate } => AnimationDirection.Alternate,
                    CssKeyword { Value: Keyword.AlternateReverse } => AnimationDirection.AlternateReverse,
                    _ => null,
                }) is { } directions ? s with { AnimationDirection = directions } : s;
            case PropertyId.AnimationFillMode:
                return Each<AnimationFillMode>(v => v switch
                {
                    CssKeyword { Value: Keyword.None } => AnimationFillMode.None,
                    CssKeyword { Value: Keyword.Forwards } => AnimationFillMode.Forwards,
                    CssKeyword { Value: Keyword.Backwards } => AnimationFillMode.Backwards,
                    CssKeyword { Value: Keyword.Both } => AnimationFillMode.Both,
                    _ => null,
                }) is { } fillModes ? s with { AnimationFillMode = fillModes } : s;
            case PropertyId.AnimationPlayState:
                return Each<AnimationPlayState>(v => v switch
                {
                    CssKeyword { Value: Keyword.Running } => AnimationPlayState.Running,
                    CssKeyword { Value: Keyword.Paused } => AnimationPlayState.Paused,
                    _ => null,
                }) is { } playStates ? s with { AnimationPlayState = playStates } : s;
            default:
                return s;
        }
    }

    // Copies one property from source (the parent for inherit, Initial for initial).
    private static ComputedStyle Copy(ComputedStyle s, ComputedStyle source, PropertyId property) => property switch
    {
        PropertyId.Display => s with { Display = source.Display },
        PropertyId.Position => s with { Position = source.Position },
        PropertyId.Float => s with { Float = source.Float },
        PropertyId.Clear => s with { Clear = source.Clear },
        PropertyId.Top => s with { Top = source.Top },
        PropertyId.Right => s with { Right = source.Right },
        PropertyId.Bottom => s with { Bottom = source.Bottom },
        PropertyId.Left => s with { Left = source.Left },
        PropertyId.ZIndex => s with { ZIndex = source.ZIndex },
        PropertyId.Visibility => s with { Visibility = source.Visibility },
        PropertyId.Opacity => s with { Opacity = source.Opacity },
        PropertyId.OverflowX => s with { OverflowX = source.OverflowX },
        PropertyId.OverflowY => s with { OverflowY = source.OverflowY },
        PropertyId.BoxSizing => s with { BoxSizing = source.BoxSizing },
        PropertyId.Width => s with { Width = source.Width },
        PropertyId.Height => s with { Height = source.Height },
        PropertyId.MinWidth => s with { MinWidth = source.MinWidth },
        PropertyId.MinHeight => s with { MinHeight = source.MinHeight },
        PropertyId.MaxWidth => s with { MaxWidth = source.MaxWidth },
        PropertyId.MaxHeight => s with { MaxHeight = source.MaxHeight },
        PropertyId.MarginTop => s with { MarginTop = source.MarginTop },
        PropertyId.MarginRight => s with { MarginRight = source.MarginRight },
        PropertyId.MarginBottom => s with { MarginBottom = source.MarginBottom },
        PropertyId.MarginLeft => s with { MarginLeft = source.MarginLeft },
        PropertyId.PaddingTop => s with { PaddingTop = source.PaddingTop },
        PropertyId.PaddingRight => s with { PaddingRight = source.PaddingRight },
        PropertyId.PaddingBottom => s with { PaddingBottom = source.PaddingBottom },
        PropertyId.PaddingLeft => s with { PaddingLeft = source.PaddingLeft },
        PropertyId.BorderTopStyle => s with { BorderTopStyle = source.BorderTopStyle },
        PropertyId.BorderRightStyle => s with { BorderRightStyle = source.BorderRightStyle },
        PropertyId.BorderBottomStyle => s with { BorderBottomStyle = source.BorderBottomStyle },
        PropertyId.BorderLeftStyle => s with { BorderLeftStyle = source.BorderLeftStyle },
        PropertyId.BorderTopColor => s with { BorderTopColor = source.BorderTopColor },
        PropertyId.BorderRightColor => s with { BorderRightColor = source.BorderRightColor },
        PropertyId.BorderBottomColor => s with { BorderBottomColor = source.BorderBottomColor },
        PropertyId.BorderLeftColor => s with { BorderLeftColor = source.BorderLeftColor },
        PropertyId.BorderTopLeftRadius => s with { BorderTopLeftRadius = source.BorderTopLeftRadius },
        PropertyId.BorderTopRightRadius => s with { BorderTopRightRadius = source.BorderTopRightRadius },
        PropertyId.BorderBottomRightRadius => s with { BorderBottomRightRadius = source.BorderBottomRightRadius },
        PropertyId.BorderBottomLeftRadius => s with { BorderBottomLeftRadius = source.BorderBottomLeftRadius },
        PropertyId.FontFamily => s with { FontFamily = source.FontFamily },
        PropertyId.FontWeight => s with { FontWeight = source.FontWeight },
        PropertyId.FontStyle => s with { FontStyle = source.FontStyle },
        PropertyId.LineHeight => s with { LineHeight = source.LineHeight },
        PropertyId.Color => s with { Color = source.Color },
        PropertyId.TextAlign => s with { TextAlign = source.TextAlign },
        PropertyId.TextDecorationLine => s with { TextDecorationLine = source.TextDecorationLine },
        PropertyId.TextDecorationColor => s with { TextDecorationColor = source.TextDecorationColor },
        PropertyId.TextDecorationStyle => s with { TextDecorationStyle = source.TextDecorationStyle },
        PropertyId.TextTransform => s with { TextTransform = source.TextTransform },
        PropertyId.TextIndent => s with { TextIndent = source.TextIndent },
        PropertyId.WhiteSpaceCollapse => s with { WhiteSpaceCollapse = source.WhiteSpaceCollapse },
        PropertyId.TextWrapMode => s with { TextWrapMode = source.TextWrapMode },
        PropertyId.WordBreak => s with { WordBreak = source.WordBreak },
        PropertyId.OverflowWrap => s with { OverflowWrap = source.OverflowWrap },
        PropertyId.LetterSpacing => s with { LetterSpacing = source.LetterSpacing },
        PropertyId.WordSpacing => s with { WordSpacing = source.WordSpacing },
        PropertyId.VerticalAlign => s with { VerticalAlign = source.VerticalAlign },
        PropertyId.Direction => s with { Direction = source.Direction },
        PropertyId.UnicodeBidi => s with { UnicodeBidi = source.UnicodeBidi },
        PropertyId.WritingMode => s with { WritingMode = source.WritingMode },
        PropertyId.TextOrientation => s with { TextOrientation = source.TextOrientation },
        PropertyId.BackgroundColor => s with { BackgroundColor = source.BackgroundColor },
        PropertyId.ListStyleType => s with { ListStyleType = source.ListStyleType },
        PropertyId.ListStylePosition => s with { ListStylePosition = source.ListStylePosition },
        PropertyId.FlexDirection => s with { FlexDirection = source.FlexDirection },
        PropertyId.FlexWrap => s with { FlexWrap = source.FlexWrap },
        PropertyId.JustifyContent => s with { JustifyContent = source.JustifyContent },
        PropertyId.AlignItems => s with { AlignItems = source.AlignItems },
        PropertyId.AlignSelf => s with { AlignSelf = source.AlignSelf },
        PropertyId.AlignContent => s with { AlignContent = source.AlignContent },
        PropertyId.FlexGrow => s with { FlexGrow = source.FlexGrow },
        PropertyId.FlexShrink => s with { FlexShrink = source.FlexShrink },
        PropertyId.FlexBasis => s with { FlexBasis = source.FlexBasis },
        PropertyId.Order => s with { Order = source.Order },
        PropertyId.RowGap => s with { RowGap = source.RowGap },
        PropertyId.ColumnGap => s with { ColumnGap = source.ColumnGap, ColumnGapIsNormal = source.ColumnGapIsNormal },
        PropertyId.GridTemplateColumns => s with { GridTemplateColumns = source.GridTemplateColumns },
        PropertyId.GridTemplateRows => s with { GridTemplateRows = source.GridTemplateRows },
        PropertyId.GridTemplateAreas => s with { GridTemplateAreas = source.GridTemplateAreas },
        PropertyId.GridAutoColumns => s with { GridAutoColumns = source.GridAutoColumns },
        PropertyId.GridAutoRows => s with { GridAutoRows = source.GridAutoRows },
        PropertyId.GridAutoFlow => s with { GridAutoFlow = source.GridAutoFlow },
        PropertyId.GridRowStart => s with { GridRowStart = source.GridRowStart },
        PropertyId.GridRowEnd => s with { GridRowEnd = source.GridRowEnd },
        PropertyId.GridColumnStart => s with { GridColumnStart = source.GridColumnStart },
        PropertyId.GridColumnEnd => s with { GridColumnEnd = source.GridColumnEnd },
        PropertyId.JustifyItems => s with { JustifyItems = source.JustifyItems },
        PropertyId.JustifySelf => s with { JustifySelf = source.JustifySelf },
        PropertyId.BorderCollapse => s with { BorderCollapse = source.BorderCollapse },
        PropertyId.BorderSpacing => s with { BorderSpacingHorizontal = source.BorderSpacingHorizontal, BorderSpacingVertical = source.BorderSpacingVertical },
        PropertyId.TableLayout => s with { TableLayout = source.TableLayout },
        PropertyId.CaptionSide => s with { CaptionSide = source.CaptionSide },
        PropertyId.EmptyCells => s with { EmptyCells = source.EmptyCells },
        PropertyId.Content => s with { Content = source.Content },
        PropertyId.ListStyleImage => s with { ListStyleImage = source.ListStyleImage },
        PropertyId.CounterReset => s with { CounterReset = source.CounterReset },
        PropertyId.CounterIncrement => s with { CounterIncrement = source.CounterIncrement },
        PropertyId.CounterSet => s with { CounterSet = source.CounterSet },
        PropertyId.Quotes => s with { Quotes = source.Quotes },
        PropertyId.ObjectFit => s with { ObjectFit = source.ObjectFit },
        PropertyId.BoxShadow => s with { BoxShadow = source.BoxShadow },
        PropertyId.TextShadow => s with { TextShadow = source.TextShadow },
        PropertyId.AspectRatio => s with { AspectRatio = source.AspectRatio },
        PropertyId.ObjectPosition => s with { ObjectPositionX = source.ObjectPositionX, ObjectPositionY = source.ObjectPositionY },
        PropertyId.TextOverflow => s with { TextOverflow = source.TextOverflow },
        PropertyId.LineClamp => s with { LineClamp = source.LineClamp },
        PropertyId.WebkitLineClamp => s with { WebkitLineClamp = source.WebkitLineClamp },
        PropertyId.WebkitBoxOrient => s with { WebkitBoxOrient = source.WebkitBoxOrient },
        PropertyId.Transform => s with { Transform = source.Transform },
        PropertyId.ClipPath => s with { ClipPath = source.ClipPath },
        PropertyId.TransformOrigin => s with
        {
            TransformOriginX = source.TransformOriginX, TransformOriginY = source.TransformOriginY, TransformOriginZ = source.TransformOriginZ,
        },
        PropertyId.Perspective => s with { Perspective = source.Perspective },
        PropertyId.PerspectiveOrigin => s with { PerspectiveOriginX = source.PerspectiveOriginX, PerspectiveOriginY = source.PerspectiveOriginY },
        PropertyId.TransformStyle => s with { TransformStyle = source.TransformStyle },
        PropertyId.BackfaceVisibility => s with { BackfaceVisibility = source.BackfaceVisibility },
        PropertyId.Translate => s with { Translate = source.Translate },
        PropertyId.Rotate => s with { Rotate = source.Rotate },
        PropertyId.Scale => s with { Scale = source.Scale },
        PropertyId.OutlineStyle => s with { OutlineStyle = source.OutlineStyle },
        PropertyId.OutlineColor => s with { OutlineColor = source.OutlineColor },
        PropertyId.OutlineOffset => s with { OutlineOffset = source.OutlineOffset },
        PropertyId.Cursor => s with { Cursor = source.Cursor },
        PropertyId.FontStretch => s with { FontStretch = source.FontStretch },
        PropertyId.FontVariantCaps => s with { FontVariantCaps = source.FontVariantCaps },
        PropertyId.FontVariantNumeric => s with { FontVariantNumeric = source.FontVariantNumeric },
        PropertyId.FontVariantLigatures => s with { FontVariantLigatures = source.FontVariantLigatures },
        PropertyId.FontFeatureSettings => s with { FontFeatureSettings = source.FontFeatureSettings },
        PropertyId.FontKerning => s with { FontKerning = source.FontKerning },
        PropertyId.Appearance => s with { Appearance = source.Appearance },
        PropertyId.UserSelect => s with { UserSelect = source.UserSelect },
        PropertyId.PointerEvents => s with { PointerEvents = source.PointerEvents },
        PropertyId.ScrollBehavior => s with { ScrollBehavior = source.ScrollBehavior },
        PropertyId.ScrollSnapType => s with { ScrollSnapAxis = source.ScrollSnapAxis, ScrollSnapStrictness = source.ScrollSnapStrictness },
        PropertyId.ScrollSnapAlign => s with { ScrollSnapAlignBlock = source.ScrollSnapAlignBlock, ScrollSnapAlignInline = source.ScrollSnapAlignInline },
        PropertyId.ScrollSnapStop => s with { ScrollSnapStop = source.ScrollSnapStop },
        PropertyId.ScrollPaddingTop => s with { ScrollPaddingTop = source.ScrollPaddingTop },
        PropertyId.ScrollPaddingRight => s with { ScrollPaddingRight = source.ScrollPaddingRight },
        PropertyId.ScrollPaddingBottom => s with { ScrollPaddingBottom = source.ScrollPaddingBottom },
        PropertyId.ScrollPaddingLeft => s with { ScrollPaddingLeft = source.ScrollPaddingLeft },
        PropertyId.ScrollMarginTop => s with { ScrollMarginTop = source.ScrollMarginTop },
        PropertyId.ScrollMarginRight => s with { ScrollMarginRight = source.ScrollMarginRight },
        PropertyId.ScrollMarginBottom => s with { ScrollMarginBottom = source.ScrollMarginBottom },
        PropertyId.ScrollMarginLeft => s with { ScrollMarginLeft = source.ScrollMarginLeft },
        PropertyId.Filter => s with { Filter = source.Filter },
        PropertyId.BackdropFilter => s with { BackdropFilter = source.BackdropFilter },
        PropertyId.MixBlendMode => s with { MixBlendMode = source.MixBlendMode },
        PropertyId.Isolation => s with { Isolation = source.Isolation },
        PropertyId.ColumnCount => s with { ColumnCount = source.ColumnCount },
        PropertyId.ColumnWidth => s with { ColumnWidth = source.ColumnWidth },
        PropertyId.ColumnFill => s with { ColumnFill = source.ColumnFill },
        PropertyId.ColumnSpan => s with { ColumnSpanAll = source.ColumnSpanAll },
        PropertyId.ColumnRuleWidth => s with { ColumnRuleWidth = source.ColumnRuleWidth },
        PropertyId.ColumnRuleStyle => s with { ColumnRuleStyle = source.ColumnRuleStyle },
        PropertyId.ColumnRuleColor => s with { ColumnRuleColor = source.ColumnRuleColor },
        PropertyId.BreakBefore => s with { BreakBefore = source.BreakBefore },
        PropertyId.BreakAfter => s with { BreakAfter = source.BreakAfter },
        PropertyId.BreakInside => s with { BreakInside = source.BreakInside },
        PropertyId.ContainerType => s with { ContainerType = source.ContainerType },
        PropertyId.ContainerName => s with { ContainerName = source.ContainerName },
        PropertyId.Fill => s with { Fill = source.Fill },
        PropertyId.Stroke => s with { Stroke = source.Stroke },
        PropertyId.StrokeWidth => s with { StrokeWidth = source.StrokeWidth },
        PropertyId.StrokeLinecap => s with { StrokeLinecap = source.StrokeLinecap },
        PropertyId.StrokeLinejoin => s with { StrokeLinejoin = source.StrokeLinejoin },
        PropertyId.StrokeDasharray => s with { StrokeDasharray = source.StrokeDasharray },
        PropertyId.FillOpacity => s with { FillOpacity = source.FillOpacity },
        PropertyId.StrokeOpacity => s with { StrokeOpacity = source.StrokeOpacity },
        PropertyId.FillRule => s with { FillRule = source.FillRule },
        PropertyId.TransitionProperty => s with { TransitionProperty = source.TransitionProperty },
        PropertyId.TransitionDuration => s with { TransitionDuration = source.TransitionDuration },
        PropertyId.TransitionTimingFunction => s with { TransitionTimingFunction = source.TransitionTimingFunction },
        PropertyId.TransitionDelay => s with { TransitionDelay = source.TransitionDelay },
        PropertyId.AnimationName => s with { AnimationName = source.AnimationName },
        PropertyId.AnimationDuration => s with { AnimationDuration = source.AnimationDuration },
        PropertyId.AnimationTimingFunction => s with { AnimationTimingFunction = source.AnimationTimingFunction },
        PropertyId.AnimationIterationCount => s with { AnimationIterationCount = source.AnimationIterationCount },
        PropertyId.AnimationDirection => s with { AnimationDirection = source.AnimationDirection },
        PropertyId.AnimationFillMode => s with { AnimationFillMode = source.AnimationFillMode },
        PropertyId.AnimationPlayState => s with { AnimationPlayState = source.AnimationPlayState },
        PropertyId.AnimationDelay => s with { AnimationDelay = source.AnimationDelay },
        _ => s,
    };

    // The flow-relative longhands set the physical property they map to by this element's writing-mode and direction (CSS
    // Logical Properties 1, §4), so they compute like it; of a flow-relative and a physical declaration of the same side the
    // later in cascade order wins. Without a cascade order the flow-relative one wins.
    private static Dictionary<PropertyId, CssValue> ResolveFlowRelative(Dictionary<PropertyId, CssValue> values, ComputedStyle parentStyle,
        IReadOnlyDictionary<PropertyId, int>? cascadeOrder)
    {
        if (!values.Keys.Any(WritingModes.IsLogical))
        {
            return values;
        }

        var mode = !values.TryGetValue(PropertyId.WritingMode, out var modeValue) ? parentStyle.WritingMode
            : modeValue is CssWideKeyword { Value: WideKeyword.Initial } ? WritingMode.HorizontalTb
            : Enum<WritingMode>(modeValue) ?? parentStyle.WritingMode;
        var direction = !values.TryGetValue(PropertyId.Direction, out var directionValue) ? parentStyle.Direction
            : directionValue is CssWideKeyword { Value: WideKeyword.Initial } ? Direction.Ltr
            : Enum<Direction>(directionValue) ?? parentStyle.Direction;
        var resolved = new Dictionary<PropertyId, CssValue>(values.Count);
        foreach (var (property, value) in values)
        {
            if (!WritingModes.IsLogical(property))
            {
                resolved[property] = value;
            }
        }

        foreach (var (property, value) in values)
        {
            if (!WritingModes.IsLogical(property))
            {
                continue;
            }

            var physical = WritingModes.Physical(property, mode, direction);
            if (values.ContainsKey(physical) && cascadeOrder is not null && cascadeOrder.TryGetValue(physical, out var physicalOrder)
                && cascadeOrder.TryGetValue(property, out var logicalOrder) && physicalOrder > logicalOrder)
            {
                continue;
            }

            resolved[physical] = value;
        }

        return resolved;
    }

    private static Side? BorderSide(PropertyId property, string part) => (property, part) switch
    {
        (PropertyId.BorderTopWidth, "Width") or (PropertyId.BorderTopColor, "Color") => Side.Top,
        (PropertyId.BorderRightWidth, "Width") or (PropertyId.BorderRightColor, "Color") => Side.Right,
        (PropertyId.BorderBottomWidth, "Width") or (PropertyId.BorderBottomColor, "Color") => Side.Bottom,
        (PropertyId.BorderLeftWidth, "Width") or (PropertyId.BorderLeftColor, "Color") => Side.Left,
        _ => null,
    };

    private static float WidthOf(ComputedStyle style, Side side) => side switch
    {
        Side.Top => style.BorderTopWidth,
        Side.Right => style.BorderRightWidth,
        Side.Bottom => style.BorderBottomWidth,
        _ => style.BorderLeftWidth,
    };

    private static bool Visible(BorderStyle style) => style is not (BorderStyle.None or BorderStyle.Hidden);

    private static float? BorderWidth(CssValue value, Lengths lengths) => value switch
    {
        CssKeyword { Value: Keyword.Thin } => 1,
        CssKeyword { Value: Keyword.Medium } => MediumBorder,
        CssKeyword { Value: Keyword.Thick } => 5,
        _ => lengths.Px(value) is { } px && px >= 0 ? px : null,
    };

    private static Display? DisplayOf(CssValue value) => value is not CssKeyword { Value: var keyword } ? null : keyword switch
    {
        Keyword.None => Display.None,
        Keyword.Contents => Display.Contents,
        Keyword.Block => new Display(DisplayOutside.Block, DisplayInside.Flow, false),
        Keyword.FlowRoot => new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false),
        Keyword.Inline => new Display(DisplayOutside.Inline, DisplayInside.Flow, false),
        Keyword.InlineBlock => new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false),
        // The legacy box of WebKit, as browsers lay out the pages that use it: a flow-root block container (ticket #1291).
        Keyword.WebkitBox => new Display(DisplayOutside.Block, DisplayInside.FlowRoot, false, WebkitBox: true),
        Keyword.WebkitInlineBox => new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false, WebkitBox: true),
        Keyword.ListItem => new Display(DisplayOutside.Block, DisplayInside.Flow, true),
        Keyword.Flex => new Display(DisplayOutside.Block, DisplayInside.Flex, false),
        Keyword.InlineFlex => new Display(DisplayOutside.Inline, DisplayInside.Flex, false),
        Keyword.Grid => new Display(DisplayOutside.Block, DisplayInside.Grid, false),
        Keyword.InlineGrid => new Display(DisplayOutside.Inline, DisplayInside.Grid, false),
        Keyword.Table => new Display(DisplayOutside.Block, DisplayInside.Table, false),
        Keyword.InlineTable => new Display(DisplayOutside.Inline, DisplayInside.Table, false),
        Keyword.TableRowGroup => new Display(DisplayOutside.TableRowGroup, DisplayInside.Flow, false),
        Keyword.TableHeaderGroup => new Display(DisplayOutside.TableHeaderGroup, DisplayInside.Flow, false),
        Keyword.TableFooterGroup => new Display(DisplayOutside.TableFooterGroup, DisplayInside.Flow, false),
        Keyword.TableRow => new Display(DisplayOutside.TableRow, DisplayInside.Flow, false),
        Keyword.TableCell => new Display(DisplayOutside.TableCell, DisplayInside.Flow, false),
        Keyword.TableColumnGroup => new Display(DisplayOutside.TableColumnGroup, DisplayInside.Flow, false),
        Keyword.TableColumn => new Display(DisplayOutside.TableColumn, DisplayInside.Flow, false),
        Keyword.TableCaption => new Display(DisplayOutside.TableCaption, DisplayInside.Flow, false),
        _ => null,
    };

    // CSS Display 2.7: inline-level becomes block-level, layout-internal boxes become block.
    private static Display Blockify(Display display) => display.Outside switch
    {
        DisplayOutside.None or DisplayOutside.Contents or DisplayOutside.Block => display,
        DisplayOutside.Inline => display with { Outside = DisplayOutside.Block },
        _ => new Display(DisplayOutside.Block, DisplayInside.Flow, display.ListItem),
    };

    // Grid track lists (CSS Grid 1 §7.2): sizes, line names and repeat() into groups.
    private static GridTrackList? GridTemplate(CssValue value, Lengths lengths)
    {
        if (value is CssKeyword { Value: Keyword.None })
        {
            return GridTrackList.None;
        }

        var items = value is CssList list ? list.Items : [value];
        var groups = new List<GridTrackGroup>();
        var tracks = new List<GridTrackSize>();
        var names = new List<IReadOnlyList<string>> { new List<string>() };
        var autoRepeat = false;
        foreach (var item in items)
        {
            switch (item)
            {
                case CssLineNames lineNames:
                    ((List<string>)names[^1]).AddRange(lineNames.Names);
                    break;
                case CssFunction { Name: "repeat", Arguments: [var countValue, var body] }:
                    if (GridRepeat(countValue, body, lengths) is not { } repeat || (autoRepeat && repeat.Kind != GridRepeatKind.Count))
                    {
                        return null;
                    }

                    autoRepeat |= repeat.Kind != GridRepeatKind.Count;
                    groups.Add(new GridTrackGroup(GridRepeatKind.Count, 1, tracks, names));
                    groups.Add(repeat);
                    tracks = [];
                    names = [new List<string>()];
                    break;
                default:
                    if (GridTrack(item, lengths) is not { } track)
                    {
                        return null;
                    }

                    tracks.Add(track);
                    names.Add(new List<string>());
                    break;
            }
        }

        groups.Add(new GridTrackGroup(GridRepeatKind.Count, 1, tracks, names));
        groups.RemoveAll(g => g.Tracks.Count == 0 && g.LineNames[0].Count == 0);
        if (!groups.Any(g => g.Tracks.Count > 0))
        {
            return null;
        }

        // auto-fill and auto-fit repeat fixed sizes only, and then every other track must be fixed too (§7.2.3.2).
        if (autoRepeat && groups.SelectMany(g => g.Tracks).Any(t => !IsFixed(t)))
        {
            return null;
        }

        return new GridTrackList(groups);
    }

    private static bool IsFixed(GridTrackSize track) =>
        track.Min.Kind is GridBreadthKind.Length or GridBreadthKind.Percentage || track.Max.Kind is GridBreadthKind.Length or GridBreadthKind.Percentage;

    private static GridTrackGroup? GridRepeat(CssValue countValue, CssValue body, Lengths lengths)
    {
        var (kind, count) = countValue switch
        {
            CssInteger { Value: >= 1 } integer => (GridRepeatKind.Count, Math.Min(integer.Value, 10000)),
            CssKeyword { Value: Keyword.AutoFill } => (GridRepeatKind.AutoFill, 0),
            CssKeyword { Value: Keyword.AutoFit } => (GridRepeatKind.AutoFit, 0),
            _ => (GridRepeatKind.Count, 0),
        };
        if (kind == GridRepeatKind.Count && count == 0)
        {
            return null;
        }

        var tracks = new List<GridTrackSize>();
        var names = new List<IReadOnlyList<string>> { new List<string>() };
        foreach (var item in body is CssList list ? list.Items : [body])
        {
            if (item is CssLineNames lineNames)
            {
                ((List<string>)names[^1]).AddRange(lineNames.Names);
            }
            else if (item is not CssFunction { Name: "repeat" } && GridTrack(item, lengths) is { } track)
            {
                tracks.Add(track);
                names.Add(new List<string>());
            }
            else
            {
                return null;
            }
        }

        return tracks.Count == 0 ? null : new GridTrackGroup(kind, count, tracks, names);
    }

    private static GridTrackList? GridAutoTracks(CssValue value, Lengths lengths)
    {
        var tracks = new List<GridTrackSize>();
        foreach (var item in value is CssList list ? list.Items : [value])
        {
            if (GridTrack(item, lengths) is not { } track)
            {
                return null;
            }

            tracks.Add(track);
        }

        return GridTrackList.Of([.. tracks]);
    }

    private static GridTrackSize? GridTrack(CssValue value, Lengths lengths)
    {
        if (value is CssFunction { Name: "minmax", Arguments: [var minValue, var maxValue] })
        {
            return GridBreadthOf(minValue, lengths) is { Kind: not GridBreadthKind.Flex } min && GridBreadthOf(maxValue, lengths) is { } max
                ? new GridTrackSize(min, max)
                : null;
        }

        return GridBreadthOf(value, lengths) switch
        {
            { Kind: GridBreadthKind.Flex } flex => new GridTrackSize(GridBreadth.Auto, flex),
            { } breadth => new GridTrackSize(breadth, breadth),
            null => null,
        };
    }

    private static GridBreadth? GridBreadthOf(CssValue value, Lengths lengths) => value switch
    {
        CssFlex flex => new GridBreadth(GridBreadthKind.Flex, flex.Value),
        CssPercentage { Value: >= 0 } percentage => new GridBreadth(GridBreadthKind.Percentage, percentage.Value),
        CssInteger { Value: 0 } => new GridBreadth(GridBreadthKind.Length, 0),
        CssKeyword { Value: Keyword.Auto } => GridBreadth.Auto,
        CssKeyword { Value: Keyword.MinContent } => new GridBreadth(GridBreadthKind.MinContent, 0),
        CssKeyword { Value: Keyword.MaxContent } => new GridBreadth(GridBreadthKind.MaxContent, 0),
        _ when lengths.Px(value) is { } px && px >= 0 => new GridBreadth(GridBreadthKind.Length, px),
        _ => null,
    };

    // grid-template-areas (§7.3): every string a row of the same number of cells, every name a rectangle.
    private static GridTemplateAreas? GridAreas(CssValue value)
    {
        var rows = new List<string[]>();
        foreach (var item in value is CssList list ? list.Items : [value])
        {
            if (item is not CssString row)
            {
                return null;
            }

            var cells = row.Value.Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .SelectMany(cell => cell.All(c => c == '.') ? ["."] : new[] { cell }).ToArray();
            if (cells.Length == 0 || (rows.Count > 0 && cells.Length != rows[0].Length))
            {
                return null;
            }

            rows.Add(cells);
        }

        var areas = new List<GridNamedArea>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var name = rows[r][c];
                if (name == "." || !seen.Add(name))
                {
                    continue;
                }

                var columnEnd = c;
                while (columnEnd < rows[r].Length && rows[r][columnEnd] == name)
                {
                    columnEnd++;
                }

                var rowEnd = r;
                while (rowEnd < rows.Count && rows[rowEnd][c] == name)
                {
                    rowEnd++;
                }

                areas.Add(new GridNamedArea(name, r + 1, rowEnd + 1, c + 1, columnEnd + 1));
            }
        }

        // Every cell must belong to the rectangle of its name.
        for (var r = 0; r < rows.Count; r++)
        {
            for (var c = 0; c < rows[r].Length; c++)
            {
                var name = rows[r][c];
                if (name != "." && !areas.Any(a => a.Name == name && r + 1 >= a.RowStart && r + 1 < a.RowEnd && c + 1 >= a.ColumnStart && c + 1 < a.ColumnEnd))
                {
                    return null;
                }
            }
        }

        var cellCount = areas.Sum(a => (a.RowEnd - a.RowStart) * (a.ColumnEnd - a.ColumnStart));
        return cellCount == rows.Sum(r => r.Count(cell => cell != ".")) ? new GridTemplateAreas(rows.Count, rows[0].Length, areas) : null;
    }

    private static GridAutoFlow? GridFlow(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.Row } => GridAutoFlow.Row,
        CssKeyword { Value: Keyword.Column } => GridAutoFlow.Column,
        CssKeyword { Value: Keyword.Dense } => GridAutoFlow.RowDense,
        CssList { Items: [CssKeyword { Value: var a }, CssKeyword { Value: var b }] } => (a, b) switch
        {
            (Keyword.Row, Keyword.Dense) or (Keyword.Dense, Keyword.Row) => GridAutoFlow.RowDense,
            (Keyword.Column, Keyword.Dense) or (Keyword.Dense, Keyword.Column) => GridAutoFlow.ColumnDense,
            _ => null,
        },
        _ => null,
    };

    // <grid-line> (§8.3): auto | <custom-ident> | [<integer> && <custom-ident>?] | [span && [<integer> || <custom-ident>]].
    private static GridLine? GridLineOf(CssValue value)
    {
        var items = value is CssList list ? list.Items : [value];
        if (items is [CssKeyword { Value: Keyword.Auto }])
        {
            return default(GridLine);
        }

        var span = false;
        int? number = null;
        string? name = null;
        foreach (var item in items)
        {
            switch (item)
            {
                case CssKeyword { Value: Keyword.Span } when !span:
                    span = true;
                    break;
                case CssInteger integer when number is null && integer.Value != 0:
                    number = Math.Clamp(integer.Value, -10000, 10000);
                    break;
                case CssCustomIdent ident when name is null && !ident.Value.Equals("span", StringComparison.OrdinalIgnoreCase)
                    && !ident.Value.Equals("auto", StringComparison.OrdinalIgnoreCase):
                    name = ident.Value;
                    break;
                default:
                    return null;
            }
        }

        if (span)
        {
            return number is null or > 0 && (number is not null || name is not null)
                ? new GridLine(GridLineKind.Span, number ?? 1, name)
                : null;
        }

        return number is not null || name is not null ? new GridLine(GridLineKind.Line, number ?? 0, name) : null;
    }

    // fill and stroke (SVG 2 §13.2): none, currentcolor (kept as the keyword), a color, or url(#id).
    private static SvgPaint? SvgPaintOf(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.None } => SvgPaint.None,
        CssKeyword { Value: Keyword.CurrentColor } => new SvgPaint(SvgPaintKind.CurrentColor, default),
        CssKeyword { Value: Keyword.Transparent } => new SvgPaint(SvgPaintKind.Color, default),
        CssColorValue color => new SvgPaint(SvgPaintKind.Color, color.Value),
        CssFunction { Name: "url", Arguments: [CssString { Value: var reference }] } => new SvgPaint(SvgPaintKind.Reference, default, reference),
        _ => null,
    };

    // stroke-dasharray: none (empty) or lengths and numbers in px, joined by spaces; null if an item is not a length.
    private static string? DashArray(CssValue value, Lengths lengths)
    {
        if (value is CssKeyword { Value: Keyword.None })
        {
            return string.Empty;
        }

        var items = value is CssList list ? list.Items : [value];
        var dashes = new List<string>(items.Count);
        foreach (var item in items)
        {
            if ((item is CssNumber number ? number.Value : lengths.Px(item)) is not { } px || px < 0)
            {
                return null;
            }

            dashes.Add(px.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return string.Join(' ', dashes);
    }

    // scroll-snap-type's normalised text: "none", or the axis and the strictness.
    private static ComputedStyle SnapType(ComputedStyle s, string text) =>
        text.Split(' ') is [var axis, var strictness] && System.Enum.TryParse<ScrollSnapAxis>(axis, ignoreCase: true, out var snapAxis)
            ? s with
            {
                ScrollSnapAxis = snapAxis,
                ScrollSnapStrictness = strictness == "mandatory" ? ScrollSnapStrictness.Mandatory : ScrollSnapStrictness.Proximity,
            }
            : s with { ScrollSnapAxis = ScrollSnapAxis.None, ScrollSnapStrictness = ScrollSnapStrictness.Proximity };

    private static T? Enum<T>(CssValue value)
        where T : struct, System.Enum =>
        value is CssKeyword { Value: var keyword } && System.Enum.TryParse<T>(keyword.ToString(), ignoreCase: true, out var result)
            ? result
            : null;

    private static IReadOnlyList<string>? FontFamily(CssValue value)
    {
        var items = value is CssList list ? list.Items : [value];
        var result = new List<string>(items.Count);
        foreach (var item in items)
        {
            switch (item)
            {
                case CssString text:
                    result.Add(text.Value);
                    break;
                case CssCustomIdent ident:
                    result.Add(ident.Value);
                    break;
                case CssKeyword { Value: var keyword }:
                    result.Add(keyword switch
                    {
                        Keyword.SansSerif => "sans-serif",
                        Keyword.SystemUi => "system-ui",
                        _ => keyword.ToString().ToLowerInvariant(),
                    });
                    break;
            }
        }

        return result.Count == 0 ? null : result;
    }

    // CSS Fonts 4, 2.2: bolder and lighter relative to the inherited weight.
    private static int? FontWeight(CssValue value, int parent) => value switch
    {
        CssNumber number when number.Value is >= 1 and <= 1000 => (int)MathF.Round(number.Value),
        CssKeyword { Value: Keyword.Normal } => 400,
        CssKeyword { Value: Keyword.Bold } => 700,
        CssKeyword { Value: Keyword.Bolder } => parent < 350 ? 400 : parent < 550 ? 700 : parent < 900 ? 900 : parent,
        CssKeyword { Value: Keyword.Lighter } => parent < 100 ? parent : parent < 550 ? 100 : parent < 750 ? 400 : 700,
        _ => null,
    };

    // CSS Fonts 4, 2.3: the keywords as percentages of the normal width; negative percentages are invalid.
    private static float? FontStretch(CssValue value) => value switch
    {
        CssPercentage percentage when percentage.Value >= 0 => percentage.Value,
        CssKeyword { Value: var keyword } => keyword switch
        {
            Keyword.UltraCondensed => 50,
            Keyword.ExtraCondensed => 62.5f,
            Keyword.Condensed => 75,
            Keyword.SemiCondensed => 87.5f,
            Keyword.Normal => 100,
            Keyword.SemiExpanded => 112.5f,
            Keyword.Expanded => 125,
            Keyword.ExtraExpanded => 150,
            Keyword.UltraExpanded => 200,
            _ => null,
        },
        _ => null,
    };

    // normal, or at most one value of each group: figures, spacing, fractions, plus ordinal and slashed-zero.
    private static FontVariantNumeric? VariantNumeric(CssValue value)
    {
        if (value is CssKeyword { Value: Keyword.Normal })
        {
            return FontVariantNumeric.Normal;
        }

        var result = FontVariantNumeric.Normal;
        foreach (var item in value is CssList list ? list.Items : [value])
        {
            FontVariantNumeric? flag = item is CssKeyword { Value: var keyword } ? keyword switch
            {
                Keyword.LiningNums => FontVariantNumeric.LiningNums,
                Keyword.OldstyleNums => FontVariantNumeric.OldstyleNums,
                Keyword.ProportionalNums => FontVariantNumeric.ProportionalNums,
                Keyword.TabularNums => FontVariantNumeric.TabularNums,
                Keyword.DiagonalFractions => FontVariantNumeric.DiagonalFractions,
                Keyword.StackedFractions => FontVariantNumeric.StackedFractions,
                Keyword.Ordinal => FontVariantNumeric.Ordinal,
                Keyword.SlashedZero => FontVariantNumeric.SlashedZero,
                _ => null,
            } : null;
            if (flag is not { } f || (result & Group(f)) != 0)
            {
                return null;
            }

            result |= f;
        }

        return result;

        static FontVariantNumeric Group(FontVariantNumeric flag) => flag switch
        {
            FontVariantNumeric.LiningNums or FontVariantNumeric.OldstyleNums => FontVariantNumeric.LiningNums | FontVariantNumeric.OldstyleNums,
            FontVariantNumeric.ProportionalNums or FontVariantNumeric.TabularNums => FontVariantNumeric.ProportionalNums | FontVariantNumeric.TabularNums,
            FontVariantNumeric.DiagonalFractions or FontVariantNumeric.StackedFractions => FontVariantNumeric.DiagonalFractions | FontVariantNumeric.StackedFractions,
            _ => flag,
        };
    }

    // normal, none, or at most one value (on or off) of each group: common, discretionary, historical, contextual.
    private static FontVariantLigatures? VariantLigatures(CssValue value)
    {
        switch (value)
        {
            case CssKeyword { Value: Keyword.Normal }:
                return FontVariantLigatures.Normal;
            case CssKeyword { Value: Keyword.None }:
                return FontVariantLigatures.NoLigatures;
        }

        var result = FontVariantLigatures.Normal;
        foreach (var item in value is CssList list ? list.Items : [value])
        {
            (FontVariantLigatures Flag, FontVariantLigatures Group)? entry = item is CssKeyword { Value: var keyword } ? keyword switch
            {
                Keyword.CommonLigatures or Keyword.NoCommonLigatures =>
                    (keyword == Keyword.CommonLigatures ? FontVariantLigatures.CommonLigatures : FontVariantLigatures.NoCommonLigatures,
                        FontVariantLigatures.CommonLigatures | FontVariantLigatures.NoCommonLigatures),
                Keyword.DiscretionaryLigatures or Keyword.NoDiscretionaryLigatures =>
                    (keyword == Keyword.DiscretionaryLigatures ? FontVariantLigatures.DiscretionaryLigatures : FontVariantLigatures.NoDiscretionaryLigatures,
                        FontVariantLigatures.DiscretionaryLigatures | FontVariantLigatures.NoDiscretionaryLigatures),
                Keyword.HistoricalLigatures or Keyword.NoHistoricalLigatures =>
                    (keyword == Keyword.HistoricalLigatures ? FontVariantLigatures.HistoricalLigatures : FontVariantLigatures.NoHistoricalLigatures,
                        FontVariantLigatures.HistoricalLigatures | FontVariantLigatures.NoHistoricalLigatures),
                Keyword.Contextual or Keyword.NoContextual =>
                    (keyword == Keyword.Contextual ? FontVariantLigatures.Contextual : FontVariantLigatures.NoContextual,
                        FontVariantLigatures.Contextual | FontVariantLigatures.NoContextual),
                _ => null,
            } : null;
            if (entry is not { } e || (result & e.Group) != 0)
            {
                return null;
            }

            result |= e.Flag;
        }

        return result;
    }

    // normal (empty) or the list the parser built: per item the tag string and its integer value.
    private static IReadOnlyList<FontFeatureSetting>? FeatureSettings(CssValue value)
    {
        if (value is CssKeyword { Value: Keyword.Normal })
        {
            return [];
        }

        if (value is not CssList { Separator: ListSeparator.Comma } list)
        {
            return null;
        }

        var result = new List<FontFeatureSetting>(list.Items.Count);
        foreach (var item in list.Items)
        {
            if (item is not CssList { Items: [CssString tag, CssInteger setting] })
            {
                return null;
            }

            result.Add(new FontFeatureSetting(tag.Value, setting.Value));
        }

        return result;
    }

    private static TextDecorationLine? DecorationLine(CssValue value)
    {
        var items = value is CssList list ? list.Items : [value];
        var result = TextDecorationLine.None;
        foreach (var item in items)
        {
            result |= item switch
            {
                CssKeyword { Value: Keyword.None } when items.Count == 1 => TextDecorationLine.None,
                CssKeyword { Value: Keyword.Underline } => TextDecorationLine.Underline,
                CssKeyword { Value: Keyword.Overline } => TextDecorationLine.Overline,
                CssKeyword { Value: Keyword.LineThrough } => TextDecorationLine.LineThrough,
                _ => (TextDecorationLine?)null,
            } ?? (TextDecorationLine)0xFF;
        }

        return result == (TextDecorationLine)0xFF || ((byte)result & 0xF8) != 0 ? null : result;
    }

    private static float? Spacing(CssValue value, Lengths lengths) =>
        value is CssKeyword { Value: Keyword.Normal } ? 0 : lengths.Px(value);

    private static LengthPercentage? Gap(CssValue value, Lengths lengths) =>
        value is CssKeyword { Value: Keyword.Normal } ? new LengthPercentage(0, false) : lengths.Lp(value, nonNegative: true);

    private static VerticalAlign? VerticalAlignOf(CssValue value, Lengths lengths) => value switch
    {
        CssPercentage percentage => new VerticalAlign(VerticalAlignKind.Percentage, percentage.Value),
        CssKeyword => Enum<VerticalAlignKind>(value) is { } kind and not (VerticalAlignKind.Length or VerticalAlignKind.Percentage)
            ? new VerticalAlign(kind, 0)
            : null,
        _ => lengths.Px(value) is { } px ? new VerticalAlign(VerticalAlignKind.Length, px) : null,
    };

    private static AspectRatio? AspectRatioOf(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.Auto } => default(AspectRatio),
        CssList { Separator: ListSeparator.Slash, Items: [CssNumber width, CssNumber height] } => Ratio(width.Value, height.Value, false),
        CssList { Items: [CssKeyword { Value: Keyword.Auto }, CssList { Items: [CssNumber width, CssNumber height] }] } => Ratio(width.Value, height.Value, true),
        _ => null,
    };

    // A degenerate ratio (a zero on either side) behaves as auto.
    private static AspectRatio Ratio(float width, float height, bool preferNatural) =>
        width > 0 && height > 0 ? new AspectRatio(width / height, preferNatural) : new AspectRatio(0, preferNatural);

    // object-position with one or two values (keywords, lengths, percentages); the three- and four-value forms drop it.
    private static (LengthPercentage X, LengthPercentage Y)? ObjectPositionOf(CssValue value, Lengths lengths)
    {
        var center = new LengthPercentage(50, true);
        if (value is not CssList { Items: [var first, var second] })
        {
            return value is CssKeyword { Value: Keyword.Top or Keyword.Bottom }
                ? (center, BackgroundPosition(value, lengths, Keyword.Top, Keyword.Bottom)!.Value)
                : BackgroundPosition(value, lengths, Keyword.Left, Keyword.Right) is { } x ? (x, center) : null;
        }

        if (first is CssKeyword { Value: Keyword.Top or Keyword.Bottom } || second is CssKeyword { Value: Keyword.Left or Keyword.Right })
        {
            (first, second) = (second, first);
        }

        return BackgroundPosition(first, lengths, Keyword.Left, Keyword.Right) is { } px
            && BackgroundPosition(second, lengths, Keyword.Top, Keyword.Bottom) is { } py
            ? (px, py)
            : null;
    }

    // The content items of a content value as DeclarationMapper builds it (#1237); empty for none, null for normal.
    private static ContentItem[]? ContentOf(CssValue value)
    {
        if (value is CssKeyword { Value: Keyword.None })
        {
            return [];
        }

        var items = value switch
        {
            CssString text => [text],
            CssList list => list.Items,
            _ => (IReadOnlyList<CssValue>)[],
        };
        if (items.Count == 0)
        {
            return null;
        }

        var result = new List<ContentItem>(items.Count);
        foreach (var item in items)
        {
            switch (item)
            {
                case CssString text:
                    result.Add(new ContentString(text.Value));
                    break;
                case CssKeyword { Value: var quote and (Keyword.OpenQuote or Keyword.CloseQuote or Keyword.NoOpenQuote or Keyword.NoCloseQuote) }:
                    result.Add(new QuoteContent(quote switch
                    {
                        Keyword.OpenQuote => QuoteKind.Open,
                        Keyword.CloseQuote => QuoteKind.Close,
                        Keyword.NoOpenQuote => QuoteKind.NoOpen,
                        _ => QuoteKind.NoClose,
                    }));
                    break;
                case CssFunction { Name: "counter" or "counters", Arguments: [CssCustomIdent name, ..] } counter:
                    var separator = counter.Name == "counters" && counter.Arguments is [_, CssString between, ..] ? between.Value : null;
                    var style = counter.Arguments[^1] is CssKeyword keyword ? ListStyle(keyword) ?? ListStyleType.Decimal : ListStyleType.Decimal;
                    result.Add(new CounterContent(name.Value, separator, style));
                    break;
                default:
                    return null;
            }
        }

        return [.. result];
    }

    // counter-reset, counter-increment, counter-set as DeclarationMapper builds them; the default value where none is written.
    private static CounterChange[]? CountersOf(CssValue value, int defaultValue) => value switch
    {
        CssKeyword { Value: Keyword.None } => [],
        CssList list => [.. list.Items.OfType<CssFunction>().Select(f => new CounterChange(
            ((CssCustomIdent)f.Arguments[0]).Value,
            f.Arguments is [_, CssInteger number] ? number.Value : f.Name == "reversed" ? null : defaultValue,
            f.Name == "reversed"))],
        _ => null,
    };

    private static ListStyleType? ListStyle(CssValue value) => value switch
    {
        CssKeyword { Value: Keyword.LowerLatin } => ListStyleType.LowerAlpha,
        CssKeyword { Value: Keyword.UpperLatin } => ListStyleType.UpperAlpha,
        _ => Enum<ListStyleType>(value),
    };

    /// <summary>none, or a comma list of shadows as the mapper builds them; null drops the declaration.</summary>
    private static Shadow[]? Shadows(CssValue value, Lengths lengths, Color currentColor)
    {
        if (value is CssKeyword { Value: Keyword.None })
        {
            return [];
        }

        if (value is not CssList { Separator: ListSeparator.Comma, Items: var items })
        {
            return null;
        }

        var shadows = new Shadow[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not CssList { Items: var parts })
            {
                return null;
            }

            var inset = false;
            var color = currentColor;
            var isCurrentColor = true;
            var px = new List<float>(4);
            foreach (var part in parts)
            {
                switch (part)
                {
                    case CssKeyword { Value: Keyword.Inset }:
                        inset = true;
                        break;
                    case CssKeyword { Value: Keyword.CurrentColor }:
                        color = currentColor;
                        isCurrentColor = true;
                        break;
                    case CssColorValue given:
                        color = given.Value;
                        isCurrentColor = false;
                        break;
                    default:
                        if (lengths.Px(part) is not { } length)
                        {
                            return null;
                        }

                        px.Add(length);
                        break;
                }
            }

            // Two to four lengths; a negative blur is invalid (CSS Backgrounds 3, §7.1).
            if (px.Count is < 2 or > 4 || (px.Count > 2 && px[2] < 0))
            {
                return null;
            }

            shadows[i] = new Shadow(px[0], px[1], px.Count > 2 ? px[2] : 0, px.Count > 3 ? px[3] : 0, color, inset, isCurrentColor);
        }

        return shadows;
    }

    /// <summary>The shadows with every currentcolor resolved against the color; the same list when none has currentcolor.</summary>
    private static IReadOnlyList<Shadow> WithCurrentColor(IReadOnlyList<Shadow> shadows, Color color)
    {
        if (!shadows.Any(shadow => shadow.IsCurrentColor && shadow.Color != color))
        {
            return shadows;
        }

        return [.. shadows.Select(shadow => shadow.IsCurrentColor ? shadow with { Color = color } : shadow)];
    }

    /// <summary>
    /// The functions of filter or backdrop-filter (Filter Effects 1, §13): lengths in px, angles in degrees, percentages as
    /// factors; grayscale, invert, opacity and sepia clamp to 1. Null if one cannot be computed.
    /// </summary>
    private static FilterFunction[]? Filters(CssValue value, Lengths lengths, Color currentColor)
    {
        if (value is CssKeyword { Value: Keyword.None })
        {
            return [];
        }

        var items = value is CssList { Separator: ListSeparator.Space } list ? list.Items : [value];
        var filters = new FilterFunction[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not CssFunction { Name: var name, Arguments: var arguments })
            {
                return null;
            }

            FilterFunction? filter = (name, arguments) switch
            {
                ("blur", [var radius]) when lengths.Px(radius) is { } px => new FilterFunction(FilterKind.Blur, px),
                ("hue-rotate", [var angle]) when Degrees(angle) is { } degrees => new FilterFunction(FilterKind.HueRotate, degrees),
                ("drop-shadow", { Count: 3 or 4 }) => DropShadow(arguments, lengths, currentColor),
                (_, [var amount]) when FilterAmount(name) is { } kind && Factor(amount) is { } factor =>
                    new FilterFunction(kind, kind is FilterKind.Grayscale or FilterKind.Invert or FilterKind.Opacity or FilterKind.Sepia
                        ? Math.Clamp(factor, 0, 1)
                        : factor),
                _ => null,
            };
            if (filter is null)
            {
                return null;
            }

            filters[i] = filter;
        }

        return filters;
    }

    private static FilterKind? FilterAmount(string name) => name switch
    {
        "brightness" => FilterKind.Brightness,
        "contrast" => FilterKind.Contrast,
        "grayscale" => FilterKind.Grayscale,
        "invert" => FilterKind.Invert,
        "opacity" => FilterKind.Opacity,
        "saturate" => FilterKind.Saturate,
        "sepia" => FilterKind.Sepia,
        _ => null,
    };

    // drop-shadow's arguments: two or three lengths, then the colour.
    private static FilterFunction? DropShadow(IReadOnlyList<CssValue> arguments, Lengths lengths, Color currentColor)
    {
        var px = new float[3];
        var color = arguments[^1];
        for (var i = 0; i < arguments.Count - 1; i++)
        {
            if (lengths.Px(arguments[i]) is not { } length)
            {
                return null;
            }

            px[i] = length;
        }

        var (resolved, isCurrentColor) = color is CssColorValue given ? (given.Value, false) : (currentColor, true);
        return new FilterFunction(FilterKind.DropShadow, 0)
        {
            Shadow = new Shadow(px[0], px[1], Math.Max(0, px[2]), 0, resolved, false, isCurrentColor),
        };
    }

    /// <summary>The functions of transform with lengths in px and angles in degrees; null if one cannot be computed.</summary>
    private static List<TransformFunction>? TransformList(CssValue value, Lengths lengths)
    {
        var items = value is CssList list ? list.Items : [value];
        var result = new List<TransformFunction>(items.Count);
        foreach (var item in items)
        {
            if (item is not CssFunction function || TransformFunctionOf(function, lengths) is not { } computed)
            {
                return null;
            }

            result.Add(computed);
        }

        return result;
    }

    private static TransformFunction? TransformFunctionOf(CssFunction function, Lengths lengths)
    {
        var zero = new LengthPercentage(0, false);
        var args = function.Arguments;
        return (function.Name, args.Count) switch
        {
            ("translate", 1) when TransformLength(args[0], lengths) is { } x => new TranslateTransform(x, zero),
            ("translate", 2) when TransformLength(args[0], lengths) is { } x && TransformLength(args[1], lengths) is { } y => new TranslateTransform(x, y),
            ("translatex", 1) when TransformLength(args[0], lengths) is { } x => new TranslateTransform(x, zero),
            ("translatey", 1) when TransformLength(args[0], lengths) is { } y => new TranslateTransform(zero, y),
            ("scale", 1) when Factor(args[0]) is { } f => new ScaleTransform(f, f),
            ("scale", 2) when Factor(args[0]) is { } x && Factor(args[1]) is { } y => new ScaleTransform(x, y),
            ("scalex", 1) when Factor(args[0]) is { } x => new ScaleTransform(x, 1),
            ("scaley", 1) when Factor(args[0]) is { } y => new ScaleTransform(1, y),
            ("rotate", 1) when Degrees(args[0]) is { } a => new RotateTransform(a),
            ("skew", 1) when Degrees(args[0]) is { } x => new SkewTransform(x, 0),
            ("skew", 2) when Degrees(args[0]) is { } x && Degrees(args[1]) is { } y => new SkewTransform(x, y),
            ("skewx", 1) when Degrees(args[0]) is { } x => new SkewTransform(x, 0),
            ("skewy", 1) when Degrees(args[0]) is { } y => new SkewTransform(0, y),
            ("matrix", 6) when args.All(a => a is CssNumber) => new MatrixTransform(Number(args[0]), Number(args[1]), Number(args[2]),
                Number(args[3]), Number(args[4]), Number(args[5])),
            ("translate3d", 3) when TransformLength(args[0], lengths) is { } x && TransformLength(args[1], lengths) is { } y
                && ZLength(args[2], lengths) is { } z => new TranslateTransform(x, y, z),
            ("translatez", 1) when ZLength(args[0], lengths) is { } z => new TranslateTransform(zero, zero, z),
            ("scale3d", 3) when Factor(args[0]) is { } x && Factor(args[1]) is { } y && Factor(args[2]) is { } z => new ScaleTransform(x, y, z),
            ("scalez", 1) when Factor(args[0]) is { } z => new ScaleTransform(1, 1, z),
            ("rotate3d", 4) when args.Take(3).All(a => a is CssNumber) && Degrees(args[3]) is { } a =>
                new RotateTransform(a, Number(args[0]), Number(args[1]), Number(args[2])),
            ("rotatex", 1) when Degrees(args[0]) is { } a => new RotateTransform(a, 1, 0, 0),
            ("rotatey", 1) when Degrees(args[0]) is { } a => new RotateTransform(a, 0, 1, 0),
            ("rotatez", 1) when Degrees(args[0]) is { } a => new RotateTransform(a),
            ("perspective", 1) when args[0] is CssKeyword { Value: Keyword.None } => new PerspectiveTransform(null),
            ("perspective", 1) when ZLength(args[0], lengths) is { } d => new PerspectiveTransform(d),
            ("matrix3d", 16) when args.All(a => a is CssNumber) => new Matrix3DTransform([.. args.Select(Number)]),
            _ => null,
        };

        static float Number(CssValue value) => ((CssNumber)value).Value;
    }

    // A z length in px (no percentage); a unitless zero is 0.
    private static float? ZLength(CssValue value, Lengths lengths) => value is CssNumber { Value: 0 } ? 0 : lengths.Px(value);

    // A unitless zero is the length 0.
    private static LengthPercentage? TransformLength(CssValue value, Lengths lengths) =>
        value is CssNumber { Value: 0 } ? new LengthPercentage(0, false) : lengths.Lp(value);

    private static float? Factor(CssValue value) => value switch
    {
        CssNumber number => number.Value,
        CssPercentage percentage => percentage.Value / 100,
        _ => null,
    };

    /// <summary>An angle in degrees (CSS Values 4, §7.1); a unitless zero is 0deg.</summary>
    private static float? Degrees(CssValue value) => value switch
    {
        CssAngle { Unit: AngleUnit.Deg } angle => angle.Value,
        CssAngle { Unit: AngleUnit.Rad } angle => angle.Value * 180 / MathF.PI,
        CssAngle { Unit: AngleUnit.Grad } angle => angle.Value * 0.9f,
        CssAngle { Unit: AngleUnit.Turn } angle => angle.Value * 360,
        CssNumber { Value: 0 } => 0,
        _ => null,
    };

    /// <summary>
    /// transform-origin (CSS Transforms 1, §6): one or two keywords, lengths or percentages; a vertical keyword first is swapped.
    /// A third value is the z offset, read by the caller.
    /// </summary>
    private static (LengthPercentage X, LengthPercentage Y)? Origin(CssValue value, Lengths lengths)
    {
        var center = new LengthPercentage(50, true);
        var items = value is CssList list ? list.Items : [value];
        if (items.Count == 1)
        {
            return items[0] switch
            {
                CssKeyword { Value: Keyword.Top or Keyword.Bottom } => Vertical(items[0], lengths) is { } y ? (center, y) : null,
                _ => Horizontal(items[0], lengths) is { } x ? (x, center) : null,
            };
        }

        if (items.Count is not (2 or 3))
        {
            return null;
        }

        var (first, second) = items[0] is CssKeyword { Value: Keyword.Top or Keyword.Bottom } || items[1] is CssKeyword { Value: Keyword.Left or Keyword.Right }
            ? (items[1], items[0])
            : (items[0], items[1]);
        return Horizontal(first, lengths) is { } h && Vertical(second, lengths) is { } v ? (h, v) : null;
    }

    private static LengthPercentage? Horizontal(CssValue value, Lengths lengths) => value switch
    {
        CssKeyword { Value: Keyword.Left } => new LengthPercentage(0, true),
        CssKeyword { Value: Keyword.Center } => new LengthPercentage(50, true),
        CssKeyword { Value: Keyword.Right } => new LengthPercentage(100, true),
        CssKeyword => null,
        _ => TransformLength(value, lengths),
    };

    private static LengthPercentage? Vertical(CssValue value, Lengths lengths) => value switch
    {
        CssKeyword { Value: Keyword.Top } => new LengthPercentage(0, true),
        CssKeyword { Value: Keyword.Center } => new LengthPercentage(50, true),
        CssKeyword { Value: Keyword.Bottom } => new LengthPercentage(100, true),
        CssKeyword => null,
        _ => TransformLength(value, lengths),
    };

    private static int Span(string? attribute, int min, int max) =>
        int.TryParse(attribute?.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var span) && span >= min
            ? Math.Min(span, max)
            : 1;

    /// <summary>Length resolution against the element's font size, the root's font size and the viewport.</summary>
    private readonly record struct Lengths(float FontSize, float RootFontSize, StyleEnvironment Environment)
    {
        /// <summary>The style computation the lengths belong to: its element's ancestor query containers size the cq units (#1242).</summary>
        public StyleContext? Context { get; init; }

        public float? Px(CssValue value) => value switch
        {
            CssLength length => Px(length),
            CssCalc calc => calc.Terms.Sum(Px),
            CssMath math => Compute(math.Expression) is CalcLength { Unit: LengthUnit.Px } px ? px.Value : null,
            _ => null,
        };

        public LengthPercentageAuto? Lpa(CssValue value, bool nonNegative = false) => value switch
        {
            CssKeyword { Value: Keyword.Auto } => new LengthPercentageAuto(0, LengthKind.Auto),
            CssPercentage percentage when !nonNegative || percentage.Value >= 0 => new LengthPercentageAuto(percentage.Value, LengthKind.Percentage),
            CssCalc or CssMath => MathValue(value, nonNegative) switch
            {
                CalcLength length => new LengthPercentageAuto(length.Value, LengthKind.Length),
                CalcPercentage percentage => new LengthPercentageAuto(percentage.Value, LengthKind.Percentage),
                var calc => new LengthPercentageAuto(0, LengthKind.Percentage) { Calc = calc },
            },
            _ when Px(value) is { } px && (!nonNegative || px >= 0) => new LengthPercentageAuto(px, LengthKind.Length),
            _ => null,
        };

        /// <summary>width, height, min-width, min-height: auto, a length, a percentage or a sizing keyword.</summary>
        public LengthPercentageAuto? Size(CssValue value) => value switch
        {
            CssKeyword { Value: Keyword.MinContent } => new LengthPercentageAuto(0, LengthKind.MinContent),
            CssKeyword { Value: Keyword.MaxContent } => new LengthPercentageAuto(0, LengthKind.MaxContent),
            CssKeyword { Value: Keyword.FitContent } => new LengthPercentageAuto(0, LengthKind.FitContent),
            CssFitContent { Limit: var limit } when Px(limit) is { } px && px >= 0 => new LengthPercentageAuto(px, LengthKind.FitContentLength),
            _ => Lpa(value, nonNegative: true),
        };

        /// <summary>max-width, max-height: none, a length, a percentage or a sizing keyword.</summary>
        public MaxSize? MaxSizeOf(CssValue value) => value is CssKeyword { Value: Keyword.Auto } ? null
            : value is CssCalc or CssMath ? Max(value)
            : Size(value) is { Kind: not LengthKind.Auto } size ? new MaxSize(size.Value, size.Kind)
            : Max(value);

        public LengthPercentage? Lp(CssValue value, bool nonNegative = false) => value switch
        {
            CssPercentage percentage when !nonNegative || percentage.Value >= 0 => new LengthPercentage(percentage.Value, true),
            CssCalc or CssMath => MathValue(value, nonNegative) switch
            {
                CalcLength length => new LengthPercentage(length.Value, false),
                CalcPercentage percentage => new LengthPercentage(percentage.Value, true),
                var calc => new LengthPercentage(0, true) { Calc = calc },
            },
            _ when Px(value) is { } px && (!nonNegative || px >= 0) => new LengthPercentage(px, false),
            _ => null,
        };

        public MaxSize? Max(CssValue value) => value switch
        {
            CssKeyword { Value: Keyword.None } => new MaxSize(0, LengthKind.None),
            CssPercentage { Value: >= 0 } percentage => new MaxSize(percentage.Value, LengthKind.Percentage),
            CssCalc or CssMath => MathValue(value, nonNegative: true) switch
            {
                CalcLength length => new MaxSize(length.Value, LengthKind.Length),
                CalcPercentage percentage => new MaxSize(percentage.Value, LengthKind.Percentage),
                var calc => new MaxSize(0, LengthKind.Percentage) { Calc = calc },
            },
            _ when Px(value) is { } px && px >= 0 => new MaxSize(px, LengthKind.Length),
            _ => null,
        };

        /// <summary>
        /// A math value at computed-value time: lengths in px, percentages kept, folded where no percentage is left.
        /// A property that takes no negative values clamps the result at 0 (CSS Values 4, 10.12).
        /// </summary>
        private CalcNode MathValue(CssValue value, bool nonNegative)
        {
            var node = value is CssMath math ? Compute(math.Expression) : new CalcLength(Px(value) ?? 0, LengthUnit.Px);
            return !nonNegative ? node
                : node switch
                {
                    CalcLength length => length with { Value = Math.Max(0, length.Value) },
                    CalcPercentage percentage => percentage with { Value = Math.Max(0, percentage.Value) },
                    _ => new CalcMax(node, new CalcLength(0, LengthUnit.Px)),
                };
        }

        /// <summary>Lengths of the expression in px; subtrees without percentages and sums of percentages folded to one node.</summary>
        public CalcNode Compute(CalcNode node)
        {
            CalcNode result = node switch
            {
                CalcLength length => new CalcLength(Px(new CssLength(length.Value, length.Unit)), LengthUnit.Px),
                CalcSum sum => new CalcSum(Compute(sum.Left), Compute(sum.Right)),
                CalcProduct product => new CalcProduct(Compute(product.Value), product.Factor),
                CalcMin min => new CalcMin(Compute(min.Left), Compute(min.Right)),
                CalcMax max => new CalcMax(Compute(max.Left), Compute(max.Right)),
                _ => node,
            };

            return result switch
            {
                CalcSum { Left: CalcLength, Right: CalcLength } or CalcProduct { Value: CalcLength }
                    or CalcMin { Left: CalcLength, Right: CalcLength } or CalcMax { Left: CalcLength, Right: CalcLength } =>
                    new CalcLength(result.Resolve(0), LengthUnit.Px),
                CalcSum { Left: CalcPercentage a, Right: CalcPercentage b } => new CalcPercentage(a.Value + b.Value),
                CalcProduct { Value: CalcPercentage p } => new CalcPercentage(p.Value * ((CalcProduct)result).Factor),
                _ => result,
            };
        }

        public CornerRadius? Radius(CssValue value) => value switch
        {
            CssList { Items: [var h, var v] } when Lp(h, true) is { } horizontal && Lp(v, true) is { } vertical => new CornerRadius(horizontal, vertical),
            _ when Lp(value, true) is { } both => new CornerRadius(both, both),
            _ => null,
        };

        private float Px(CssLength length)
        {
            var viewport = Environment.ViewportCssPx;
            return length.Unit switch
            {
                LengthUnit.Em => length.Value * FontSize,
                LengthUnit.Rem => length.Value * RootFontSize,

                // Without font metrics in the style engine: the CSS Values 4 fallback of 0.5em for ex and ch.
                LengthUnit.Ex or LengthUnit.Ch => length.Value * FontSize / 2,
                LengthUnit.Vw => length.Value * viewport.Width / 100,
                LengthUnit.Vh => length.Value * viewport.Height / 100,
                LengthUnit.VMin => length.Value * Math.Min(viewport.Width, viewport.Height) / 100,
                LengthUnit.VMax => length.Value * Math.Max(viewport.Width, viewport.Height) / 100,
                LengthUnit.Cqw or LengthUnit.Cqi => length.Value * ContainerSize(width: true) / 100,
                LengthUnit.Cqh or LengthUnit.Cqb => length.Value * ContainerSize(width: false) / 100,
                LengthUnit.CqMin => length.Value * Math.Min(ContainerSize(width: true), ContainerSize(width: false)) / 100,
                LengthUnit.CqMax => length.Value * Math.Max(ContainerSize(width: true), ContainerSize(width: false)) / 100,
                _ => AbsoluteToPx(length) ?? 0,
            };
        }

        // CSS Conditional 5, 6.5: the content-box width (or height) of the nearest ancestor query container with size
        // containment on that axis, from the last layout; the small viewport (here: the viewport) without one. A container
        // whose size is not known yet counts with the viewport too, until the layout after it hands the size in.
        private float ContainerSize(bool width)
        {
            var viewport = width ? Environment.ViewportCssPx.Width : Environment.ViewportCssPx.Height;
            if (Context is not { } context)
            {
                return viewport;
            }

            context.UsesContainerUnits = true;
            for (var ancestor = context.ContainerQueryStart; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                if (ElementStyle.Of(ancestor)?.Style.ContainerType is { } type
                    && (type == ContainerType.Size || (width && type == ContainerType.InlineSize)))
                {
                    return context.ContainerSizes is { } sizes && sizes.TryGetValue(ancestor, out var size)
                        ? width ? size.Width : size.Height
                        : viewport;
                }
            }

            return viewport;
        }
    }
}
