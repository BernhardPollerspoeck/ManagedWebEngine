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
