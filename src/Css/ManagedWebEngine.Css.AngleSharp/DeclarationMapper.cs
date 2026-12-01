using System.Globalization;
using AngleSharp.Css.Dom;
using ManagedWebEngine.Primitives;
using AsColor = AngleSharp.Css.Values.CssColorValue;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Maps AngleSharp's longhand declarations to the own <see cref="Declaration"/>s. AngleSharp has expanded the shorthands;
/// colors come from its typed color value, everything else from its normalized serialization. Values the own model
/// cannot express (calc(), var(), gradients, unknown keywords) drop the declaration (design 4.3.1 and Q7).
/// </summary>
internal static class DeclarationMapper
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
        ["background-color"] = PropertyId.BackgroundColor,
        ["background-image"] = PropertyId.BackgroundImage,
        ["background-repeat"] = PropertyId.BackgroundRepeat,
        ["background-position-x"] = PropertyId.BackgroundPositionX,
        ["background-position-y"] = PropertyId.BackgroundPositionY,
        ["background-size"] = PropertyId.BackgroundSize,
        ["list-style-type"] = PropertyId.ListStyleType,
        ["list-style-position"] = PropertyId.ListStylePosition,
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
        ["font-stretch"] = PropertyId.FontStretch,
        ["font-variant-caps"] = PropertyId.FontVariantCaps,
        ["font-variant-numeric"] = PropertyId.FontVariantNumeric,
        ["font-variant-ligatures"] = PropertyId.FontVariantLigatures,
        ["font-feature-settings"] = PropertyId.FontFeatureSettings,
        ["font-kerning"] = PropertyId.FontKerning,
    };

    // The longhands of the font-variant shorthand (CSS Fonts 4, 6.11), in the order it resets them.
    private static readonly PropertyId[] FontVariantLonghands =
        [PropertyId.FontVariantCaps, PropertyId.FontVariantNumeric, PropertyId.FontVariantLigatures];

    // Properties whose unitless numbers stay numbers; elsewhere a unitless 0 is the length 0px.
    private static readonly HashSet<PropertyId> NumberProperties =
    [
        PropertyId.Opacity, PropertyId.FlexGrow, PropertyId.FlexShrink, PropertyId.LineHeight, PropertyId.FontWeight,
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
    ];

    public static DeclarationBlock Map(ICssStyleDeclaration style, Url baseUrl)
    {
        var result = new List<Declaration>();
        string? repeatX = null, repeatY = null;
        var repeatImportant = false;
        foreach (var property in style)
        {
            var name = property.Name.ToLowerInvariant();
            var text = property.Value?.Trim() ?? string.Empty;
            switch (name)
            {
                case "background-repeat-x":
                    repeatX = text;
                    repeatImportant = property.IsImportant;
                    continue;
                case "background-repeat-y":
                    repeatY = text;
                    repeatImportant = property.IsImportant;
                    continue;
                case "white-space":
                    AddWhiteSpace(result, text, property.IsImportant);
                    continue;
                case "overflow":
                    AddOverflow(result, text, property.IsImportant);
                    continue;
                case "font-variant":
                    AddFontVariant(result, text, property.IsImportant);
                    continue;
            }

            if (Properties.TryGetValue(name, out var id) && MapValue(id, text, property.RawValue, baseUrl) is { } value)
            {
                result.Add(new Declaration(id, value, property.IsImportant));
            }
        }

        if (repeatX is not null && repeatY is not null && CombineRepeat(repeatX, repeatY) is { } repeat)
        {
            result.Add(new Declaration(PropertyId.BackgroundRepeat, repeat, repeatImportant));
        }

        return new DeclarationBlock(result);
    }

    private static CssValue? MapValue(PropertyId id, string text, ICssValue? raw, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            return wide;
        }

        if (text.Contains("var(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A font shorthand without a stretch part leaves the longhand empty: it resets it to its initial value.
        if (text.Length == 0 && id == PropertyId.FontStretch)
        {
            return new CssWideKeyword(Css.WideKeyword.Initial);
        }

        if (text.Contains("calc(", StringComparison.OrdinalIgnoreCase))
        {
            // calc() on lengths only, and only where a length can stand (ticket #1125); percentages drop it.
            return LengthProperties.Contains(id) ? CalcParser.Parse(text, MapLength) : null;
        }

        switch (id)
        {
            case PropertyId.Color or PropertyId.BackgroundColor or PropertyId.TextDecorationColor
                or PropertyId.BorderTopColor or PropertyId.BorderRightColor or PropertyId.BorderBottomColor or PropertyId.BorderLeftColor:
                return MapColor(text, raw);
            case PropertyId.FontFamily:
                return MapFontFamily(text);
            case PropertyId.BackgroundImage:
                return MapBackgroundImage(text, baseUrl);
            case PropertyId.Content:
                return MapContent(text);
            case PropertyId.FontFeatureSettings:
                return MapFeatureSettings(text);
            case PropertyId.ZIndex or PropertyId.Order:
                return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer)
                    ? new CssInteger(integer)
                    : MapKeyword(text);
        }

        var tokens = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1)
        {
            return MapToken(id, tokens[0]);
        }

        var items = new List<CssValue>(tokens.Length);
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

    private static CssValue? MapColor(string text, ICssValue? raw)
    {
        if (text.Equals("currentcolor", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.CurrentColor);
        }

        return raw is AsColor color ? new CssColorValue(new Color(color.R, color.G, color.B, color.A)) : null;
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

    private static CssValue? MapBackgroundImage(string text, Url baseUrl)
    {
        // M1 paints one layer (design 4.3.3): the first one.
        var first = text.Split(',', 2)[0].Trim();
        if (first.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        if (!first.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || !first.EndsWith(')'))
        {
            return null;
        }

        var inner = first[4..^1].Trim();
        var href = Unquote(inner) ?? inner;
        return Url.TryParse(href, baseUrl, out var url) && url is not null ? new CssUrl(url) : null;
    }

    private static CssValue? MapContent(string text)
    {
        if (Unquote(text) is { } quoted)
        {
            return new CssString(quoted);
        }

        // M1: string content only (design Q7); none and normal are keywords.
        return MapKeyword(text) is CssKeyword { Value: Keyword.None or Keyword.Normal } keyword ? keyword : null;
    }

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
        _ => null,
    };

    private static string? Unquote(string text) =>
        text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0]
            ? text[1..^1].Replace("\\" + text[0], text[0].ToString(), StringComparison.Ordinal)
            : null;
}
