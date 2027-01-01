using ManagedWebEngine.Conformance.Gate;

namespace ManagedWebEngine.Conformance.Test262.Tests;

/// <summary>The per-test baseline and the gate every conformance runner shares (#1499).</summary>
public sealed class BaselineGateTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("conformance-gate-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void A_test_of_the_baseline_that_fails_now_is_a_regression_and_a_newly_passed_test_is_not()
    {
        var gate = BaselineGate.Compare(Set("a.js", "b.js"), Results(("a.js", "pass"), ("b.js", "fail"), ("c.js", "pass")), _ => true);

        Assert.Equal([new Regression("b.js", "fail")], gate.Regressions);
        Assert.Equal(["c.js"], gate.NewlyPassed);
    }

    [Fact]
    public void A_test_of_the_baseline_that_is_skipped_or_left_out_now_is_a_regression()
    {
        var gate = BaselineGate.Compare(Set("a.js", "b.js", "c.js"), Results(("a.js", "pass"), ("b.js", "skip")), _ => true);

        Assert.Equal([new Regression("b.js", "skip"), new Regression("c.js", BaselineGate.NotRun)], gate.Regressions);
    }

    [Fact]
    public void Tests_outside_the_run_are_no_regression()
    {
        var gate = BaselineGate.Compare(Set("built-ins/a.js", "language/b.js"), Results(("built-ins/a.js", "pass")),
            test => test.StartsWith("built-ins/", StringComparison.Ordinal));

        Assert.Empty(gate.Regressions);
    }

    [Fact]
    public void The_options_come_off_the_arguments_and_only_runs_the_units_of_the_listed_ids()
    {
        var only = Path.Combine(_folder, "only.txt");
        File.WriteAllText(only, "dom/a.html\tsubtest one\ndom/b.html\n");

        var (options, rest) = GateOptions.Take(["--engine", "il", "--gate", "data", "--only", only, "results", "--update-baseline"]);

        Assert.Equal(["--engine", "il", "data", "results"], rest);
        Assert.True(options.Gate);
        Assert.True(options.UpdateBaseline);
        Assert.True(options.Runs("dom/a.html"));
        Assert.True(options.Runs("dom/b.html"));
        Assert.False(options.Runs("dom/c.html"));
        Assert.True(options.Covers(TestId.Of("dom/a.html", "subtest one")));
        Assert.False(options.Covers(TestId.Of("dom/a.html", "subtest two")));
        Assert.True(options.Covers(TestId.Of("dom/b.html", "any subtest")));
        Assert.Equal(GateOptions.None, GateOptions.Take(["data", "results"]).Options);
    }

    [Fact]
    public void The_gate_writes_the_regressions_and_fails_with_its_exit_code()
    {
        var baseline = Path.Combine(_folder, "baseline.txt");
        File.WriteAllText(baseline, "2 of 3\n");
        TestList.Write(TestList.PathOf(baseline), ["b.js", "a.js"]);

        var (section, exitCode) = BaselineGate.Finish(new GateOptions(true, false, null), baseline, _folder,
            Results(("a.js", "pass"), ("b.js", "fail"), ("c.js", "pass")), _ => true, complete: true, passed: 2, total: 3);

        Assert.Equal(GateOptions.RegressionExitCode, exitCode);
        Assert.Contains("**1 regressions**", section, StringComparison.Ordinal);
        Assert.Contains("| `b.js` | fail |", section, StringComparison.Ordinal);
        Assert.Equal("b.js\n", File.ReadAllText(Path.Combine(_folder, "regressions.txt")));
        Assert.Equal("c.js\n", File.ReadAllText(Path.Combine(_folder, "newly-passed.txt")));
    }

    [Fact]
    public void Only_newly_passed_tests_pass_the_gate_and_without_options_nothing_happens()
    {
        var baseline = Path.Combine(_folder, "baseline.txt");
        TestList.Write(TestList.PathOf(baseline), ["a.js"]);
        var results = Results(("a.js", "pass"), ("b.js", "pass"));

        Assert.Equal(0, BaselineGate.Finish(new GateOptions(true, false, null), baseline, _folder, results, _ => true, true, 2, 2).ExitCode);
        File.Delete(Path.Combine(_folder, "regressions.txt"));
        Assert.Equal((string.Empty, 0), BaselineGate.Finish(GateOptions.None, baseline, _folder, Results(("a.js", "fail")), _ => true, true, 0, 1));
        Assert.False(File.Exists(Path.Combine(_folder, "regressions.txt")));
    }

    [Fact]
    public void The_gate_fails_without_a_list_to_compare_with()
    {
        var (section, exitCode) = BaselineGate.Finish(new GateOptions(true, false, null), Path.Combine(_folder, "baseline.txt"), _folder,
            Results(("a.js", "pass")), _ => true, complete: true, passed: 1, total: 1);

        Assert.Equal(GateOptions.RegressionExitCode, exitCode);
        Assert.Contains("--update-baseline", section, StringComparison.Ordinal);
    }

    [Fact]
    public void Update_baseline_writes_the_sorted_list_and_the_count_and_keeps_the_notes()
    {
        var baseline = Path.Combine(_folder, "baseline-parser.txt");
        File.WriteAllText(baseline, "1 of 9\n\n# a note\n");

        var exitCode = BaselineGate.Finish(new GateOptions(false, true, null), baseline, _folder,
            Results(("b.js", "pass"), ("a.js", "pass"), ("c.js", "fail")), _ => true, complete: true, passed: 2, total: 3).ExitCode;

        Assert.Equal(0, exitCode);
        Assert.Equal("2 of 3\n\n# a note\n", File.ReadAllText(baseline));
        Assert.Equal("a.js\nb.js\n", File.ReadAllText(Path.Combine(_folder, "baseline-parser-passed.txt")));
    }

    [Fact]
    public void Update_baseline_writes_nothing_after_a_partial_run()
    {
        var baseline = Path.Combine(_folder, "baseline.txt");

        var exitCode = BaselineGate.Finish(new GateOptions(false, true, null), baseline, _folder, Results(("a.js", "pass")), _ => true,
            complete: false, passed: 1, total: 1).ExitCode;

        Assert.NotEqual(0, exitCode);
        Assert.False(File.Exists(baseline));
        Assert.False(File.Exists(TestList.PathOf(baseline)));
    }

    [Fact]
    public void A_partial_list_without_a_file_yet_is_a_note_of_the_gate_and_no_regression()
    {
        var (section, exitCode) = BaselineGate.Finish(new GateOptions(true, false, null), Path.Combine(_folder, "baseline-testharness-all.txt"),
            _folder, Results(("a.html\tone", "fail")), _ => true, complete: true, passed: 0, total: 1, partial: true);

        Assert.Equal(0, exitCode);
        Assert.Contains("no regression is looked for", section, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_folder, "regressions.txt")));
    }

    [Fact]
    public void A_partial_update_rewrites_only_the_pages_it_ran_and_keeps_the_other_entries_and_the_count()
    {
        var baseline = Path.Combine(_folder, "baseline-testharness-all.txt");
        File.WriteAllText(baseline, "5 of 9\n");
        File.WriteAllText(TestList.PathOf(baseline), "css/cssom/a.html\told\ndom/b.html\tkept\nstreams/c.html\tkept\n");

        var exitCode = BaselineGate.Finish(new GateOptions(false, true, null), baseline, _folder,
            Results(("css/cssom/a.html\tone", "pass"), ("css/cssom/a.html\ttwo", "fail"), ("css/cssom/d.html", "timeout")),
            _ => true, complete: false, passed: 1, total: 3, partial: true).ExitCode;

        Assert.Equal(0, exitCode);
        Assert.Equal("5 of 9\n", File.ReadAllText(baseline));
        Assert.Equal("css/cssom/a.html\tone\ndom/b.html\tkept\nstreams/c.html\tkept\n", File.ReadAllText(TestList.PathOf(baseline)));
    }

    [Fact]
    public void A_partial_update_without_a_list_yet_starts_it()
    {
        var baseline = Path.Combine(_folder, "baseline-testharness-all.txt");

        var exitCode = BaselineGate.Finish(new GateOptions(false, true, null), baseline, _folder, Results(("css/cssom/a.html\tone", "pass")),
            _ => true, complete: false, passed: 1, total: 1, partial: true).ExitCode;

        Assert.Equal(0, exitCode);
        Assert.Equal("css/cssom/a.html\tone\n", File.ReadAllText(TestList.PathOf(baseline)));
        Assert.False(File.Exists(baseline));
    }

    private static HashSet<string> Set(params string[] tests) => tests.ToHashSet(StringComparer.Ordinal);

    private static Dictionary<string, string> Results(params (string Test, string Result)[] results) =>
        results.ToDictionary(entry => entry.Test, entry => entry.Result, StringComparer.Ordinal);
}
