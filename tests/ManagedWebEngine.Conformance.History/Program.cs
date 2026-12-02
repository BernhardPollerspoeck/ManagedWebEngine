using System.Text;
using ManagedWebEngine.Conformance.History;

// Writes the conformance numbers over time from the git history of every tests/*/baseline.txt: <results>/conformance-history.csv,
// <results>/conformance-history/<suite>.svg and the report.md section <results>/conformance-history/report-section.md.
// Without history (shallow clone, no git checkout) it says so and writes nothing else; it never fails the autotest.
// Usage: ManagedWebEngine.Conformance.History <repository> <results folder>
if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: ManagedWebEngine.Conformance.History <repository> <results folder>");
    return 2;
}

var (repository, resultsFolder) = (args[0], args[1]);
var chartFolder = Path.Combine(resultsFolder, "conformance-history");
Directory.CreateDirectory(chartFolder);
var section = new StringBuilder("## Conformance history\n\n");
var history = new GitHistory(repository);
if (history.Unavailable() is { } reason)
{
    section.Append("Skipped: ").Append(reason).Append(".\n");
    File.WriteAllText(Path.Combine(chartFolder, "report-section.md"), section.ToString());
    Console.WriteLine($"Conformance history skipped: {reason}");
    return 0;
}

var points = history.Read();
File.WriteAllText(Path.Combine(resultsFolder, "conformance-history.csv"), HistoryCsv.Write(points));
section.Append("The passed share of each conformance suite per commit that changed its `baseline.txt` (first-parent history), ")
    .Append("all points in `conformance-history.csv`. Commits whose baseline has no total yet (before #1189) are in the CSV but not drawn.\n\n");
var suites = points.GroupBy(point => point.Suite).OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
foreach (var suite in suites)
{
    var file = $"{suite.Key}.svg";
    File.WriteAllText(Path.Combine(chartFolder, file), HistoryChart.Svg(suite.Key, suite.ToList()));
    section.Append("- ").Append(suite.Key).Append(": [`conformance-history/").Append(file).Append("`](conformance-history/").Append(file)
        .Append(") (").Append(suite.Count()).Append(suite.Count() == 1 ? " commit)\n" : " commits)\n");
}

if (suites.Count == 0)
{
    section.Append("No baseline.txt found in the history.\n");
}

File.WriteAllText(Path.Combine(chartFolder, "report-section.md"), section.ToString());
Console.WriteLine($"Conformance history: {points.Count} points, suites: {string.Join(", ", suites.Select(suite => suite.Key))}");
return 0;
