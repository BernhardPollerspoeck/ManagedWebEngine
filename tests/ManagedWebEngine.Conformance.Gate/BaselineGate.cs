using System.Globalization;
using System.Text;

namespace ManagedWebEngine.Conformance.Gate;

/// <summary>A test that passed in the baseline and does not pass now: <see cref="Now"/> is its result, or "not run".</summary>
public sealed record Regression(string Test, string Now);

/// <summary>The comparison of a run with the baseline's list: the regressions, and the tests that pass now and did not.</summary>
public sealed record GateResult(IReadOnlyList<Regression> Regressions, IReadOnlyList<string> NewlyPassed);

/// <summary>The gate of a conformance runner (#1499): compares the run per test with the baseline's list of passed tests.</summary>
public static class BaselineGate
{
    /// <summary>The result of a passed test in the runners' results.</summary>
    public const string Pass = "pass";

    /// <summary>The result of a failed test in the runners that have no result name of their own.</summary>
    public const string Fail = "fail";

    /// <summary>The result of a test of the baseline the run did not run (left out, skipped by a list, not reached, gone).</summary>
    public const string NotRun = "not run";

    private const int ListedInReport = 100;

    /// <summary>
    /// Every test of the baseline's list that the run covers (<paramref name="covers"/>) and that did not pass now (failed,
    /// skipped, timed out or not run) is a regression; every test that passed now and is not on the list is newly passed.
    /// </summary>
    public static GateResult Compare(IReadOnlySet<string> baselinePassed, IReadOnlyDictionary<string, string> now, Func<string, bool> covers)
    {
        var regressions = baselinePassed
            .Where(covers)
            .Select(test => new Regression(test, now.TryGetValue(test, out var result) ? result : NotRun))
            .Where(regression => regression.Now != Pass)
            .OrderBy(regression => regression.Test, StringComparer.Ordinal)
            .ToList();
        var newlyPassed = now
            .Where(entry => entry.Value == Pass && !baselinePassed.Contains(entry.Key))
            .Select(entry => entry.Key)
            .Order(StringComparer.Ordinal)
            .ToList();
        return new GateResult(regressions, newlyPassed);
    }

    /// <summary>
    /// What the options ask for after a run: with <c>--gate</c> the comparison with the baseline's list (written to
    /// <c>regressions.txt</c> and <c>newly-passed.txt</c> in the results folder, and a report section), with
    /// <c>--update-baseline</c> the new list and count line (only after a complete run). Without either option it does
    /// nothing and returns an empty section and exit code 0.
    /// </summary>
    /// <param name="results">Each test the run reached and its result (<see cref="Pass"/> for a passed one).</param>
    /// <param name="inScope">Whether a test of the baseline belongs to this run (its path prefixes or directories).</param>
    /// <param name="complete">Whether the run ran the whole suite: no prefix, no <c>--only</c>, every page within its budget.</param>
    /// <param name="passed">The run's passed count for the baseline file's count line.</param>
    /// <param name="total">The run's total for the count line.</param>
    /// <param name="partial">
    /// The list may be written by a part of the suite (#1608, the testharness.js pages of all directories): <c>--gate</c>
    /// without the list is a hint instead of a failure, and <c>--update-baseline</c> after a run that was not complete
    /// rewrites only the ids of the units it reached and keeps every other id of the list and the count line.
    /// </param>
    public static (string Section, int ExitCode) Finish(GateOptions options, string baselineFile, string resultsFolder,
        IReadOnlyDictionary<string, string> results, Func<string, bool> inScope, bool complete, int passed, int total, bool partial = false)
    {
        var section = new StringBuilder();
        var exitCode = 0;
        var listFile = baselineFile == "-" ? null : TestList.PathOf(baselineFile);
        var folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(resultsFolder));
        if (options.Gate)
        {
            section.Append("### Gate\n\n");
            if (partial && listFile is not null && !File.Exists(listFile))
            {
                section.Append(CultureInfo.InvariantCulture,
                    $"No list of the passed tests yet (`{Display(listFile)}`), so no regression is looked for; write it with `--update-baseline`.\n");
                Console.WriteLine($"Gate: no list of the passed tests yet ({listFile}), not gated");
            }
            else if (listFile is null || TestList.Read(listFile) is not { } baselinePassed)
            {
                section.Append(listFile is null
                    ? "No baseline to compare with (only some directories ran); the gate fails.\n"
                    : $"No list of the passed tests (`{Display(listFile)}`); write it with `--update-baseline`. The gate fails.\n");
                Console.WriteLine($"Gate: no list of the passed tests{(listFile is null ? string.Empty : " (" + listFile + ")")}, the gate fails");
                exitCode = GateOptions.RegressionExitCode;
            }
            else
            {
                var gate = Compare(baselinePassed, results, test => options.Covers(test) && inScope(test));
                File.WriteAllText(Path.Combine(resultsFolder, "regressions.txt"), string.Concat(gate.Regressions.Select(r => r.Test + "\n")));
                File.WriteAllText(Path.Combine(resultsFolder, "newly-passed.txt"), string.Concat(gate.NewlyPassed.Select(test => test + "\n")));
                section.Append(CultureInfo.InvariantCulture,
                        $"Gate against `{Display(listFile)}`: **{gate.Regressions.Count} regressions** (passed in the baseline, now failed, ")
                    .Append(CultureInfo.InvariantCulture,
                        $"skipped or not run; `{folder}/regressions.txt`), {gate.NewlyPassed.Count} newly passed (`{folder}/newly-passed.txt`, ")
                    .Append("they do not fail the gate).\n");
                if (gate.Regressions.Count > 0)
                {
                    section.Append("\n| Test | Now |\n|---|---|\n");
                    foreach (var regression in gate.Regressions.Take(ListedInReport))
                    {
                        section.Append("| `").Append(regression.Test.Replace("\t", " › ", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal))
                            .Append("` | ").Append(regression.Now).Append(" |\n");
                    }

                    if (gate.Regressions.Count > ListedInReport)
                    {
                        section.Append(CultureInfo.InvariantCulture, $"\nAnd {gate.Regressions.Count - ListedInReport} more in `{folder}/regressions.txt`.\n");
                    }

                    exitCode = GateOptions.RegressionExitCode;
                }

                Console.WriteLine($"Gate: {gate.Regressions.Count} regressions, {gate.NewlyPassed.Count} newly passed");
            }
        }

        if (options.UpdateBaseline)
        {
            if (partial && listFile is not null && !complete)
            {
                // Only the ids of the units this run reached change; the count line stays the whole suite's.
                var reached = results.Keys.Select(TestId.Unit).ToHashSet(StringComparer.Ordinal);
                var kept = (TestList.Read(listFile) ?? new HashSet<string>()).Where(id => !reached.Contains(TestId.Unit(id)));
                TestList.Write(listFile, kept.Concat(results.Where(entry => entry.Value == Pass).Select(entry => entry.Key)));
                Console.WriteLine($"Baseline list updated for the {reached.Count} units of this run: {listFile} ({baselineFile} unchanged)");
            }
            else if (listFile is null || !complete)
            {
                Console.Error.WriteLine("--update-baseline: not written, the run did not run the whole suite (a prefix, --only or the time budget).");
                exitCode = exitCode == 0 ? 2 : exitCode;
            }
            else
            {
                TestList.Write(listFile, results.Where(entry => entry.Value == Pass).Select(entry => entry.Key));
                TestList.WriteCount(baselineFile, passed, total);
                Console.WriteLine($"Baseline updated: {baselineFile} ({passed} of {total}) and {listFile}");
            }
        }

        return (section.ToString(), exitCode);
    }

    private static string Display(string path) => Path.GetRelativePath(Directory.GetCurrentDirectory(), path).Replace('\\', '/');
}
