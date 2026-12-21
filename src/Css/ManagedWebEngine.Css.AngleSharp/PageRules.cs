using System.Globalization;
using System.Text;
using AngleSharp.Css.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// @page (CSS Paged Media 3, #1301). AngleSharp keeps @page rules but drops their page selector and the size descriptor, so
/// each @page block is taken out of the text before parsing and replaced by <c>@page{--mwe-page:N}</c>; the mapped rule reads
/// its selector and declarations from block N. The margin boxes in a block (@top-center { ... }, #1455) are taken out of its
/// body and mapped as the rule's margin box rules.
/// </summary>
internal static class PageRules
{
    private const string Marker = "--mwe-page";

    /// <summary>The @page blocks of <paramref name="text"/> in order, and the text with each block replaced by its marker.</summary>
    public static IReadOnlyList<(string Selector, string Body, IReadOnlyList<(string Name, string Body)> MarginBoxes)> Extract(string text, out string rewritten)
    {
        rewritten = text;
        if (!text.Contains("@page", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var pages = new List<(string, string, IReadOnlyList<(string, string)>)>();
        var output = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var at = text.IndexOf("@page", i, StringComparison.OrdinalIgnoreCase);
            if (at < 0 || at + 5 < text.Length && (char.IsLetterOrDigit(text[at + 5]) || text[at + 5] is '-' or '_'))
            {
                if (at < 0)
                {
                    output.Append(text, i, text.Length - i);
                    break;
                }

                output.Append(text, i, at + 5 - i);
                i = at + 5;
                continue;
            }

            var open = text.IndexOf('{', at);
            if (open < 0)
            {
                output.Append(text, i, text.Length - i);
                break;
            }

            // The block ends at its matching brace; nested blocks are margin boxes: "@name { declarations }".
            var depth = 0;
            var close = open;
            var body = new StringBuilder();
            var marginBoxes = new List<(string, string)>();
            var boxName = new StringBuilder();
            var boxBody = new StringBuilder();
            for (; close < text.Length; close++)
            {
                var c = text[close];
                if (c == '{')
                {
                    if (++depth == 2)
                    {
                        boxName.Clear();
                        boxBody.Clear();
                        // The prelude ("@top-center ") is the end of the body so far: move it to the box's name.
                        var prelude = body.ToString();
                        var atSign = prelude.LastIndexOf('@');
                        if (atSign >= 0)
                        {
                            boxName.Append(prelude[(atSign + 1)..].Trim());
                            body.Length = atSign;
                            body.Append(';');
                        }
                    }
                    else if (depth > 2)
                    {
                        boxBody.Append(c);
                    }
                }
                else if (c == '}' && --depth == 0)
                {
                    break;
                }
                else if (c == '}' && depth == 1)
                {
                    if (boxName.Length > 0)
                    {
                        marginBoxes.Add((boxName.ToString(), boxBody.ToString()));
                    }
                }
                else if (depth == 1)
                {
                    body.Append(c);
                }
                else if (depth >= 2)
                {
                    boxBody.Append(c);
                }
            }

            output.Append(text, i, at - i);
            output.Append(CultureInfo.InvariantCulture, $"@page{{{Marker}:{pages.Count}}}");
            pages.Add((text[(at + 5)..open].Trim(), DropMarginBoxPreludes(body.ToString()), marginBoxes));
            i = Math.Min(close + 1, text.Length);
        }

        rewritten = output.ToString();
        return pages;
    }

    // An at-rule without a block left in the body ("@top-center;"): cut it out.
    private static string DropMarginBoxPreludes(string body)
    {
        var at = body.IndexOf('@');
        while (at >= 0)
        {
            var end = at + 1;
            while (end < body.Length && (char.IsLetterOrDigit(body[end]) || body[end] == '-'))
            {
                end++;
            }

            body = body[..at] + ";" + body[end..];
            at = body.IndexOf('@');
        }

        return body;
    }

    /// <summary>The block number of a rewritten @page rule; null for a rule without marker.</summary>
    public static int? Index(ICssPageRule rule) =>
        int.TryParse(rule.Style.GetPropertyValue(Marker), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ? index : null;

    /// <summary>The rule of a block; null for a page selector the engine does not know (the whole rule is invalid then).</summary>
    public static PageRule? Map((string Selector, string Body, IReadOnlyList<(string Name, string Body)> MarginBoxes) page,
        Func<string, ICssStyleDeclaration?> parse, Url baseUrl)
    {
        PageSelector selector;
        switch (page.Selector.ToLowerInvariant())
        {
            case "":
                selector = PageSelector.None;
                break;
            case ":first":
                selector = PageSelector.First;
                break;
            case ":left":
                selector = PageSelector.Left;
                break;
            case ":right":
                selector = PageSelector.Right;
                break;
            default:
                return null;
        }

        PageSize? size = null;
        var rest = new StringBuilder();
        foreach (var declaration in page.Body.Split(';'))
        {
            var colon = declaration.IndexOf(':');
            if (colon > 0 && declaration[..colon].Trim().Equals("size", StringComparison.OrdinalIgnoreCase))
            {
                size = ParseSize(declaration[(colon + 1)..]) ?? size;
            }
            else
            {
                rest.Append(declaration).Append(';');
            }
        }

        var style = parse(rest.ToString());
        var declarations = style is null ? new DeclarationBlock([]) : DeclarationMapper.Map(style, baseUrl);
        var marginBoxes = new List<PageMarginRule>();
        foreach (var (name, body) in page.MarginBoxes)
        {
            // An unknown margin box name drops that rule only (Paged Media 3, §4.2).
            if (MarginBoxName(name) is { } boxName)
            {
                var boxStyle = parse(body);
                marginBoxes.Add(new PageMarginRule(boxName, boxStyle is null ? new DeclarationBlock([]) : DeclarationMapper.Map(boxStyle, baseUrl)));
            }
        }

        return new PageRule(selector, size, declarations) { MarginBoxes = marginBoxes };
    }

    private static PageMarginBoxName? MarginBoxName(string name) => name.ToLowerInvariant() switch
    {
        "top-left-corner" => PageMarginBoxName.TopLeftCorner,
        "top-left" => PageMarginBoxName.TopLeft,
        "top-center" => PageMarginBoxName.TopCenter,
        "top-right" => PageMarginBoxName.TopRight,
        "top-right-corner" => PageMarginBoxName.TopRightCorner,
        "right-top" => PageMarginBoxName.RightTop,
        "right-middle" => PageMarginBoxName.RightMiddle,
        "right-bottom" => PageMarginBoxName.RightBottom,
        "bottom-right-corner" => PageMarginBoxName.BottomRightCorner,
        "bottom-right" => PageMarginBoxName.BottomRight,
        "bottom-center" => PageMarginBoxName.BottomCenter,
        "bottom-left" => PageMarginBoxName.BottomLeft,
        "bottom-left-corner" => PageMarginBoxName.BottomLeftCorner,
        "left-bottom" => PageMarginBoxName.LeftBottom,
        "left-middle" => PageMarginBoxName.LeftMiddle,
        "left-top" => PageMarginBoxName.LeftTop,
        _ => null,
    };

    // size: auto | <length>{1,2} | [<page-size> || portrait | landscape]. Null for an invalid value (the declaration is dropped).
    internal static PageSize? ParseSize(string value)
    {
        var tokens = value.Replace("!important", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 1 && tokens[0].Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return new PageSize(null, null, null);
        }

        var lengths = new List<CssLength>();
        PageOrientation? orientation = null;
        (CssLength, CssLength)? named = null;
        foreach (var token in tokens)
        {
            var lower = token.ToLowerInvariant();
            if (lower is "portrait" or "landscape" && orientation is null)
            {
                orientation = lower == "portrait" ? PageOrientation.Portrait : PageOrientation.Landscape;
            }
            else if (PaperSize(lower) is { } paper && named is null && lengths.Count == 0)
            {
                named = paper;
            }
            else if (Length(lower) is { } length && named is null && orientation is null && lengths.Count < 2)
            {
                lengths.Add(length);
            }
            else
            {
                return null;
            }
        }

        return (named, lengths.Count) switch
        {
            ({ } paper, _) => new PageSize(paper.Item1, paper.Item2, orientation),
            (null, 1) => new PageSize(lengths[0], lengths[0], null),
            (null, 2) => new PageSize(lengths[0], lengths[1], null),
            _ when orientation is not null => new PageSize(null, null, orientation),
            _ => null,
        };
    }

    private static (CssLength, CssLength)? PaperSize(string name) => name switch
    {
        "a5" => (Mm(148), Mm(210)),
        "a4" => (Mm(210), Mm(297)),
        "a3" => (Mm(297), Mm(420)),
        "b5" => (Mm(176), Mm(250)),
        "b4" => (Mm(250), Mm(353)),
        "jis-b5" => (Mm(182), Mm(257)),
        "jis-b4" => (Mm(257), Mm(364)),
        "letter" => (In(8.5f), In(11)),
        "legal" => (In(8.5f), In(14)),
        "ledger" => (In(11), In(17)),
        _ => null,
    };

    private static CssLength Mm(float value) => new(value, LengthUnit.Mm);

    private static CssLength In(float value) => new(value, LengthUnit.In);

    private static CssLength? Length(string token)
    {
        var unitStart = token.Length;
        while (unitStart > 0 && char.IsLetter(token[unitStart - 1]))
        {
            unitStart--;
        }

        if (!float.TryParse(token[..unitStart], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number <= 0)
        {
            return null;
        }

        LengthUnit? unit = token[unitStart..] switch
        {
            "px" => LengthUnit.Px,
            "pt" => LengthUnit.Pt,
            "pc" => LengthUnit.Pc,
            "cm" => LengthUnit.Cm,
            "mm" => LengthUnit.Mm,
            "in" => LengthUnit.In,
            "q" => LengthUnit.Q,
            "em" => LengthUnit.Em,
            "rem" => LengthUnit.Rem,
            _ => null,
        };
        return unit is { } u ? new CssLength(number, u) : null;
    }
}
