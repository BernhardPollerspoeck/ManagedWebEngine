using System.Globalization;

namespace ManagedWebEngine.Host.Printing;

/// <summary>The page ranges of <see cref="SystemPrintOptions.PageRanges"/> for the system dialogs (#1484), as the engine reads them.</summary>
internal static class PrintRanges
{
    /// <summary>
    /// "1-3, 5, 8-": 1-based inclusive ranges, an open end as <paramref name="lastPage"/>; empty: none (all pages). Fails with
    /// <see cref="InvalidOperationException"/> on text the engine would refuse too.
    /// </summary>
    public static List<(int From, int To)> Parse(string text, int lastPage)
    {
        var ranges = new List<(int From, int To)>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return ranges;
        }

        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var dash = part.IndexOf('-');
            var firstText = dash < 0 ? part : part[..dash].Trim();
            var lastText = dash < 0 ? part : part[(dash + 1)..].Trim();
            var first = firstText.Length == 0 ? 1 : int.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : -1;
            var last = lastText.Length == 0 ? Math.Max(first, lastPage) : int.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out var l) ? l : -1;
            if (part.Length == 0 || first < 1 || last < first)
            {
                throw new InvalidOperationException($"The page ranges \"{text}\" are not valid.");
            }

            ranges.Add((first, last));
        }

        return ranges;
    }
}
