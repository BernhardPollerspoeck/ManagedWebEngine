using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// One workload in both script engines (#1583): Speedometer's time of each step part both finished (Jint and Script.IL, ms),
/// and the step parts only one of them finished, each in the order the engine finished them.
/// </summary>
internal sealed record StepComparison(string Workload, IReadOnlyList<(string Step, double JintMs, double IlMs)> Both,
    IReadOnlyList<string> OnlyJint, IReadOnlyList<string> OnlyIl);

/// <summary>
/// The comparison of the two script engines on Speedometer (#1583, the decision of #1498): no score, as neither engine
/// finishes a whole workload yet, but the times of the step parts both finished, read from the <c>results.json</c> of a run
/// with each engine (its workloads' <see cref="WorkloadResult.Steps"/>, written with <c>--steps</c>), and the step parts only
/// one finished.
/// </summary>
internal static class EngineComparison
{
    /// <summary>The options of <c>results.json</c>: written by the run, read by the comparison.</summary>
    public static JsonSerializerOptions ResultsJsonOptions { get; } = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The engine's workloads of a <c>results.json</c> with their finished step parts.</summary>
    public static IReadOnlyList<WorkloadResult> ReadResults(string json) =>
        JsonSerializer.Deserialize<Results>(json, ResultsJsonOptions)?.ManagedWebEngine?.Workloads ?? [];

    /// <summary>The step parts of one workload in both engines: those both finished, then those only one of them finished.</summary>
    public static StepComparison Compare(string workload, IReadOnlyList<KeyValuePair<string, double>> jint,
        IReadOnlyList<KeyValuePair<string, double>> il)
    {
        var ilSteps = il.GroupBy(step => step.Key).ToDictionary(group => group.Key, group => group.First().Value);
        var jintNames = jint.Select(step => step.Key).ToHashSet();
        return new StepComparison(workload,
            [.. jint.Where(step => ilSteps.ContainsKey(step.Key)).DistinctBy(step => step.Key).Select(step => (step.Key, step.Value, ilSteps[step.Key]))],
            [.. jint.Select(step => step.Key).Distinct().Where(name => !ilSteps.ContainsKey(name))],
            [.. il.Select(step => step.Key).Distinct().Where(name => !jintNames.Contains(name))]);
    }

    /// <summary>
    /// Every workload of either results folder's <c>results.json</c>, in the order of their names; a workload that is missing
    /// in one of them (or a folder without one) finished no step there.
    /// </summary>
    public static IReadOnlyList<StepComparison> CompareFolders(string jintFolder, string ilFolder)
    {
        static Dictionary<string, IReadOnlyList<KeyValuePair<string, double>>> Read(string folder)
        {
            var file = Path.Combine(folder, "results.json");
            return File.Exists(file)
                ? ReadResults(File.ReadAllText(file)).ToDictionary(result => result.Workload, result => result.Steps)
                : [];
        }

        var jint = Read(jintFolder);
        var il = Read(ilFolder);
        return [.. jint.Keys.Union(il.Keys).Order(StringComparer.Ordinal)
            .Select(workload => Compare(workload, jint.GetValueOrDefault(workload, []), il.GetValueOrDefault(workload, [])))];
    }

    /// <summary>The section of report.md: the steps both engines finished with both times, then those only one finished.</summary>
    public static string Section(IReadOnlyList<StepComparison> comparisons)
    {
        var both = comparisons.SelectMany(c => c.Both.Select(step => (c.Workload, step.Step, step.JintMs, step.IlMs))).ToList();
        var only = comparisons.SelectMany(c => c.OnlyJint.Select(step => (c.Workload, Step: step, Engine: "Jint"))
            .Concat(c.OnlyIl.Select(step => (c.Workload, Step: step, Engine: "Script.IL")))).ToList();
        var text = new StringBuilder("## Speedometer 3: Jint and Script.IL\n\n")
            .Append("No score: neither engine finishes a whole workload yet. Compared are Speedometer's own times of the step parts ")
            .Append("both engines finished (from `speedometer/results.json` and `speedometer-il/results.json`, read with every result poll and once more after the result), ")
            .Append("and named the step parts only one of them finished.\n\n");
        if (both.Count == 0)
        {
            text.Append("No step part was finished by both engines.\n\n");
        }
        else
        {
            var jintSum = both.Sum(step => step.JintMs);
            var ilSum = both.Sum(step => step.IlMs);
            text.Append(CultureInfo.InvariantCulture, $"{both.Count} step parts finished by both: Jint {Ms(jintSum)} ms, Script.IL {Ms(ilSum)} ms in total")
                .Append(jintSum > 0 ? string.Create(CultureInfo.InvariantCulture, $", Script.IL / Jint **{ilSum / jintSum:0.00}**.\n\n") : ".\n\n")
                .Append("| Workload | Step | Jint ms | Script.IL ms | Script.IL / Jint |\n|---|---|---:|---:|---:|\n");
            foreach (var (workload, step, jintMs, ilMs) in both)
            {
                text.Append(CultureInfo.InvariantCulture,
                    $"| {workload} | {step} | {Ms(jintMs)} | {Ms(ilMs)} | {(jintMs > 0 ? (ilMs / jintMs).ToString("0.00", CultureInfo.InvariantCulture) : "")} |\n");
            }

            text.Append('\n');
        }

        if (only.Count == 0)
        {
            text.Append("No step part was finished by only one of them.\n");
        }
        else
        {
            text.Append(CultureInfo.InvariantCulture, $"{only.Count} step parts finished by only one engine:\n\n")
                .Append("| Workload | Step | Finished only by |\n|---|---|---|\n");
            foreach (var (workload, step, engine) in only)
            {
                text.Append(CultureInfo.InvariantCulture, $"| {workload} | {step} | {engine} |\n");
            }
        }

        return text.ToString();
    }

    private static string Ms(double ms) => ms.ToString("0.0", CultureInfo.InvariantCulture);

    private sealed record Results(EngineResults? ManagedWebEngine);

    private sealed record EngineResults(IReadOnlyList<WorkloadResult>? Workloads);
}
