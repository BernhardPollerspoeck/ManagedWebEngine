using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>One image candidate of a srcset attribute: its URL (unresolved) and its width (w) or density (x) descriptor.</summary>
internal readonly record struct ImageCandidate(string Url, int? Width, float? Density);

/// <summary>The source an img shows (#1290): the chosen URL and its pixel density (natural size = pixels / density).</summary>
internal sealed record ImageSource(Url Url, float Density);

/// <summary>
/// What the source selection of an img depends on: the viewport (CSS px), the device pixel ratio (scale times zoom) and the
/// media query evaluation of the engine (as <c>matchMedia</c>), for <c>&lt;source media&gt;</c> and <c>sizes</c>.
/// </summary>
internal readonly record struct ImageEnvironment(Size Viewport, float DevicePixelRatio, Func<string, bool> MatchesMedia);

/// <summary>
/// The source selection of HTML's "update the image data" (#1290): srcset and sizes of an img, and the source elements of
/// its picture. The candidate taken is the one with the smallest density not below the device pixel ratio, else the largest.
/// </summary>
internal static partial class ResponsiveImages
{
    // The initial font size of em and rem in sizes (HTML: relative to the initial value of font-size), and ex and ch.
    private const float FontSize = 16;

    [GeneratedRegex(@"^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex NonNegativeInteger();

    [GeneratedRegex(@"^-?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex FloatingPointNumber();

    /// <summary>
    /// The source an img shows now: the first matching source element of its picture whose type the engine decodes, else
    /// its own srcset (with its src as the 1x candidate); null if it has no usable candidate or the URL does not parse.
    /// </summary>
    public static ImageSource? Select(Element img, ImageEnvironment environment, Url? baseUrl)
    {
        if (img.ParentElement is { IsHtml: true, LocalName: "picture" } picture)
        {
            foreach (var node in picture.ChildNodes)
            {
                if (node == img)
                {
                    break;
                }

                if (node is not Element { IsHtml: true, LocalName: "source" } child || child.GetAttribute(AttributeNames.Srcset) is not { } srcset)
                {
                    continue;
                }

                var candidates = ParseSrcset(srcset);
                if (candidates.Count == 0
                    || (child.GetAttribute("media") is { } media && !string.IsNullOrWhiteSpace(media) && !environment.MatchesMedia(media))
                    || (child.GetAttribute("type") is { } type && !IsSupportedType(type)))
                {
                    continue;
                }

                return Resolve(candidates, child.GetAttribute(AttributeNames.Sizes), environment, baseUrl);
            }
        }

        var own = img.GetAttribute(AttributeNames.Srcset) is { } imgSrcset ? ParseSrcset(imgSrcset) : [];
        if (img.GetAttribute("src") is { Length: > 0 } src && !own.Any(c => c.Width is not null || (c.Density ?? 1) == 1))
        {
            own = [.. own, new ImageCandidate(src, null, null)];
        }

        return own.Count == 0 ? null : Resolve(own, img.GetAttribute(AttributeNames.Sizes), environment, baseUrl);
    }

    private static ImageSource? Resolve(IReadOnlyList<ImageCandidate> candidates, string? sizes, ImageEnvironment environment, Url? baseUrl)
    {
        var sourceSize = ParseSizes(sizes, environment);
        var (url, density) = Choose(candidates, sourceSize, environment.DevicePixelRatio);
        return Url.TryParse(url, baseUrl, out var resolved) ? new ImageSource(resolved!, density) : null;
    }

    /// <summary>
    /// The candidate for the device pixel ratio: w descriptors become densities by the source size, a candidate without
    /// descriptor is 1x, of equal densities the first counts. The smallest density not below the ratio, else the largest.
    /// </summary>
    public static (string Url, float Density) Choose(IReadOnlyList<ImageCandidate> candidates, float sourceSize, float devicePixelRatio)
    {
        var normalized = new List<(string Url, float Density)>();
        foreach (var candidate in candidates)
        {
            var density = candidate.Width is { } width ? width / Math.Max(sourceSize, float.Epsilon) : candidate.Density ?? 1;
            if (!normalized.Exists(n => n.Density == density))
            {
                normalized.Add((candidate.Url, density));
            }
        }

        normalized.Sort((a, b) => a.Density.CompareTo(b.Density));
        foreach (var candidate in normalized)
        {
            if (candidate.Density >= devicePixelRatio)
            {
                return candidate;
            }
        }

        return normalized[^1];
    }

    /// <summary>The image MIME types the engine decodes; a type with parameters counts by its essence.</summary>
    public static bool IsSupportedType(string type)
    {
        var essence = type.Split(';')[0].Trim().ToLowerInvariant();
        return essence is "image/png" or "image/apng" or "image/jpeg" or "image/jpg" or "image/pjpeg" or "image/gif" or "image/webp" or "image/avif"
            or "image/bmp" or "image/x-bmp" or "image/x-icon" or "image/vnd.microsoft.icon" or "image/svg+xml";
    }

    /// <summary>HTML's "parse a srcset attribute": the candidates in order, malformed entries left out.</summary>
    public static IReadOnlyList<ImageCandidate> ParseSrcset(string input)
    {
        var candidates = new List<ImageCandidate>();
        var position = 0;
        while (true)
        {
            while (position < input.Length && (IsWhitespace(input[position]) || input[position] == ','))
            {
                position++;
            }

            if (position >= input.Length)
            {
                return candidates;
            }

            var start = position;
            while (position < input.Length && !IsWhitespace(input[position]))
            {
                position++;
            }

            var url = input[start..position];
            var descriptors = new List<string>();
            if (url.EndsWith(','))
            {
                url = url.TrimEnd(',');
            }
            else
            {
                position = TokenizeDescriptors(input, position, descriptors);
            }

            if (ParseDescriptors(descriptors) is { } parsed && url.Length > 0)
            {
                candidates.Add(new ImageCandidate(url, parsed.Width, parsed.Density));
            }
        }
    }

    private static int TokenizeDescriptors(string input, int position, List<string> descriptors)
    {
        while (position < input.Length && IsWhitespace(input[position]))
        {
            position++;
        }

        var current = new StringBuilder();
        var state = 0; // 0: in descriptor, 1: in parens, 2: after descriptor
        while (true)
        {
            var end = position >= input.Length;
            var c = end ? '\0' : input[position];
            switch (state)
            {
                case 0 when end:
                    Add();
                    return position;
                case 0 when IsWhitespace(c):
                    Add();
                    state = 2;
                    break;
                case 0 when c == ',':
                    Add();
                    return position + 1;
                case 0 when c == '(':
                    current.Append(c);
                    state = 1;
                    break;
                case 0:
                    current.Append(c);
                    break;
                case 1 when end:
                    Add();
                    return position;
                case 1:
                    current.Append(c);
                    if (c == ')')
                    {
                        state = 0;
                    }

                    break;
                case 2 when end:
                    return position;
                case 2 when IsWhitespace(c):
                    break;
                default:
                    state = 0;
                    continue;
            }

            position++;
        }

        void Add()
        {
            if (current.Length > 0)
            {
                descriptors.Add(current.ToString());
                current.Clear();
            }
        }
    }

    private static (int? Width, float? Density)? ParseDescriptors(List<string> descriptors)
    {
        int? width = null;
        float? density = null;
        var height = false;
        foreach (var descriptor in descriptors)
        {
            var value = descriptor[..^1];
            switch (descriptor[^1])
            {
                case 'w' when NonNegativeInteger().IsMatch(value) && width is null && density is null:
                    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var w) || w == 0)
                    {
                        return null;
                    }

                    width = w;
                    break;
                case 'x' when FloatingPointNumber().IsMatch(value) && width is null && density is null && !height:
                    var x = float.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    if (x < 0 || !float.IsFinite(x))
                    {
                        return null;
                    }

                    density = x;
                    break;
                case 'h' when NonNegativeInteger().IsMatch(value) && !height && density is null && value.TrimStart('0').Length > 0:
                    height = true;
                    break;
                default:
                    return null;
            }
        }

        return height && width is null ? null : (width, density);
    }

    /// <summary>
    /// HTML's "parse a sizes attribute": the length of the first entry whose media condition matches (or that has none),
    /// entries whose length is not valid left out; 100vw if none applies.
    /// </summary>
    public static float ParseSizes(string? sizes, ImageEnvironment environment)
    {
        var fallback = environment.Viewport.Width;
        if (sizes is null)
        {
            return fallback;
        }

        foreach (var entry in SplitTopLevel(sizes))
        {
            var trimmed = entry.Trim(' ', '\t', '\n', '\f', '\r');
            if (trimmed.Length == 0)
            {
                continue;
            }

            var split = LastComponentStart(trimmed);
            if (EvaluateLength(trimmed[split..], environment) is not { } length || length < 0)
            {
                continue;
            }

            var condition = trimmed[..split].Trim();
            if (condition.Length == 0 || environment.MatchesMedia(condition))
            {
                return length;
            }
        }

        return fallback;
    }

    private static List<string> SplitTopLevel(string value)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            switch (value[i])
            {
                case '(':
                    depth++;
                    break;
                case ')':
                    depth = Math.Max(0, depth - 1);
                    break;
                case ',' when depth == 0:
                    parts.Add(value[start..i]);
                    start = i + 1;
                    break;
            }
        }

        parts.Add(value[start..]);
        return parts;
    }

    // Where the last component value starts: a function such as calc(...) whole, else the last whitespace-separated token.
    private static int LastComponentStart(string entry)
    {
        var i = entry.Length - 1;
        if (entry[i] == ')')
        {
            var depth = 0;
            for (; i >= 0; i--)
            {
                depth += entry[i] switch { ')' => 1, '(' => -1, _ => 0 };
                if (depth == 0)
                {
                    break;
                }
            }

            while (i > 0 && (char.IsAsciiLetterOrDigit(entry[i - 1]) || entry[i - 1] == '-'))
            {
                i--;
            }

            return Math.Max(i, 0);
        }

        while (i > 0 && !IsWhitespace(entry[i - 1]))
        {
            i--;
        }

        return i;
    }

    /// <summary>
    /// A source size value in CSS px: a length (px, em, rem, ex, ch, vw, vh, vmin, vmax, cm, mm, q, in, pt, pc), 0, or
    /// calc() of them with + - * / and parentheses; null if it is none of these.
    /// </summary>
    public static float? EvaluateLength(string value, ImageEnvironment environment)
    {
        var text = value.Trim();
        if (text == "0")
        {
            return 0;
        }

        if (!text.StartsWith("calc(", StringComparison.OrdinalIgnoreCase))
        {
            return Dimension(text, environment);
        }

        var parser = new CalcParser(text, environment);
        return parser.Parse() is { IsLength: true } result ? result.Value : null;
    }

    private static float? Dimension(string text, ImageEnvironment environment)
    {
        var i = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or '-' or '+'))
        {
            i++;
        }

        if (i == 0 || i == text.Length || !float.TryParse(text[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        var viewport = environment.Viewport;
        float? factor = text[i..].ToLowerInvariant() switch
        {
            "px" => 1,
            "em" or "rem" => FontSize,
            "ex" or "ch" => FontSize / 2,
            "vw" => viewport.Width / 100,
            "vh" => viewport.Height / 100,
            "vmin" => Math.Min(viewport.Width, viewport.Height) / 100,
            "vmax" => Math.Max(viewport.Width, viewport.Height) / 100,
            "in" => 96,
            "cm" => 96 / 2.54f,
            "mm" => 96 / 25.4f,
            "q" => 96 / 101.6f,
            "pt" => 96 / 72f,
            "pc" => 16,
            _ => null,
        };
        return factor is { } f ? number * f : null;
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    // calc() of a sizes length: sums, products and parentheses over lengths and numbers, with their types checked.
    private sealed class CalcParser(string text, ImageEnvironment environment)
    {
        private int _position;

        public (float Value, bool IsLength)? Parse()
        {
            var result = Term();
            SkipWhitespace();
            return _position == text.Length ? result : null;
        }

        private (float Value, bool IsLength)? Term()
        {
            SkipWhitespace();
            if (Match("calc(") || Match("("))
            {
                var inner = Sum();
                SkipWhitespace();
                return inner is not null && Match(")") ? inner : null;
            }

            var start = _position;
            while (_position < text.Length && (char.IsAsciiLetterOrDigit(text[_position]) || text[_position] is '.' || (_position == start && text[_position] is '-' or '+')))
            {
                _position++;
            }

            var token = text[start.._position];
            if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                return (number, false);
            }

            return Dimension(token, environment) is { } length ? (length, true) : null;
        }

        private (float Value, bool IsLength)? Product()
        {
            var left = Term();
            while (left is { } l)
            {
                var before = _position;
                SkipWhitespace();
                if (Match("*"))
                {
                    if (Term() is not { } right || (l.IsLength && right.IsLength))
                    {
                        return null;
                    }

                    left = (l.Value * right.Value, l.IsLength || right.IsLength);
                }
                else if (Match("/"))
                {
                    if (Term() is not { IsLength: false } right || right.Value == 0)
                    {
                        return null;
                    }

                    left = (l.Value / right.Value, l.IsLength);
                }
                else
                {
                    _position = before;
                    break;
                }
            }

            return left;
        }

        private (float Value, bool IsLength)? Sum()
        {
            var left = Product();
            while (left is { } l)
            {
                // + and - need white space on both sides in calc().
                if (_position >= text.Length || !IsWhitespace(text[_position]))
                {
                    break;
                }

                SkipWhitespace();
                var plus = Match("+ ") || Match("+\t");
                if (!plus && !(Match("- ") || Match("-\t")))
                {
                    break;
                }

                if (Product() is not { } right || right.IsLength != l.IsLength)
                {
                    return null;
                }

                left = (plus ? l.Value + right.Value : l.Value - right.Value, l.IsLength);
            }

            return left;
        }

        private bool Match(string token)
        {
            if (string.Compare(text, _position, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) != 0)
            {
                return false;
            }

            _position += token.Length;
            return true;
        }

        private void SkipWhitespace()
        {
            while (_position < text.Length && IsWhitespace(text[_position]))
            {
                _position++;
            }
        }
    }
}
