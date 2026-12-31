using System.Text.RegularExpressions;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>The outcome of one workload in one browser.</summary>
internal enum WorkloadStatus { Passed, Failed, TimedOut, NotRun }

/// <summary>
/// One workload's result: Speedometer's own measured time of the workload (the sum of its steps, ms), the wall time of the
/// whole page run (load and measurement, s) and, for a failure, why (the first console error, or what else went wrong).
/// </summary>
internal sealed record WorkloadResult(string Workload, WorkloadStatus Status, double? TotalMs, double WallSeconds, string? Reason)
{
    /// <summary>
    /// Speedometer's time of each step part the run finished (e.g. "Adding100Items-sync"), in ms, in their order; empty when
    /// not read. Chromium's are read at the end of a passed workload; the engine's only with <c>--steps</c> (#1583), for the
    /// comparison of both script engines, and then also those of a workload that failed or timed out.
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, double>> Steps { get; init; } = [];
}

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

    /// <summary>
    /// The script that reads the workload's step progress so far from the page's performance timeline, as the JSON text
    /// <c>{"marks": [[name, ms], ...], "measures": [[name, ms], ...]}</c>: the marks Speedometer sets at the start and end of
    /// each step part (e.g. "Adding100Items-start", at its startTime) and the measures of the step parts it finished (e.g.
    /// "Adding100Items-sync", their duration), each without the "&lt;workload&gt;." prefix, in their order.
    /// </summary>
    public static string StepsScript(string workload) =>
        $"(() => {{ const prefix = {System.Text.Json.JsonSerializer.Serialize(workload + ".")}; "
        + "const pick = type => performance.getEntriesByType(type).filter(e => e.name.startsWith(prefix))"
        + ".map(e => [e.name.slice(prefix.length), type === 'mark' ? e.startTime : e.duration]); "
        + "return JSON.stringify({ marks: pick('mark'), measures: pick('measure') }); })()";

    /// <summary>The finished step parts of a result text of <see cref="StepsScript"/> with their time (ms), in their order.</summary>
    public static IReadOnlyList<KeyValuePair<string, double>> ParseStepMeasures(string stepsJson) => ParseEntries(stepsJson, "measures");

    /// <summary>The latest mark of a result text of <see cref="StepsScript"/> (where the workload is), null before its first step.</summary>
    public static string? LastStepMark(string stepsJson) => ParseEntries(stepsJson, "marks") is { Count: > 0 } marks ? marks[^1].Key : null;

    private static List<KeyValuePair<string, double>> ParseEntries(string stepsJson, string property)
    {
        using var document = System.Text.Json.JsonDocument.Parse(stepsJson);
        return document.RootElement.GetProperty(property).EnumerateArray()
            .Select(entry => KeyValuePair.Create(entry[0].GetString()!, entry[1].GetDouble()))
            .ToList();
    }

    /// <summary>
    /// The script time limit of the option <c>--script-timeout</c>: seconds per script or callback, or "off" for none; null
    /// (the engine's default, 5 s) without the option. Throws a <see cref="FormatException"/> for anything else.
    /// </summary>
    public static ManagedWebEngine.Script.ScriptLimits? ScriptLimits(string? scriptTimeout) => scriptTimeout switch
    {
        null => null,
        "off" => new ManagedWebEngine.Script.ScriptLimits { Timeout = null },
        _ when double.TryParse(scriptTimeout, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            => new ManagedWebEngine.Script.ScriptLimits { Timeout = TimeSpan.FromSeconds(seconds) },
        _ => throw new FormatException($"--script-timeout takes seconds or off, not '{scriptTimeout}'"),
    };
}
