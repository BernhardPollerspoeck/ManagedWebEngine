using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// One workload in both script engines (#1583): Speedometer's time of each step part both finished (Jint and Script.IL, ms),
/// and the step parts only one of them finished, each in the order of its step log.
/// </summary>
internal sealed record StepComparison(string Workload, IReadOnlyList<(string Step, double JintMs, double IlMs)> Both,
    IReadOnlyList<string> OnlyJint, IReadOnlyList<string> OnlyIl);

/// <summary>
/// The comparison of the two script engines on Speedometer (#1583, the decision of #1498): no score, as neither engine
/// finishes a whole workload yet, but the times of the step parts both finished, read from the step logs
/// (<c>&lt;workload&gt;.steps.tsv</c>, <see cref="StepLog"/>) of a run with each engine, and the step parts only one finished.
/// </summary>
internal static class EngineComparison
{
    /// <summary>The value of <c>--engine</c>: true for "il" (Script.IL), false for "jint"; null for anything else, a usage error.</summary>
    public static bool? ParseEngine(string name) => name switch
    {
        "jint" => false,
        "il" => true,
        _ => null,
    };

    /// <summary>The finished step parts of a step log with their time (ms), in their order: its "step" lines ("&lt;name&gt; &lt;ms&gt; ms").</summary>
    public static IReadOnlyList<KeyValuePair<string, double>> ReadStepLog(IEnumerable<string> lines)
    {
        var steps = new List<KeyValuePair<string, double>>();
        foreach (var line in lines)
        {
            var columns = line.Split('\t');
            if (columns is not [_, "step", ..] || !columns[^1].EndsWith(" ms", StringComparison.Ordinal))
            {
                continue;
            }

            var detail = columns[^1][..^3];
            var space = detail.LastIndexOf(' ');
            if (space > 0 && double.TryParse(detail[(space + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            {
                steps.Add(KeyValuePair.Create(detail[..space], ms));
            }
        }

        return steps;
    }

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
    /// Every workload with a step log in either results folder, in the order of their names; a workload without a step log in
    /// one of them finished no step there.
    /// </summary>
    public static IReadOnlyList<StepComparison> CompareFolders(string jintFolder, string ilFolder)
    {
        static string Workload(string file) => Path.GetFileName(file)[..^".steps.tsv".Length];
        static IReadOnlyList<KeyValuePair<string, double>> Read(string folder, string workload)
        {
            var file = Path.Combine(folder, workload + ".steps.tsv");
            return File.Exists(file) ? ReadStepLog(File.ReadLines(file)) : [];
        }

        var workloads = new[] { jintFolder, ilFolder }
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.GetFiles(folder, "*.steps.tsv"))
            .Select(Workload)
            .Distinct()
            .Order(StringComparer.Ordinal);
        return [.. workloads.Select(workload => Compare(workload, Read(jintFolder, workload), Read(ilFolder, workload)))];
    }

    /// <summary>The section of report.md: the steps both engines finished with both times, then those only one finished.</summary>
    public static string Section(IReadOnlyList<StepComparison> comparisons)
    {
        var both = comparisons.SelectMany(c => c.Both.Select(step => (c.Workload, step.Step, step.JintMs, step.IlMs))).ToList();
        var only = comparisons.SelectMany(c => c.OnlyJint.Select(step => (c.Workload, Step: step, Engine: "Jint"))
            .Concat(c.OnlyIl.Select(step => (c.Workload, Step: step, Engine: "Script.IL")))).ToList();
        var text = new StringBuilder("## Speedometer 3: Jint and Script.IL\n\n")
            .Append("No score: neither engine finishes a whole workload yet. Compared are Speedometer's own times of the step parts ")
            .Append("both engines finished (from their step logs, `speedometer/<workload>.steps.tsv` and `speedometer-il/<workload>.steps.tsv`), ")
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
}
