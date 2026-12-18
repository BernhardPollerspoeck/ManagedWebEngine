using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>
/// The time budget of a WPT step (#1433): a leading <c>--budget &lt;seconds&gt;</c> argument. Once the step has run that long,
/// it starts no further page; the pages it did not reach are named in its report section and left out of its numbers.
/// </summary>
internal static class WptBudget
{
    /// <summary>Takes a leading <c>--budget &lt;seconds&gt;</c> off the arguments; null without one.</summary>
    public static (TimeSpan? Budget, string[] Arguments) Take(string[] args)
    {
        if (args is ["--budget", var seconds, .. var rest]
            && double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0)
        {
            return (TimeSpan.FromSeconds(value), rest);
        }

        return (null, args);
    }

    /// <summary>The baseline comparison's text when pages were not reached: the numbers are not comparable.</summary>
    public static string NotComparedNote(int notReached) =>
        $"not compared with a baseline ({notReached} pages not reached within the time budget)";

    /// <summary>The report's paragraph naming every page the step did not reach within its budget; empty when it reached all.</summary>
    public static string NotReachedSection(IReadOnlyCollection<string> pages, TimeSpan budget)
    {
        if (pages.Count == 0)
        {
            return string.Empty;
        }

        var section = new StringBuilder()
            .Append(CultureInfo.InvariantCulture,
                $"\nNot reached within the time budget of {budget.TotalSeconds:0} s, so not run and not counted above: {pages.Count} pages. ")
            .Append("Every page runs in the nightly workflow and with `tests/run-autotest.sh --wpt-all`.\n\n")
            .Append(CultureInfo.InvariantCulture, $"<details><summary>{pages.Count} pages not run</summary>\n\n");
        foreach (var page in pages.Order(StringComparer.Ordinal))
        {
            section.Append("- `").Append(page).Append("`\n");
        }

        return section.Append("\n</details>\n").ToString();
    }
}
