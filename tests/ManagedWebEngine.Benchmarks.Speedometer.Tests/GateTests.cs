namespace ManagedWebEngine.Benchmarks.Speedometer.Tests;

public sealed class GateTests
{
    private static readonly IReadOnlySet<string> Baseline = new HashSet<string> { "A", "B", "C" };

    private static WorkloadResult Result(string workload, WorkloadStatus status) =>
        new(workload, status, status == WorkloadStatus.Passed ? 100 : null, 1, status == WorkloadStatus.Passed ? null : "reason of " + workload);

    [Fact]
    public void A_workload_of_the_baseline_that_does_not_pass_is_a_regression_with_its_status()
    {
        var results = new[]
        {
            Result("A", WorkloadStatus.Passed),
            Result("B", WorkloadStatus.TimedOut),
            Result("C", WorkloadStatus.Failed),
        };

        var gate = SpeedometerGate.Compare(Baseline, results, _ => true);

        Assert.Equal([("B", "timed out"), ("C", "failed")], gate.Regressions.Select(r => (r.Test, r.Now)));
        Assert.Empty(gate.NewlyPassed);
    }

    [Fact]
    public void A_workload_of_the_baseline_that_was_not_run_or_is_missing_is_a_regression()
    {
        var results = new[] { Result("A", WorkloadStatus.NotRun) };

        var gate = SpeedometerGate.Compare(Baseline, results, _ => true);

        Assert.Equal([("A", "not run"), ("B", "not run"), ("C", "not run")], gate.Regressions.Select(r => (r.Test, r.Now)));
    }

    [Fact]
    public void A_workload_outside_the_baseline_never_fails_the_gate_and_is_newly_passed_when_it_passes()
    {
        var results = new[]
        {
            Result("A", WorkloadStatus.Passed),
            Result("B", WorkloadStatus.Passed),
            Result("C", WorkloadStatus.Passed),
            Result("D", WorkloadStatus.Passed),
            Result("E", WorkloadStatus.Failed),
        };

        var gate = SpeedometerGate.Compare(Baseline, results, _ => true);

        Assert.Empty(gate.Regressions);
        Assert.Equal(["D"], gate.NewlyPassed);
    }

    [Fact]
    public void Times_never_matter_only_whether_a_workload_passed()
    {
        var slow = new WorkloadResult("A", WorkloadStatus.Passed, 1_000_000, 900, null);

        Assert.Empty(SpeedometerGate.Compare(new HashSet<string> { "A" }, [slow], _ => true).Regressions);
    }

    [Fact]
    public void An_empty_baseline_has_no_regression()
    {
        var gate = SpeedometerGate.Compare(new HashSet<string>(), [Result("A", WorkloadStatus.Failed)], _ => true);

        Assert.Empty(gate.Regressions);
        Assert.Empty(gate.NewlyPassed);
    }

    [Fact]
    public void A_run_of_some_workloads_only_looks_at_these()
    {
        var gate = SpeedometerGate.Compare(Baseline, [Result("B", WorkloadStatus.Failed)], workload => workload == "B");

        Assert.Equal(["B"], gate.Regressions.Select(r => r.Test));
    }

    [Fact]
    public async Task A_passed_workload_is_not_run_again()
    {
        var calls = 0;
        var first = Result("A", WorkloadStatus.Passed);

        var result = await SpeedometerGate.RunWithRetryAsync(first, Baseline, () => { calls++; return Task.FromResult<WorkloadResult?>(null); });

        Assert.Same(first, result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_failed_workload_outside_the_baseline_is_not_run_again()
    {
        var calls = 0;
        var first = Result("D", WorkloadStatus.TimedOut);

        var result = await SpeedometerGate.RunWithRetryAsync(first, Baseline, () => { calls++; return Task.FromResult<WorkloadResult?>(null); });

        Assert.Same(first, result);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_workload_of_the_baseline_that_timed_out_passes_on_its_repetition()
    {
        var calls = 0;
        var second = Result("A", WorkloadStatus.Passed);

        var result = await SpeedometerGate.RunWithRetryAsync(Result("A", WorkloadStatus.TimedOut), Baseline,
            () => { calls++; return Task.FromResult<WorkloadResult?>(second); });

        Assert.Same(second, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_workload_of_the_baseline_is_run_only_once_more_and_the_repetition_decides()
    {
        var calls = 0;
        var second = Result("A", WorkloadStatus.Failed);

        var result = await SpeedometerGate.RunWithRetryAsync(Result("A", WorkloadStatus.TimedOut), Baseline,
            () => { calls++; return Task.FromResult<WorkloadResult?>(second); });

        Assert.Same(second, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Without_time_for_a_repetition_the_first_result_stays()
    {
        var first = Result("A", WorkloadStatus.TimedOut);

        Assert.Same(first, await SpeedometerGate.RunWithRetryAsync(first, Baseline, () => Task.FromResult<WorkloadResult?>(null)));
        Assert.Same(first, await SpeedometerGate.RunWithRetryAsync(first, Baseline,
            () => Task.FromResult<WorkloadResult?>(Result("A", WorkloadStatus.NotRun))));
    }

    [Fact]
    public void The_section_lists_the_regressions_with_their_reason_and_says_where_the_files_are()
    {
        var results = new[] { Result("B", WorkloadStatus.Failed) };
        var gate = SpeedometerGate.Compare(Baseline, results, workload => workload == "B");

        var section = SpeedometerGate.Section("tests/x/baseline.txt", gate, results);

        Assert.Contains("**1 regressions**", section);
        Assert.Contains("| B | failed | reason of B |", section);
        Assert.Contains("`tests/x/baseline.txt`", section);
    }
}
