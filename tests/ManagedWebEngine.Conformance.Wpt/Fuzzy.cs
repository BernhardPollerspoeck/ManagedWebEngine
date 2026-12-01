using System.Globalization;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// One <c>&lt;meta name=fuzzy&gt;</c>: the allowed per-channel difference and number of different pixels, both inclusive
/// ranges, optionally only for one reference (<see cref="Reference"/>, as written, relative to the page).
/// </summary>
internal sealed record Fuzzy(string? Reference, int MinDifference, int MaxDifference, int MinPixels, int MaxPixels)
{
    /// <summary>
    /// Parses a content attribute: <c>[ref-url:]maxDifference=A[-B];totalPixels=C[-D]</c>, the names optional. A single
    /// number means exactly that value. Null when the value is malformed.
    /// </summary>
    public static Fuzzy? Parse(string content)
    {
        var value = content.Trim();
        string? reference = null;
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            reference = value[..colon].Trim();
            value = value[(colon + 1)..];
        }

        var parts = value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return null;
        }

        (int Min, int Max)? difference = null, pixels = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var name = i == 0 ? "maxDifference" : "totalPixels";
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals >= 0)
            {
                name = part[..equals].Trim();
                part = part[(equals + 1)..].Trim();
            }

            if (ParseRange(part) is not { } range)
            {
                return null;
            }

            switch (name)
            {
                case "maxDifference":
                    difference = range;
                    break;
                case "totalPixels":
                    pixels = range;
                    break;
                default:
                    return null;
            }
        }

        return difference is { } d && pixels is { } p
            ? new Fuzzy(string.IsNullOrEmpty(reference) ? null : reference, d.Min, d.Max, p.Min, p.Max)
            : null;
    }

    /// <summary>Whether a difference of <paramref name="maxDifference"/> over <paramref name="pixels"/> pixels is allowed.</summary>
    public bool Allows(int maxDifference, int pixels) =>
        maxDifference >= MinDifference && maxDifference <= MaxDifference && pixels >= MinPixels && pixels <= MaxPixels;

    private static (int Min, int Max)? ParseRange(string text)
    {
        var dash = text.IndexOf('-', StringComparison.Ordinal);
        var (low, high) = dash >= 0 ? (text[..dash], text[(dash + 1)..]) : (text, text);
        return int.TryParse(low.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var min)
            && int.TryParse(high.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var max)
            && min <= max
            ? (min, max)
            : null;
    }
}
