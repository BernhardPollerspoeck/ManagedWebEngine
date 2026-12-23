namespace ManagedWebEngine.Benchmarks.Speedometer.Tests;

public sealed class WorkloadsTests
{
    [Fact]
    public void Default_suites_are_the_enabled_suites_of_the_vendored_tests_mjs_in_their_order()
    {
        var suites = Workloads.DefaultSuites(SpeedometerFolder());

        Assert.Equal(20, suites.Count);
        Assert.Equal("TodoMVC-JavaScript-ES5", suites[0]);
        Assert.Equal("Perf-Dashboard", suites[^1]);
        Assert.Contains("TodoMVC-Lit-Complex-DOM", suites);
        // Disabled upstream, so neither run nor vendored.
        Assert.DoesNotContain("TodoMVC-Lit", suites);
        Assert.DoesNotContain("TodoMVC-React", suites);
    }

    [Fact]
    public void Default_suites_skip_a_suite_marked_disabled()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-speedometer-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "resources"));
            File.WriteAllText(Path.Combine(folder, "resources", "tests.mjs"), """
                Suites.push({
                    name: "First",
                    url: "first/index.html",
                    tests: [],
                });

                Suites.push({
                    name: "Second",
                    url: "second/index.html",
                    disabled: true,
                    tests: [],
                });

                Suites.push({
                    name: "Third",
                    url: "third/index.html",
                });
                """);

            Assert.Equal(new[] { "First", "Third" }, Workloads.DefaultSuites(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Score_is_1000_divided_by_the_geometric_mean_of_the_workload_times()
    {
        Assert.Equal(10, Workloads.Score([100])!.Value, 9);
        // Geometric mean of 50 and 200 is 100.
        Assert.Equal(10, Workloads.Score([50, 200])!.Value, 9);
        Assert.Null(Workloads.Score([]));
    }

    [Fact]
    public void The_result_text_gives_the_total_or_null_after_an_error()
    {
        Assert.Equal(123.5, Workloads.ParseTotal("""{"total":123.5}"""));
        Assert.Null(Workloads.ParseTotal("""{"total":null}"""));
    }

    [Fact]
    public void The_steps_text_gives_the_finished_step_parts_in_order_and_the_latest_mark()
    {
        const string json = """
            {"marks":[["Adding100Items-start",10.5],["Adding100Items-sync-end",900],["Adding100Items-async-start",900.1]],
             "measures":[["Adding100Items-sync",889.5],["Adding100Items-async",12.25]]}
            """;

        Assert.Equal([KeyValuePair.Create("Adding100Items-sync", 889.5), KeyValuePair.Create("Adding100Items-async", 12.25)],
            Workloads.ParseStepMeasures(json));
        Assert.Equal("Adding100Items-async-start", Workloads.LastStepMark(json));
        Assert.Null(Workloads.LastStepMark("""{"marks":[],"measures":[]}"""));
        Assert.Contains("\"TodoMVC-JavaScript-ES5.\"", Workloads.StepsScript("TodoMVC-JavaScript-ES5"));
    }

    [Fact]
    public void The_script_timeout_option_takes_seconds_or_off()
    {
        Assert.Null(Workloads.ScriptLimits(null));
        Assert.Null(Workloads.ScriptLimits("off")!.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), Workloads.ScriptLimits("30")!.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(2.5), Workloads.ScriptLimits("2.5")!.Timeout);
        // Only the time limit changes; the others stay the engine's defaults.
        Assert.Equal(ManagedWebEngine.Script.ScriptLimits.Default.MaxMemoryBytes, Workloads.ScriptLimits("30")!.MaxMemoryBytes);
        Assert.Throws<FormatException>(() => Workloads.ScriptLimits("0"));
        Assert.Throws<FormatException>(() => Workloads.ScriptLimits("soon"));
    }

    [Fact]
    public async Task The_step_log_writes_one_line_per_event_with_every_column()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-steplog-").FullName;
        try
        {
            var file = Path.Combine(folder, "steps.tsv");
            await using (var log = new StepLog(file, null))
            {
                log.Steps("""{"marks":[["Adding100Items-start",1]],"measures":[["Adding100Items-sync",5]]}""");
                log.Metrics(new ManagedWebEngine.Host.PerformanceMetricsReported(new ManagedWebEngine.Host.PageId(1), -1,
                    new ManagedWebEngine.Host.PerformanceCounters(1000, 3, 0, 4, 1.5f, 2, 2.5f, 0.5f, 0.25f, 4000, 4100), default,
                    [new ManagedWebEngine.Host.LongTask(7, 900, 5000, ManagedWebEngine.Host.LongTaskKind.Script, "app.js")],
                    default, new ManagedWebEngine.Host.EngineProcessMemory(0, 0, 64L * 1024 * 1024, 0, 9, 3, 1, 2.5f)));
                log.Console("The script ran longer than the time limit and was stopped.", "app.js", 0);
            }

            var lines = File.ReadAllLines(file);
            Assert.Equal(StepLog.Header, lines[0]);
            Assert.All(lines, line => Assert.Equal(18, line.Split('\t').Length));
            Assert.Equal(["start", "step", "metrics", "longtask", "console"], lines.Skip(1).Select(line => line.Split('\t')[1]));
            Assert.EndsWith("script time limit: 5 s", lines[1]);
            Assert.EndsWith("Adding100Items-sync 5.0 ms", lines[2]);
            var metrics = lines[3].Split('\t');
            Assert.Equal(["Adding100Items-start", "4000.0", "1.5", "2.5"], metrics[2..6]);
            Assert.Equal("64", metrics[16]);
            Assert.EndsWith("5000.0 ms Script at 900 ms app.js", lines[4]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_page_url_starts_automatically_with_one_iteration_of_one_suite()
    {
        Assert.Equal("http://127.0.0.1:1234/index.html?startAutomatically&iterationCount=1&suite=TodoMVC-React-Complex-DOM",
            Workloads.PageUrl("http://127.0.0.1:1234/", "TodoMVC-React-Complex-DOM"));
    }

    private static string SpeedometerFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ManagedWebEngine.slnx")))
            {
                return Path.Combine(dir.FullName, "tests", "data", "speedometer");
            }
        }

        throw new InvalidOperationException("ManagedWebEngine.slnx not found above " + AppContext.BaseDirectory);
    }
}
