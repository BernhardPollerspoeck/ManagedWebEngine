using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

/// <summary>
/// A real testharness.js page through the runner's own path (#1287): the page runs in the headless engine from the static
/// file server with the vendored testharness.js and our testharnessreport.js, and its result line is parsed as the runner
/// does. It fails when the result lines stop reaching the runner (as when window.parent was missing and testharness.js
/// threw on every dispatch, so every page counted as one failed subtest).
/// </summary>
public sealed class TestharnessPageTests
{
    [Fact]
    public async Task A_page_with_one_passing_and_one_failing_subtest_reports_one_of_two()
    {
        var wpt = Path.Combine(RepositoryRoot(), "tests", "data", "wpt");
        var folder = Directory.CreateTempSubdirectory("wpt-testharness-page");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "resources"));
            foreach (var script in new[] { "testharness.js", "testharnessreport.js" })
            {
                File.Copy(Path.Combine(wpt, "resources", script), Path.Combine(folder.FullName, "resources", script));
            }

            File.WriteAllText(Path.Combine(folder.FullName, "page.html"), """
                <!DOCTYPE html>
                <title>one passing and one failing subtest</title>
                <script src="/resources/testharness.js"></script>
                <script src="/resources/testharnessreport.js"></script>
                <script>
                test(() => assert_equals(window.parent, window), "passes: a top-level page is its own parent");
                test(() => assert_equals(1 + 1, 3), "fails: a wrong sum");
                </script>
                """);
            using var server = new StaticFileServer(folder.FullName);

            var line = await RenderWorker.RunPageAsync(server.BaseUrl + "page.html", 800, 600);

            Assert.StartsWith("ok\t", line);
            var result = TestharnessResult.Parse(line[3..]);
            Assert.NotNull(result);
            Assert.Equal(HarnessStatus.Ok, result.Status);
            Assert.Equal(2, result.Total);
            Assert.Equal(1, result.Passed);
            Assert.Equal(SubtestStatus.Fail, result.Subtests.Single(subtest => subtest.Name.StartsWith("fails", StringComparison.Ordinal)).Status);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("The script ran longer than the time limit and was stopped.", true)]
    [InlineData("The script ran longer than 5 s and was stopped.", true)]
    [InlineData("Uncaught TypeError: x is not a function", false)]
    public void The_time_limit_stop_of_either_engine_is_recognised(string text, bool expected) =>
        Assert.Equal(expected, RenderWorker.IsScriptTimeLimitStop(text));

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }
}
