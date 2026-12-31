using System.Text.Json;

namespace ManagedWebEngine.Benchmarks.Speedometer.Tests;

/// <summary>The engine option and the comparison of Jint and Script.IL per step (#1583).</summary>
public sealed class EngineComparisonTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-speedometer-engines-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("jint", false)]
    [InlineData("il", true)]
    public void Engine_takes_jint_or_il(string name, bool ownEngine) => Assert.Equal(ownEngine, EngineRunOptions.ParseEngine(name));

    [Fact]
    public void Any_other_engine_is_a_usage_error() => Assert.Null(EngineRunOptions.ParseEngine("v8"));

    [Fact]
    public void The_default_run_options_run_jint_and_read_no_steps()
    {
        Assert.False(EngineRunOptions.None.OwnScriptEngine);
        Assert.False(EngineRunOptions.None.Steps);
    }

    [Fact]
    public void Both_lists_the_steps_both_engines_finished_and_names_the_steps_only_one_finished()
    {
        var comparison = EngineComparison.Compare("TodoMVC-JavaScript-ES5",
            [KeyValuePair.Create("Adding100Items-sync", 40.0), KeyValuePair.Create("Adding100Items-async", 2.0), KeyValuePair.Create("CompletingAllItems-sync", 30.0)],
            [KeyValuePair.Create("Adding100Items-sync", 80.0), KeyValuePair.Create("Adding100Items-async", 3.0), KeyValuePair.Create("DeletingAllItems-sync", 9.0)]);

        Assert.Equal([("Adding100Items-sync", 40.0, 80.0), ("Adding100Items-async", 2.0, 3.0)], comparison.Both);
        Assert.Equal(["CompletingAllItems-sync"], comparison.OnlyJint);
        Assert.Equal(["DeletingAllItems-sync"], comparison.OnlyIl);
    }

    [Fact]
    public async Task The_results_of_both_runs_give_the_section_with_both_times_and_the_steps_of_one_engine()
    {
        var jint = Directory.CreateDirectory(Path.Combine(_folder, "speedometer")).FullName;
        var il = Directory.CreateDirectory(Path.Combine(_folder, "speedometer-il")).FullName;
        await WriteResultsAsync(jint,
            new WorkloadResult("TodoMVC-JavaScript-ES5", WorkloadStatus.TimedOut, null, 120, "no result within 120 s")
            {
                Steps = [KeyValuePair.Create("Adding100Items-sync", 40.0), KeyValuePair.Create("Adding100Items-async", 2.5)],
            },
            new WorkloadResult("Perf-Dashboard", WorkloadStatus.Failed, null, 3, "TypeError"));
        // Script.IL failed after one step; Perf-Dashboard it got further than Jint.
        await WriteResultsAsync(il,
            new WorkloadResult("TodoMVC-JavaScript-ES5", WorkloadStatus.Failed, null, 2, "TypeError") { Steps = [KeyValuePair.Create("Adding100Items-sync", 100.0)] },
            new WorkloadResult("Perf-Dashboard", WorkloadStatus.Failed, null, 3, "TypeError") { Steps = [KeyValuePair.Create("Render-sync", 7.0)] });

        var comparisons = EngineComparison.CompareFolders(jint, il);
        var section = EngineComparison.Section(comparisons);

        Assert.Equal(["Perf-Dashboard", "TodoMVC-JavaScript-ES5"], comparisons.Select(c => c.Workload));
        Assert.StartsWith("## Speedometer 3: Jint and Script.IL\n\nNo score", section, StringComparison.Ordinal);
        Assert.Contains("1 step parts finished by both: Jint 40.0 ms, Script.IL 100.0 ms in total, Script.IL / Jint **2.50**.\n", section, StringComparison.Ordinal);
        Assert.Contains("| TodoMVC-JavaScript-ES5 | Adding100Items-sync | 40.0 | 100.0 | 2.50 |\n", section, StringComparison.Ordinal);
        Assert.Contains("| Perf-Dashboard | Render-sync | Script.IL |\n", section, StringComparison.Ordinal);
        Assert.Contains("| TodoMVC-JavaScript-ES5 | Adding100Items-async | Jint |\n", section, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_without_results_finished_no_step()
    {
        var jint = Directory.CreateDirectory(Path.Combine(_folder, "speedometer")).FullName;
        File.WriteAllText(Path.Combine(jint, "results.json"), JsonSerializer.Serialize(new
        {
            ManagedWebEngine = new { Workloads = new[] { new WorkloadResult("Perf-Dashboard", WorkloadStatus.Failed, null, 3, "TypeError") { Steps = [KeyValuePair.Create("Render-sync", 7.0)] } } },
        }, EngineComparison.ResultsJsonOptions));

        var comparison = Assert.Single(EngineComparison.CompareFolders(jint, Path.Combine(_folder, "speedometer-il")));

        Assert.Empty(comparison.Both);
        Assert.Equal(["Render-sync"], comparison.OnlyJint);
    }

    [Fact]
    public void Without_a_common_step_the_section_says_so()
    {
        var section = EngineComparison.Section([EngineComparison.Compare("Perf-Dashboard", [], [])]);

        Assert.Contains("No step part was finished by both engines.", section, StringComparison.Ordinal);
        Assert.Contains("No step part was finished by only one of them.", section, StringComparison.Ordinal);
    }

    /// <summary>A results.json as the run writes it: the engine's workloads with their steps, next to other figures.</summary>
    private static Task WriteResultsAsync(string folder, params WorkloadResult[] workloads) =>
        File.WriteAllTextAsync(Path.Combine(folder, "results.json"), JsonSerializer.Serialize(new
        {
            Speedometer = "3.1",
            ScriptEngine = "Jint",
            ManagedWebEngine = new { Score = (double?)null, Workloads = workloads },
            Chromium = new { Version = (string?)null, Score = (double?)null, Workloads = Array.Empty<WorkloadResult>() },
        }, EngineComparison.ResultsJsonOptions));
}
