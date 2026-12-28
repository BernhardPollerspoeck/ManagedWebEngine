using System.Globalization;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The 2D canvas context's font attribute (#1200), shared by both script engines (#1577): the CSS font shorthand parsed into
/// families, size in px, weight and slant (0 upright, 1 italic, 2 oblique: the values of the text contract's FontSlant) with
/// the serialization the attribute then returns.
/// </summary>
public static partial class CanvasFontShorthand
{
    private const int Upright = 0, Italic = 1, Oblique = 2;

    /// <summary>
    /// The CSS font shorthand of the context's font attribute (HTML, §4.12.5.1.12): optional style, variant, weight and
    /// stretch keywords, a size (relative sizes against the default 10px), an optional line height (ignored) and a family
    /// list. Null if it does not parse (the attribute then keeps its value). Serialized with the size in px.
    /// </summary>
    public static (IReadOnlyList<string> Families, float SizePx, int Weight, int Slant, string Serialized)? Parse(string text)
    {
        var match = FontPattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        var weight = 400;
        var slant = Upright;
        foreach (var keyword in match.Groups["pre"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (keyword.ToLowerInvariant())
            {
                case "italic":
                    slant = Italic;
                    break;
                case "oblique":
                    slant = Oblique;
                    break;
                case "bold" or "bolder":
                    weight = 700;
                    break;
                case "lighter":
                    weight = 100;
                    break;
                case var number when int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value):
                    if (value is < 1 or > 1000)
                    {
                        return null;
                    }

                    weight = value;
                    break;
            }
        }

        var size = SizePx(match.Groups["size"].Value.ToLowerInvariant());
        if (size is null)
        {
            return null;
        }

        var families = new List<string>();
        foreach (var part in match.Groups["family"].Value.Split(','))
        {
            var family = part.Trim();
            if (family.Length >= 2 && (family[0] is '"' or '\'') && family[^1] == family[0])
            {
                family = family[1..^1];
            }
            else if (family.Length == 0 || family.Any(c => c is '"' or '\'' or ';' or '{' or '}' or '/'))
            {
                return null;
            }

            families.Add(family);
        }

        var serialized = string.Join(' ', new[]
        {
            slant == Italic ? "italic" : slant == Oblique ? "oblique" : null,
            weight == 400 ? null : weight == 700 ? "bold" : weight.ToString(CultureInfo.InvariantCulture),
            size.Value.ToString(CultureInfo.InvariantCulture) + "px",
            string.Join(", ", match.Groups["family"].Value.Split(',').Select(part => part.Trim())),
        }.Where(part => part is not null));
        return (families, size.Value, weight, slant, serialized);
    }

    private static float? SizePx(string size)
    {
        var keyword = size switch
        {
            "xx-small" => 9f, "x-small" => 10f, "small" => 13f, "medium" => 16f, "large" => 18f, "x-large" => 24f,
            "xx-large" => 32f, "xxx-large" => 48f, "smaller" => 10f / 1.2f, "larger" => 12f,
            _ => (float?)null,
        };
        if (keyword is not null)
        {
            return keyword;
        }

        var unit = UnitPattern().Match(size);
        if (!unit.Success || !float.TryParse(unit.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return null;
        }

        return unit.Groups["u"].Value switch
        {
            "px" => value,
            "pt" => value * 4 / 3,
            "pc" => value * 16,
            "in" => value * 96,
            "cm" => value * 96 / 2.54f,
            "mm" => value * 96 / 25.4f,
            "q" => value * 96 / 101.6f,
            "em" or "rem" => value * 10,
            "%" => value / 10,
            "" when value == 0 => 0,
            _ => null,
        };
    }

    [GeneratedRegex(@"^(?<pre>(?:(?:normal|italic|oblique|small-caps|bold|bolder|lighter|\d{1,4}|ultra-condensed|extra-condensed|condensed|semi-condensed|semi-expanded|expanded|extra-expanded|ultra-expanded)\s+)*)(?<size>(?:[+]?\d*\.?\d+(?:px|pt|pc|in|cm|mm|q|em|rem|%)?)|xx-small|x-small|small|medium|large|x-large|xx-large|xxx-large|smaller|larger)(?:\s*/\s*\S+)?\s+(?<family>\S.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FontPattern();

    [GeneratedRegex(@"^\+?(?<n>\d*\.?\d+)(?<u>[a-z%]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex UnitPattern();
}
