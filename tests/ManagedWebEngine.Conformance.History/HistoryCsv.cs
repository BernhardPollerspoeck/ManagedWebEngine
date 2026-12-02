using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Conformance.History;

/// <summary>
/// The history as CSV: <c>date,commit,suite,passed,total,percent</c>, the date in UTC (ISO 8601), oldest first per suite;
/// total and percent empty where the baseline of that commit has no total.
/// </summary>
internal static class HistoryCsv
{
    public static string Write(IEnumerable<HistoryPoint> points)
    {
        var csv = new StringBuilder("date,commit,suite,passed,total,percent\n");
        foreach (var point in points.OrderBy(point => point.Suite, StringComparer.Ordinal).ThenBy(point => point.Date))
        {
            csv.Append(CultureInfo.InvariantCulture, $"{point.Date.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ},{point.Commit},{point.Suite},{point.Baseline.Passed},")
                .Append(point.Baseline.Total?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',')
                .Append(point.Percent?.ToString("0.00", CultureInfo.InvariantCulture) ?? string.Empty).Append('\n');
        }

        return csv.ToString();
    }
}
