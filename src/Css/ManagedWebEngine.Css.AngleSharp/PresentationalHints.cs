using System.Globalization;
using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The presentational hints of HTML attributes (HTML standard, Rendering section 15): bgcolor, align, valign, the table
/// attributes, &lt;font&gt;, hr, body, img and list attributes, and the width and height attributes of embedded content
/// (img, video, input type=image, embed, object, iframe; 15.4.3), with aspect-ratio: auto w / h for img, video and input
/// type=image. The width and height attributes of an outer &lt;svg&gt; map to width and height as SVG presentation
/// attributes. The hints are written as CSS declarations and parsed by the CSS parser; the cascade treats them as author
/// declarations with specificity 0 before every author sheet, so any author width, height or aspect-ratio wins.
/// Not mapped: frames, marquee, form controls, vlink and alink (:visited and :active never match), and the width and
/// height of a picture's source element (the style engine does not know which source the img took).
/// </summary>
internal static class PresentationalHints
{
    // The presentation attributes of SVG elements that inline SVG's serialisation writes back (SVG 2 §6.6, ticket #1267).
    private static readonly string[] SvgPresentationAttributes =
    [
        "fill", "stroke", "stroke-width", "stroke-linecap", "stroke-linejoin", "stroke-dasharray", "opacity", "fill-opacity",
        "stroke-opacity", "fill-rule", "display", "visibility", "color",
    ];

    // The text of the current Of on this thread, reused so an element without hints allocates nothing (#1618).
    [ThreadStatic]
    private static StringBuilder? t_css;

    public static DeclarationBlock? Of(Element element, ICssParser parser, StyleEnvironment environment)
    {
        var css = t_css ??= new StringBuilder();
        css.Clear();
        if (element.NamespaceUri == Namespaces.Svg)
        {
            // Presentation attributes are author-level declarations below every author rule (SVG 2 §6.6); a value that
            // could end the declaration is ignored.
            foreach (var name in SvgPresentationAttributes)
            {
                if (element.GetAttribute(name) is { Length: > 0 } value && value.AsSpan().IndexOfAny(";{}!") < 0)
                {
                    css.Append(name).Append(':').Append(value).Append(';');
                }
            }

            // An outer <svg>'s width and height are presentation attributes for the CSS width and height (SVG 2 §8.2, as in
            // Chrome), so author CSS wins over them; a plain number is in px.
            if (element.IsOuterSvg)
            {
                SvgDimension(css, "width", element.GetAttribute("width"));
                SvgDimension(css, "height", element.GetAttribute("height"));
            }
        }

        if (!element.IsHtml && css.Length == 0)
        {
            return null;
        }

        switch (element.IsHtml ? element.LocalName : null)
        {
            case "body":
                Color(css, "background-color", element.GetAttribute("bgcolor"), parser);
                Color(css, "color", element.GetAttribute("text"), parser);
                Body(element, css);
                break;
            case "a":
                if (element.HasAttribute("href") && element.NodeDocument.Body?.GetAttribute("link") is { } link)
                {
                    Color(css, "color", link, parser);
                }

                break;
            case "font":
                Font(element, css, parser, environment);
                break;
            case "div":
                TextAlign(css, element.GetAttribute("align"), middleIsCenter: true);
                break;
            case "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                TextAlign(css, element.GetAttribute("align"), middleIsCenter: false);
                break;
            case "caption":
                Caption(element, css);
                break;
            case "iframe":
                // HTML rendering 15.4.3: the width and height attributes of iframe map to the dimension properties.
                Dimension(css, "width", element.GetAttribute("width"), ignoreZero: false);
                Dimension(css, "height", element.GetAttribute("height"), ignoreZero: false);
                break;
            case "table":
                Table(element, css, parser);
                break;
            case "thead" or "tbody" or "tfoot" or "tr":
                Color(css, "background-color", element.GetAttribute("bgcolor"), parser);
                TextAlign(css, element.GetAttribute("align"), middleIsCenter: true);
                VerticalAlign(css, element.GetAttribute("valign"));
                if (element.LocalName == "tr")
                {
                    Dimension(css, "height", element.GetAttribute("height"), ignoreZero: false);
                }

                break;
            case "td" or "th":
                Cell(element, css, parser);
                break;
            case "col":
                Dimension(css, "width", element.GetAttribute("width"), ignoreZero: false);
                VerticalAlign(css, element.GetAttribute("valign"));
                break;
            case "colgroup":
                VerticalAlign(css, element.GetAttribute("valign"));
                break;
            case "img":
                Image(element, css);
                EmbeddedDimensions(element, css, aspectRatio: true);
                break;
            case "video":
                EmbeddedDimensions(element, css, aspectRatio: true);
                break;
            case "input" when string.Equals(element.GetAttribute("type"), "image", StringComparison.OrdinalIgnoreCase):
                EmbeddedDimensions(element, css, aspectRatio: true);
                break;
            case "embed" or "object":
                EmbeddedDimensions(element, css, aspectRatio: false);
                break;
            case "hr":
                Rule(element, css);
                break;
            case "ul":
                ListType(css, element.GetAttribute("type"), ordered: false, unordered: true);
                break;
            case "ol":
                ListType(css, element.GetAttribute("type"), ordered: true, unordered: false);
                // HTML §4.4.5: the first item shows start; a reversed list counts down (#1237).
                if (ListInteger(element.GetAttribute("start")) is { } start)
                {
                    css.Append(element.HasAttribute("reversed")
                        ? string.Create(CultureInfo.InvariantCulture, $"counter-reset: reversed(list-item) {Math.Min((long)start + 1, int.MaxValue)};")
                        : string.Create(CultureInfo.InvariantCulture, $"counter-reset: list-item {Math.Max((long)start - 1, int.MinValue)};"));
                }

                break;
            case "li":
                ListType(css, element.GetAttribute("type"), ordered: true, unordered: true);
                // HTML §4.4.8: the item's ordinal value (#1237).
                if (ListInteger(element.GetAttribute("value")) is { } value)
                {
                    css.Append(CultureInfo.InvariantCulture, $"counter-set: list-item {value};");
                }

                break;
        }

        if (css.Length == 0)
        {
            return null;
        }

        var document = element.NodeDocument;
        return parser.ParseDeclarations(css.ToString(), new CssParseOptions(document.Url, CssOrigin.Author) { Mode = document.Mode });
    }

    // The rules for parsing integers (HTML §2.3.4.1): leading white space, an optional sign, digits; the rest is ignored.
    private static int? ListInteger(string? value)
    {
        var text = (value ?? string.Empty).AsSpan().TrimStart(" \t\n\f\r");
        var digits = text.StartsWith("-") || text.StartsWith("+") ? 1 : 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        return int.TryParse(text[..digits], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    /// <summary>The rules for parsing a legacy colour value (HTML standard, 2.3.6); null on error.</summary>
    public static Color? ParseLegacyColor(string? value, ICssParser parser)
    {
        if (value is null)
        {
            return null;
        }

        var input = value.Trim(' ', '\t', '\n', '\f', '\r');
        if (input.Length == 0 || input.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (input.All(char.IsAsciiLetter)
            && parser.ParseDeclarations("color: " + input, new CssParseOptions(UserAgentStyleSheet.BaseUrl, CssOrigin.Author)).Declarations is [{ Value: CssColorValue named }])
        {
            return named.Value;
        }

        if (input.Length == 4 && input[0] == '#' && input.Skip(1).All(char.IsAsciiHexDigit))
        {
            return new Color((byte)(Hex(input[1]) * 17), (byte)(Hex(input[2]) * 17), (byte)(Hex(input[3]) * 17), 255);
        }

        var digits = new StringBuilder();
        foreach (var rune in input.EnumerateRunes())
        {
            if (rune.Value > 0xFFFF)
            {
                digits.Append("00");
            }
            else
            {
                digits.Append((char)rune.Value);
            }
        }

        if (digits.Length > 128)
        {
            digits.Length = 128;
        }

        if (digits.Length > 0 && digits[0] == '#')
        {
            digits.Remove(0, 1);
        }

        for (var i = 0; i < digits.Length; i++)
        {
            if (!char.IsAsciiHexDigit(digits[i]))
            {
                digits[i] = '0';
            }
        }

        while (digits.Length == 0 || digits.Length % 3 != 0)
        {
            digits.Append('0');
        }

        var text = digits.ToString();
        var length = text.Length / 3;
        string[] components = [text[..length], text[length..(2 * length)], text[(2 * length)..]];
        if (length > 8)
        {
            for (var i = 0; i < 3; i++)
            {
                components[i] = components[i][(length - 8)..];
            }

            length = 8;
        }

        while (length > 2 && components.All(c => c[0] == '0'))
        {
            for (var i = 0; i < 3; i++)
            {
                components[i] = components[i][1..];
            }

            length--;
        }

        if (length > 2)
        {
            for (var i = 0; i < 3; i++)
            {
                components[i] = components[i][..2];
            }
        }

        return new Color(
            (byte)int.Parse(components[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            (byte)int.Parse(components[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            (byte)int.Parse(components[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            255);
    }

    private static void Body(Element body, StringBuilder css)
    {
        // 15.3.2: marginheight/marginwidth win over topmargin, rightmargin, bottommargin and leftmargin.
        Pixels(css, "margin-top", body.GetAttribute("marginheight") ?? body.GetAttribute("topmargin"));
        Pixels(css, "margin-right", body.GetAttribute("marginwidth") ?? body.GetAttribute("rightmargin"));
        Pixels(css, "margin-bottom", body.GetAttribute("marginheight") ?? body.GetAttribute("bottommargin"));
        Pixels(css, "margin-left", body.GetAttribute("marginwidth") ?? body.GetAttribute("leftmargin"));
        if (body.GetAttribute("background") is { Length: > 0 } background)
        {
            css.Append("background-image: url(").Append(CssString(background)).Append(");");
        }
    }

    private static void Font(Element font, StringBuilder css, ICssParser parser, StyleEnvironment environment)
    {
        Color(css, "color", font.GetAttribute("color"), parser);
        if (font.GetAttribute("face") is { } face)
        {
            var families = face.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(f => f.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_') && !char.IsAsciiDigit(f[0]) ? f : CssString(f))
                .ToList();
            if (families.Count > 0)
            {
                css.Append("font-family: ").Append(string.Join(", ", families)).Append(';');
            }
        }

        if (LegacyFontSize(font.GetAttribute("size")) is { } size)
        {
            // 15.3.4: 1 x-small, 2 small, 3 medium, 4 large, 5 x-large, 6 xx-large, 7 xxx-large (three times medium).
            css.Append("font-size: ").Append(size switch
            {
                1 => "x-small",
                2 => "small",
                3 => "medium",
                4 => "large",
                5 => "x-large",
                6 => "xx-large",
                _ => Px(environment.DefaultFontSizePx * 3),
            }).Append(';');
        }
    }

    // The rules for parsing a legacy font size (HTML standard, 15.3.4): an optional sign makes it relative to 3.
    private static int? LegacyFontSize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var position = SkipWhitespace(value, 0);
        var sign = position < value.Length && value[position] is '+' or '-' ? value[position++] : ' ';
        var start = position;
        while (position < value.Length && char.IsAsciiDigit(value[position]))
        {
            position++;
        }

        if (position == start)
        {
            return null;
        }

        var number = int.TryParse(value.AsSpan(start, Math.Min(position - start, 9)), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : int.MaxValue;
        var size = sign switch
        {
            '+' => 3L + number,
            '-' => 3L - number,
            _ => number,
        };
        return (int)Math.Clamp(size, 1, 7);
    }

    private static void Caption(Element caption, StringBuilder css)
    {
        switch (caption.GetAttribute("align")?.ToLowerInvariant())
        {
            case "top":
                css.Append("caption-side: top;");
                break;
            case "bottom":
                css.Append("caption-side: bottom;");
                break;
            default:
                TextAlign(css, caption.GetAttribute("align"), middleIsCenter: false);
                break;
        }
    }

    private static void Table(Element table, StringBuilder css, ICssParser parser)
    {
        Color(css, "background-color", table.GetAttribute("bgcolor"), parser);
        switch (table.GetAttribute("align")?.ToLowerInvariant())
        {
            case "left":
                css.Append("float: left;");
                break;
            case "right":
                css.Append("float: right;");
                break;
            case "center":
                css.Append("margin-left: auto; margin-right: auto;");
                break;
        }

        if (TableBorder(table) is { } border)
        {
            css.Append("border-width: ").Append(Px(border)).Append(';');
            if (border > 0)
            {
                css.Append("border-style: outset;");
            }
        }

        if (NonNegativeInteger(table.GetAttribute("cellspacing")) is { } spacing)
        {
            css.Append("border-spacing: ").Append(Px(spacing)).Append(';');
        }

        Dimension(css, "width", table.GetAttribute("width"), ignoreZero: true);
        Dimension(css, "height", table.GetAttribute("height"), ignoreZero: false);
    }

    private static void Cell(Element cell, StringBuilder css, ICssParser parser)
    {
        Color(css, "background-color", cell.GetAttribute("bgcolor"), parser);
        TextAlign(css, cell.GetAttribute("align"), middleIsCenter: true);
        VerticalAlign(css, cell.GetAttribute("valign"));
        var width = cell.GetAttribute("width");
        Dimension(css, "width", width, ignoreZero: true);
        Dimension(css, "height", cell.GetAttribute("height"), ignoreZero: true);

        // 15.3.8: nowrap does not apply when the width attribute is a non-zero length (not a percentage).
        if (cell.HasAttribute("nowrap") && ParseDimension(width) is not { Percentage: false, Value: > 0 })
        {
            css.Append("white-space: nowrap;");
        }

        if (TableOf(cell) is not { } table)
        {
            return;
        }

        if (NonNegativeInteger(table.GetAttribute("cellpadding")) is { } padding)
        {
            css.Append("padding: ").Append(Px(padding)).Append(';');
        }

        if (TableBorder(table) is > 0)
        {
            css.Append("border-width: 1px; border-style: inset;");
        }
    }

    // The table of a cell as the standard's selectors see it: table > tr > td or table > (thead|tbody|tfoot) > tr > td.
    private static Element? TableOf(Element cell)
    {
        if (cell.ParentElement is not { LocalName: "tr", IsHtml: true } row)
        {
            return null;
        }

        var parent = row.ParentElement;
        if (parent is { LocalName: "thead" or "tbody" or "tfoot", IsHtml: true })
        {
            parent = parent.ParentElement;
        }

        return parent is { LocalName: "table", IsHtml: true } ? parent : null;
    }

    // The border attribute of a table: a non-negative integer, 1 if it is present but cannot be parsed.
    private static int? TableBorder(Element table) =>
        table.GetAttribute("border") is { } border ? NonNegativeInteger(border) ?? 1 : null;

    private static void Image(Element image, StringBuilder css)
    {
        switch (image.GetAttribute("align")?.ToLowerInvariant())
        {
            case "left":
                css.Append("float: left;");
                break;
            case "right":
                css.Append("float: right;");
                break;
            case "top":
                css.Append("vertical-align: top;");
                break;
            case "middle" or "absmiddle" or "abscenter":
                css.Append("vertical-align: middle;");
                break;
            case "bottom" or "baseline":
                css.Append("vertical-align: baseline;");
                break;
            case "texttop":
                css.Append("vertical-align: text-top;");
                break;
            case "absbottom":
                css.Append("vertical-align: bottom;");
                break;
        }

        if (NonNegativeInteger(image.GetAttribute("border")) is { } border)
        {
            css.Append("border-width: ").Append(Px(border)).Append("; border-style: solid;");
        }

        if (ParseDimension(image.GetAttribute("hspace")) is { } hspace)
        {
            css.Append("margin-left: ").Append(hspace.Css).Append("; margin-right: ").Append(hspace.Css).Append(';');
        }

        if (ParseDimension(image.GetAttribute("vspace")) is { } vspace)
        {
            css.Append("margin-top: ").Append(vspace.Css).Append("; margin-bottom: ").Append(vspace.Css).Append(';');
        }
    }

    // HTML rendering 15.4.3: width and height map to the dimension properties; when both are non-percentage dimensions they
    // also map to aspect-ratio: auto w / h (img, video, input type=image), so the box keeps that ratio until the natural
    // ratio is known. A degenerate ratio (a zero) behaves as auto and is left out.
    private static void EmbeddedDimensions(Element element, StringBuilder css, bool aspectRatio)
    {
        var width = element.GetAttribute("width");
        var height = element.GetAttribute("height");
        Dimension(css, "width", width, ignoreZero: false);
        Dimension(css, "height", height, ignoreZero: false);
        if (aspectRatio
            && ParseDimension(width) is { Percentage: false, Value: > 0 } w
            && ParseDimension(height) is { Percentage: false, Value: > 0 } h)
        {
            css.Append("aspect-ratio: auto ").Append(w.Value.ToString(CultureInfo.InvariantCulture)).Append(" / ")
                .Append(h.Value.ToString(CultureInfo.InvariantCulture)).Append(';');
        }
    }

    // A width or height presentation attribute of an outer <svg>: a number is in px, a length or percentage is taken as it is;
    // a value that could end the declaration is ignored, and one the CSS parser rejects drops out there.
    private static void SvgDimension(StringBuilder css, string property, string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.AsSpan().IndexOfAny(";{}!") >= 0)
        {
            return;
        }

        css.Append(property).Append(':')
            .Append(float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? Px(number) : text).Append(';');
    }

    private static void Rule(Element rule, StringBuilder css)
    {
        switch (rule.GetAttribute("align")?.ToLowerInvariant())
        {
            case "left":
                css.Append("margin-left: 0; margin-right: auto;");
                break;
            case "right":
                css.Append("margin-left: auto; margin-right: 0;");
                break;
            case "center":
                css.Append("margin-left: auto; margin-right: auto;");
                break;
        }

        var solid = rule.HasAttribute("color") || rule.HasAttribute("noshade");
        if (solid)
        {
            css.Append("border-style: solid;");
        }

        if (NonNegativeInteger(rule.GetAttribute("size")) is { } size)
        {
            if (solid)
            {
                css.Append("border-width: ").Append(Px(size / 2f)).Append(';');
            }
            else if (size == 1)
            {
                css.Append("border-bottom-width: 0;");
            }
            else if (size > 1)
            {
                css.Append("height: ").Append(Px(size - 2)).Append(';');
            }
        }

        Dimension(css, "width", rule.GetAttribute("width"), ignoreZero: true);
    }

    // 15.3.7: ol and li take 1, a, A, i, I (case-sensitive); ul and li take none, disc, circle, square (any case).
    private static void ListType(StringBuilder css, string? type, bool ordered, bool unordered)
    {
        var value = type switch
        {
            "1" when ordered => "decimal",
            "a" when ordered => "lower-alpha",
            "A" when ordered => "upper-alpha",
            "i" when ordered => "lower-roman",
            "I" when ordered => "upper-roman",
            _ when unordered && type?.ToLowerInvariant() is "none" or "disc" or "circle" or "square" => type.ToLowerInvariant(),
            _ => null,
        };
        if (value is not null)
        {
            css.Append("list-style-type: ").Append(value).Append(';');
        }
    }

    private static void TextAlign(StringBuilder css, string? align, bool middleIsCenter)
    {
        var value = align?.ToLowerInvariant() switch
        {
            "left" => "left",
            "right" => "right",
            "center" => "center",
            "middle" when middleIsCenter => "center",
            "justify" => "justify",
            _ => null,
        };
        if (value is not null)
        {
            css.Append("text-align: ").Append(value).Append(';');
        }
    }

    private static void VerticalAlign(StringBuilder css, string? valign)
    {
        if (valign?.ToLowerInvariant() is "top" or "middle" or "bottom" or "baseline")
        {
            css.Append("vertical-align: ").Append(valign.ToLowerInvariant()).Append(';');
        }
    }

    private static void Color(StringBuilder css, string property, string? value, ICssParser parser)
    {
        if (ParseLegacyColor(value, parser) is { } color)
        {
            css.Append(property).Append(": #")
                .Append(color.R.ToString("x2", CultureInfo.InvariantCulture))
                .Append(color.G.ToString("x2", CultureInfo.InvariantCulture))
                .Append(color.B.ToString("x2", CultureInfo.InvariantCulture))
                .Append(';');
        }
    }

    // "Maps to the pixel length property": a non-negative integer in px.
    private static void Pixels(StringBuilder css, string property, string? value)
    {
        if (NonNegativeInteger(value) is { } pixels)
        {
            css.Append(property).Append(": ").Append(Px(pixels)).Append(';');
        }
    }

    // "Maps to the dimension property (ignoring zero)": a length in px or a percentage.
    private static void Dimension(StringBuilder css, string property, string? value, bool ignoreZero)
    {
        if (ParseDimension(value) is { } dimension && !(ignoreZero && dimension.Value == 0))
        {
            css.Append(property).Append(": ").Append(dimension.Css).Append(';');
        }
    }

    // The rules for parsing non-negative integers (HTML standard, 2.3.4.2).
    private static int? NonNegativeInteger(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var position = SkipWhitespace(value, 0);
        var negative = false;
        if (position < value.Length && value[position] is '+' or '-')
        {
            negative = value[position] == '-';
            position++;
        }

        var start = position;
        while (position < value.Length && char.IsAsciiDigit(value[position]))
        {
            position++;
        }

        if (position == start)
        {
            return null;
        }

        var number = int.TryParse(value.AsSpan(start, position - start), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : int.MaxValue;
        return negative && number != 0 ? null : number;
    }

    // The rules for parsing dimension values (HTML standard, 2.3.4.4).
    private static (float Value, bool Percentage, string Css)? ParseDimension(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var start = SkipWhitespace(value, 0);
        var position = start;
        while (position < value.Length && char.IsAsciiDigit(value[position]))
        {
            position++;
        }

        if (position == start)
        {
            return null;
        }

        if (position + 1 < value.Length && value[position] == '.' && char.IsAsciiDigit(value[position + 1]))
        {
            position++;
            while (position < value.Length && char.IsAsciiDigit(value[position]))
            {
                position++;
            }
        }

        if (!float.TryParse(value.AsSpan(start, position - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var percentage = position < value.Length && value[position] == '%';
        return (number, percentage, percentage ? number.ToString(CultureInfo.InvariantCulture) + "%" : Px(number));
    }

    private static int SkipWhitespace(string value, int position)
    {
        while (position < value.Length && value[position] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            position++;
        }

        return position;
    }

    private static string Px(float value) => value.ToString(CultureInfo.InvariantCulture) + "px";

    private static string CssString(string value)
    {
        var result = new StringBuilder("\"");
        foreach (var c in value)
        {
            if (c is '"' or '\\' or '\n' or '\r' or '\f')
            {
                result.Append('\\').Append(((int)c).ToString("x", CultureInfo.InvariantCulture)).Append(' ');
            }
            else
            {
                result.Append(c);
            }
        }

        return result.Append('"').ToString();
    }

    private static int Hex(char c) => int.Parse(c.ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
