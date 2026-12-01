using System.Globalization;
using AngleSharp.Css.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Maps an AngleSharp @font-face rule to <see cref="FontFaceRule"/> (CSS Fonts 4, section 4). AngleSharp keeps the
/// descriptors as text; this reads font-family, src, font-weight, font-style, font-stretch, unicode-range and
/// font-display from it. A rule without a family or without a usable source is dropped (null).
/// </summary>
internal static class FontFaceMapper
{
    public static FontFaceRule? Map(ICssFontFaceRule rule, Url baseUrl)
    {
        var descriptors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (rule is IEnumerable<ICssProperty> properties)
        {
            foreach (var property in properties)
            {
                descriptors[property.Name] = property.Value;
            }
        }

        if (!descriptors.TryGetValue("font-family", out var familyText) || Unquote(familyText.Trim()) is not { Length: > 0 } family)
        {
            return null;
        }

        var sources = descriptors.TryGetValue("src", out var src) ? MapSources(src, baseUrl) : [];
        if (sources.Count == 0)
        {
            return null;
        }

        var (minWeight, maxWeight) = descriptors.TryGetValue("font-weight", out var weight) ? MapRange(weight, MapWeight, 400) : (400, 400);
        var (minStretch, maxStretch) = descriptors.TryGetValue("font-stretch", out var stretch) ? MapRange(stretch, MapStretch, 100) : (100, 100);
        return new FontFaceRule(family, sources)
        {
            MinWeight = minWeight,
            MaxWeight = maxWeight,
            Style = descriptors.TryGetValue("font-style", out var style) ? MapStyle(style) : FontStyle.Normal,
            MinStretch = minStretch,
            MaxStretch = maxStretch,
            UnicodeRanges = descriptors.TryGetValue("unicode-range", out var ranges) ? MapUnicodeRanges(ranges) : [],
            Display = descriptors.TryGetValue("font-display", out var display) ? MapDisplay(display) : FontDisplay.Auto,
        };
    }

    private static List<FontFaceSource> MapSources(string text, Url baseUrl)
    {
        var sources = new List<FontFaceSource>();
        foreach (var entry in SplitTopLevel(text, ','))
        {
            var rest = entry.Trim();
            if (TakeFunction(ref rest, "url") is { } href)
            {
                var format = TakeFunction(ref rest, "format")?.ToLowerInvariant();
                if (Url.TryParse(href, baseUrl, out var url) && url is not null)
                {
                    sources.Add(new FontFaceSource(url, null, format));
                }
            }
            else if (TakeFunction(ref rest, "local") is { Length: > 0 } local)
            {
                sources.Add(new FontFaceSource(null, local, null));
            }
        }

        return sources;
    }

    /// <summary>The unquoted argument of <paramref name="name"/>(...) at the start of the text; the text moves past it.</summary>
    private static string? TakeFunction(ref string text, string name)
    {
        if (!text.StartsWith(name + "(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var end = text.IndexOf(')', name.Length + 1);
        if (end < 0)
        {
            return null;
        }

        var argument = Unquote(text[(name.Length + 1)..end].Trim());
        text = text[(end + 1)..].Trim();
        return argument;
    }

    private static (int Min, int Max) MapRange(string text, Func<string, int?> map, int fallback)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 2 || map(parts[0]) is not { } first)
        {
            return (fallback, fallback);
        }

        if (parts.Length == 1)
        {
            return (first, first);
        }

        // A reversed range is swapped (CSS Fonts 4, 4.4: "auto" ranges are not in M1).
        return map(parts[1]) is { } second ? (Math.Min(first, second), Math.Max(first, second)) : (fallback, fallback);
    }

    private static int? MapWeight(string text) => text.ToLowerInvariant() switch
    {
        "normal" => 400,
        "bold" => 700,
        _ when float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 1000 => (int)MathF.Round(number),
        _ => null,
    };

    private static int? MapStretch(string text) => text.ToLowerInvariant() switch
    {
        "ultra-condensed" => 50,
        "extra-condensed" => 62,
        "condensed" => 75,
        "semi-condensed" => 87,
        "normal" => 100,
        "semi-expanded" => 112,
        "expanded" => 125,
        "extra-expanded" => 150,
        "ultra-expanded" => 200,
        _ when text.EndsWith('%') && float.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) && percent > 0 => (int)MathF.Round(percent),
        _ => null,
    };

    private static FontStyle MapStyle(string text)
    {
        var keyword = text.Trim().Split(' ', 2)[0].ToLowerInvariant();
        return keyword switch
        {
            "italic" => FontStyle.Italic,
            "oblique" => FontStyle.Oblique,
            _ => FontStyle.Normal,
        };
    }

    private static FontDisplay MapDisplay(string text) => text.Trim().ToLowerInvariant() switch
    {
        "block" => FontDisplay.Block,
        "swap" => FontDisplay.Swap,
        "fallback" => FontDisplay.Fallback,
        "optional" => FontDisplay.Optional,
        _ => FontDisplay.Auto,
    };

    /// <summary>U+XXXX, U+XXXX-YYYY and wildcards (U+4??); invalid entries are skipped.</summary>
    private static List<UnicodeRange> MapUnicodeRanges(string text)
    {
        var ranges = new List<UnicodeRange>();
        foreach (var entry in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!entry.StartsWith("U+", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var body = entry[2..];
            int first, last;
            if (body.Contains('?'))
            {
                if (!int.TryParse(body.Replace('?', '0'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out first)
                    || !int.TryParse(body.Replace('?', 'F'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out last))
                {
                    continue;
                }
            }
            else
            {
                var dash = body.IndexOf('-');
                var firstText = dash < 0 ? body : body[..dash];
                var lastText = dash < 0 ? body : body[(dash + 1)..];
                if (!int.TryParse(firstText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out first)
                    || !int.TryParse(lastText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out last))
                {
                    continue;
                }
            }

            if (first <= last && last <= 0x10FFFF)
            {
                ranges.Add(new UnicodeRange(first, last));
            }
        }

        return ranges;
    }

    private static string Unquote(string text) =>
        text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? text[1..^1] : text;

    /// <summary>Splits at the separator outside parentheses and quotes.</summary>
    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        char? quote = null;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote is not null)
            {
                if (c == quote)
                {
                    quote = null;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }
}
