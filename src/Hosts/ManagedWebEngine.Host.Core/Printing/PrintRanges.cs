using System.Globalization;

namespace ManagedWebEngine.Host.Printing;

/// <summary>
/// The page ranges of <see cref="SystemPrintOptions.PageRanges"/> for the system dialogs (#1484). The syntax is the engine's
/// (<c>Page.TryParsePageRanges</c> in ManagedWebEngine.Core, which Host.Core does not reference; keep both in step), limited
/// to the pages the dialogs know.
/// </summary>
internal static class PrintRanges
{
    /// <summary>The last page number of the dialogs (the Windows dialog's nMaxPage); an open range ("8-") ends here.</summary>
    public const int LastPage = 9999;

    /// <summary>
    /// "1-3, 5, 8-": 1-based inclusive ranges, an open end as <see cref="LastPage"/>; empty: none (all pages). Fails with
    /// <see cref="InvalidOperationException"/> on text the engine would refuse and on pages past <see cref="LastPage"/>.
    /// </summary>
    public static List<(int From, int To)> Parse(string text)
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
            var last = lastText.Length == 0 ? LastPage : int.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out var l) ? l : -1;
            if (part.Length == 0 || first < 1 || last < first)
            {
                throw new InvalidOperationException($"The page ranges \"{text}\" are not valid.");
            }

            if (last > LastPage)
            {
                throw new InvalidOperationException($"The page ranges \"{text}\" go past page {LastPage}, the last page the print dialog knows.");
            }

            ranges.Add((first, last));
        }

        return ranges;
    }
}
