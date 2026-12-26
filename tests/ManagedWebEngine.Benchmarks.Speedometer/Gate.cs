using System.Globalization;
using System.Text;
using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Benchmarks.Speedometer;

/// <summary>
/// The gate of the Speedometer run (#1500): <c>baseline.txt</c> lists the workloads that finish in the engine (one name per
/// line); with <c>--gate</c> a listed workload that is not <see cref="WorkloadStatus.Passed"/> after one repetition is a
/// regression. Times and the score are never compared.
/// </summary>
internal static class SpeedometerGate
{
    /// <summary>
    /// The result a workload of the baseline ends with: its first result when it passed (or is not in the baseline), otherwise
    /// the result of one repetition, which guards against a random timeout. <paramref name="rerun"/> returns null when there is
    /// no time left for it; the first result stays then.
    /// </summary>
    public static async Task<WorkloadResult> RunWithRetryAsync(WorkloadResult first, IReadOnlySet<string> baseline,
        Func<Task<WorkloadResult?>> rerun)
    {
        if (first.Status == WorkloadStatus.Passed || !baseline.Contains(first.Workload))
        {
            return first;
        }

        return await rerun() is { Status: not WorkloadStatus.NotRun } second ? second : first;
    }

    /// <summary>
    /// The workloads of the baseline that the run covers (<paramref name="covers"/>) and that did not pass, with their status
    /// ("failed", "timed out", "not run" for a workload the run did not reach or does not know), and the workloads that passed
    /// and are not in the baseline.
    /// </summary>
    public static GateResult Compare(IReadOnlySet<string> baseline, IReadOnlyList<WorkloadResult> results, Func<string, bool> covers) =>
        BaselineGate.Compare(baseline,
            results.ToDictionary(r => r.Workload, r => r.Status == WorkloadStatus.Passed ? BaselineGate.Pass : StatusText(r.Status), StringComparer.Ordinal),
            covers);

    /// <summary>The status as the report writes it.</summary>
    public static string StatusText(WorkloadStatus status) => status switch
    {
        WorkloadStatus.Passed => "passed",
        WorkloadStatus.Failed => "failed",
        WorkloadStatus.TimedOut => "timed out",
        _ => "not run",
    };

    /// <summary>The report part of a gate run: the regressions (with the first error) and the workloads that newly pass.</summary>
    public static string Section(string baselineFile, GateResult gate, IReadOnlyList<WorkloadResult> results)
    {
        var section = new StringBuilder("\n### Gate\n\n");
        section.Append(CultureInfo.InvariantCulture,
            $"Gate against `{baselineFile}`: **{gate.Regressions.Count} regressions** (workloads of the baseline that did not pass, also not on a repetition; `regressions.txt`), ")
            .Append(CultureInfo.InvariantCulture, $"{gate.NewlyPassed.Count} newly passed (`newly-passed.txt`, they do not fail the gate).\n");
        if (gate.Regressions.Count > 0)
        {
            section.Append("\n| Workload | Now | First error / reason |\n|---|---|---|\n");
            foreach (var regression in gate.Regressions)
            {
                var reason = (results.FirstOrDefault(r => r.Workload == regression.Test)?.Reason ?? "")
                    .ReplaceLineEndings(" ").Replace("|", "\\|", StringComparison.Ordinal);
                section.Append("| ").Append(regression.Test).Append(" | ").Append(regression.Now).Append(" | ")
                    .Append(reason.Length > 200 ? reason[..200] + "…" : reason).Append(" |\n");
            }
        }

        return section.ToString();
    }
}
