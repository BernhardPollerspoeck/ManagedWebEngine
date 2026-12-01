using System.Globalization;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Parses gradient functions from AngleSharp's normalized serialization (colours as rgba(), "to right" as 90deg,
/// "red 0 10px" split into two stops) into <see cref="CssGradient"/>. Null for anything the own model cannot express.
/// </summary>
internal static class GradientParser
{
    public static CssGradient? Parse(string text)
    {
        var open = text.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !text.EndsWith(')'))
        {
            return null;
        }

        var name = text[..open].Trim().ToLowerInvariant();
        var repeating = name.StartsWith("repeating-", StringComparison.Ordinal);
        GradientKind? kind = (repeating ? name["repeating-".Length..] : name) switch
        {
            "linear-gradient" => GradientKind.Linear,
            "radial-gradient" => GradientKind.Radial,
            "conic-gradient" => GradientKind.Conic,
            _ => null,
        };
        if (kind is null)
        {
            return null;
        }

        var arguments = Split(text[(open + 1)..^1], ',');
        if (arguments.Count == 0)
        {
            return null;
        }

        var gradient = new CssGradient(kind.Value, repeating, []);
        var first = Split(arguments[0], ' ');
        if (ParseColor(first[0]) is null)
        {
            gradient = kind switch
            {
                GradientKind.Linear => Linear(gradient, first),
                GradientKind.Radial => Radial(gradient, first),
                _ => Conic(gradient, first),
            };
            if (gradient is null)
            {
                return null;
            }

            arguments.RemoveAt(0);
        }

        var stops = new List<CssGradientStop>();
        foreach (var argument in arguments)
        {
            var tokens = Split(argument, ' ');
            if (tokens.Count == 1 && Position(tokens[0], kind.Value) is { } hint)
            {
                // A hint must sit between two colour stops.
                if (stops.Count == 0 || stops[^1].Color is null)
                {
                    return null;
                }

                stops.Add(new CssGradientStop(null, hint));
                continue;
            }

            if (tokens.Count is < 1 or > 3 || ParseColor(tokens[0]) is not { } color)
            {
                return null;
            }

            if (tokens.Count == 1)
            {
                stops.Add(new CssGradientStop(color, null));
                continue;
            }

            for (var i = 1; i < tokens.Count; i++)
            {
                if (Position(tokens[i], kind.Value) is not { } position)
                {
                    return null;
                }

                stops.Add(new CssGradientStop(color, position));
            }
        }

        var colorStops = stops.Count(stop => stop.Color is not null);
        if (colorStops < 1 || stops[^1].Color is null)
        {
            return null;
        }

        return gradient with { Stops = stops };
    }

    private static CssGradient? Linear(CssGradient gradient, List<string> tokens)
    {
        if (tokens.Count == 1 && Angle(tokens[0]) is { } angle)
        {
            return gradient with { Angle = angle };
        }

        if (tokens is ["to", var side])
        {
            float? sideAngle = side.ToLowerInvariant() switch
            {
                "top" => 0,
                "right" => 90,
                "bottom" => 180,
                "left" => 270,
                _ => null,
            };
            return sideAngle is { } a ? gradient with { Angle = a } : null;
        }

        return null;
    }

    private static CssGradient? Radial(CssGradient gradient, List<string> tokens)
    {
        var at = tokens.FindIndex(t => t.Equals("at", StringComparison.OrdinalIgnoreCase));
        var shapeTokens = at < 0 ? tokens : tokens[..at];
        if (at >= 0)
        {
            if (Center(tokens[(at + 1)..]) is not { } center)
            {
                return null;
            }

            gradient = gradient with { CenterX = center.X, CenterY = center.Y };
        }

        var sizes = new List<CssValue>();
        var ellipse = false;
        foreach (var token in shapeTokens)
        {
            switch (token.ToLowerInvariant())
            {
                case "circle":
                    gradient = gradient with { Shape = RadialShape.Circle };
                    break;
                case "ellipse":
                    gradient = gradient with { Shape = RadialShape.Ellipse };
                    ellipse = true;
                    break;
                case "closest-side":
                    gradient = gradient with { Extent = RadialExtent.ClosestSide };
                    break;
                case "closest-corner":
                    gradient = gradient with { Extent = RadialExtent.ClosestCorner };
                    break;
                case "farthest-side":
                    gradient = gradient with { Extent = RadialExtent.FarthestSide };
                    break;
                case "farthest-corner":
                    gradient = gradient with { Extent = RadialExtent.FarthestCorner };
                    break;
                default:
                    if (Position(token, GradientKind.Linear) is not { } size)
                    {
                        return null;
                    }

                    sizes.Add(size);
                    break;
            }
        }

        switch (sizes.Count)
        {
            case 0:
                return gradient;
            case 1 when sizes[0] is CssLength && !ellipse:
                // One length is a circle (CSS Images 3, §3.2.1); a percentage is not allowed for a circle.
                return gradient with { Shape = RadialShape.Circle, Extent = RadialExtent.Explicit, SizeX = sizes[0] };
            case 2 when gradient.Shape == RadialShape.Ellipse && gradient.Extent == RadialExtent.FarthestCorner:
                return gradient with { Extent = RadialExtent.Explicit, SizeX = sizes[0], SizeY = sizes[1] };
            default:
                return null;
        }
    }

    private static CssGradient? Conic(CssGradient gradient, List<string> tokens)
    {
        var i = 0;
        if (i + 1 < tokens.Count && tokens[i].Equals("from", StringComparison.OrdinalIgnoreCase))
        {
            if (Angle(tokens[i + 1]) is not { } from)
            {
                return null;
            }

            gradient = gradient with { Angle = from };
            i += 2;
        }
        else
        {
            gradient = gradient with { Angle = 0 };
        }

        if (i < tokens.Count && tokens[i].Equals("at", StringComparison.OrdinalIgnoreCase))
        {
            if (Center(tokens[(i + 1)..]) is not { } center)
            {
                return null;
            }

            return gradient with { CenterX = center.X, CenterY = center.Y };
        }

        return i == tokens.Count ? gradient : null;
    }

    /// <summary>A position of one or two values ("at" of radial and conic); offsets from the far edge are not supported.</summary>
    internal static (CssValue X, CssValue Y)? Center(List<string> tokens)
    {
        static CssValue? Keyword(string token) => token.ToLowerInvariant() switch
        {
            "left" or "top" => new CssPercentage(0),
            "center" => new CssPercentage(50),
            "right" or "bottom" => new CssPercentage(100),
            _ => Position(token, GradientKind.Linear),
        };

        static bool IsVertical(string token) => token.Equals("top", StringComparison.OrdinalIgnoreCase) || token.Equals("bottom", StringComparison.OrdinalIgnoreCase);
        static bool IsHorizontal(string token) => token.Equals("left", StringComparison.OrdinalIgnoreCase) || token.Equals("right", StringComparison.OrdinalIgnoreCase);

        switch (tokens.Count)
        {
            case 1 when Keyword(tokens[0]) is { } only:
                return IsVertical(tokens[0]) ? (new CssPercentage(50), only) : (only, new CssPercentage(50));
            case 2 when Keyword(tokens[0]) is { } a && Keyword(tokens[1]) is { } b:
                return IsVertical(tokens[0]) || IsHorizontal(tokens[1]) ? (b, a) : (a, b);
            default:
                return null;
        }
    }

    /// <summary>A stop position: a length or percentage; for conic gradients an angle or percentage, as a percentage of the turn.</summary>
    private static CssValue? Position(string token, GradientKind kind)
    {
        if (kind == GradientKind.Conic)
        {
            return Angle(token) is { } degrees ? new CssPercentage(degrees / 360 * 100)
                : token.EndsWith('%') && float.TryParse(token[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var turn) ? new CssPercentage(turn)
                : null;
        }

        return DeclarationMapper.MapLength(token) is { } length ? length
            : token.EndsWith('%') && float.TryParse(token[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percentage) ? new CssPercentage(percentage)
            : null;
    }

    private static float? Angle(string token)
    {
        var lower = token.ToLowerInvariant();
        foreach (var (unit, factor) in new[] { ("deg", 1f), ("grad", 0.9f), ("rad", 180 / MathF.PI), ("turn", 360f) })
        {
            if (lower.EndsWith(unit, StringComparison.Ordinal)
                && float.TryParse(lower[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return value * factor;
            }
        }

        return lower == "0" ? 0 : null;
    }

    /// <summary>rgb()/rgba() with numbers or percentages, transparent and currentcolor (AngleSharp writes every colour as rgba()).</summary>
    internal static CssValue? ParseColor(string token)
    {
        var lower = token.ToLowerInvariant();
        if (lower == "currentcolor")
        {
            return new CssKeyword(Css.Keyword.CurrentColor);
        }

        if (lower == "transparent")
        {
            return new CssColorValue(new Color(0, 0, 0, 0));
        }

        var open = lower.IndexOf('(', StringComparison.Ordinal);
        if (open < 0 || !lower.EndsWith(')') || lower[..open] is not ("rgb" or "rgba"))
        {
            return null;
        }

        var parts = lower[(open + 1)..^1].Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 3 or > 4)
        {
            return null;
        }

        var channels = new byte[4];
        channels[3] = 255;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var percent = part.EndsWith('%');
            if (!float.TryParse(percent ? part[..^1] : part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            var unit = i == 3 ? (percent ? value / 100 : value) : (percent ? value / 100 : value / 255);
            channels[i] = (byte)MathF.Round(Math.Clamp(unit, 0, 1) * 255);
        }

        return new CssColorValue(new Color(channels[0], channels[1], channels[2], channels[3]));
    }

    /// <summary>Splits at the separator outside parentheses; empty parts are dropped, parts are trimmed.</summary>
    internal static List<string> Split(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == separator && depth == 0)
            {
                Add(text[start..i]);
                start = i + 1;
            }
        }

        Add(text[start..]);
        return parts;

        void Add(string part)
        {
            var trimmed = part.Trim();
            if (trimmed.Length > 0)
            {
                parts.Add(trimmed);
            }
        }
    }
}
