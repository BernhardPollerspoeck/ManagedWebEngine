using System.Text.RegularExpressions;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>The outcome of one workload in one browser.</summary>
internal enum WorkloadStatus { Passed, Failed, TimedOut, NotRun }

/// <summary>
/// One workload's result: Speedometer's own measured time of the workload (the sum of its steps, ms), the wall time of the
/// whole page run (load and measurement, s) and, for a failure, why (the first console error, or what else went wrong).
/// </summary>
internal sealed record WorkloadResult(string Workload, WorkloadStatus Status, double? TotalMs, double WallSeconds, string? Reason);

/// <summary>The Speedometer suites ("workloads") of the vendored copy, and the page URL and result script of one run.</summary>
internal static partial class Workloads
{
    [GeneratedRegex(@"Suites\.push\(\{\s*name:\s*""(?<name>[^""]+)""(?<rest>.*?)\n\}\);", RegexOptions.Singleline)]
    private static partial Regex Suite();

    /// <summary>The default suites of <c>resources/tests.mjs</c>: every suite without <c>disabled: true</c>, in its order.</summary>
    public static IReadOnlyList<string> DefaultSuites(string speedometerFolder)
    {
        var source = File.ReadAllText(Path.Combine(speedometerFolder, "resources", "tests.mjs")).ReplaceLineEndings("\n");
        return Suite().Matches(source)
            .Where(match => !match.Groups["rest"].Value.Contains("disabled: true", StringComparison.Ordinal))
            .Select(match => match.Groups["name"].Value)
            .ToList();
    }

    /// <summary>
    /// The URL of one workload: Speedometer's parameters for automated runs, starting at once with only this suite and one
    /// iteration.
    /// </summary>
    public static string PageUrl(string baseUrl, string workload) =>
        $"{baseUrl}index.html?startAutomatically&iterationCount=1&suite={Uri.EscapeDataString(workload)}";

    /// <summary>
    /// The script that reads the result once the run ended: null while it runs, otherwise the JSON text
    /// <c>{"total": ms}</c>, with a null total when Speedometer stopped on an error (its metrics stay empty).
    /// </summary>
    public static string ResultScript(string workload) =>
        "(() => { const client = globalThis.benchmarkClient; if (!client || !client._hasResults) return null; "
        + $"const metric = client.metrics[{System.Text.Json.JsonSerializer.Serialize(workload)}]; "
        + "return JSON.stringify({ total: metric ? metric.mean : null }); })()";

    /// <summary>The total of a result text of <see cref="ResultScript"/>, null for a run that stopped on an error.</summary>
    public static double? ParseTotal(string resultJson)
    {
        using var document = System.Text.Json.JsonDocument.Parse(resultJson);
        var total = document.RootElement.GetProperty("total");
        return total.ValueKind == System.Text.Json.JsonValueKind.Number ? total.GetDouble() : null;
    }

    /// <summary>Speedometer's score of a set of workload totals: 1000 divided by their geometric mean (ms).</summary>
    public static double? Score(IEnumerable<double> totals)
    {
        var values = totals.ToList();
        if (values.Count == 0)
        {
            return null;
        }

        var geomean = Math.Exp(values.Sum(Math.Log) / values.Count);
        return 1000 / geomean;
    }
}
