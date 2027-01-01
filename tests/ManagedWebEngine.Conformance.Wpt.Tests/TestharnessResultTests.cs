using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class TestharnessResultTests
{
    [Fact]
    public void Passed_subtests_are_counted()
    {
        var result = TestharnessResult.Parse(
            """wpt-testharness-result {"status":0,"message":null,"tests":[{"name":"a","status":0,"message":null},{"name":"b","status":0,"message":null}]}""");

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Ok, result.Status);
        Assert.Equal(["a", "b"], result.Subtests.Select(subtest => subtest.Name));
        Assert.Equal(2, result.Passed);
        Assert.Equal(2, result.Total);
    }

    [Fact]
    public void Failed_subtests_keep_their_message_and_do_not_count_as_passed()
    {
        var result = TestharnessResult.Parse(
            """wpt-testharness-result {"status":0,"message":null,"tests":[{"name":"a","status":0,"message":null},{"name":"b","status":1,"message":"assert_equals: expected 1 but got 2"}]}""");

        Assert.NotNull(result);
        Assert.Equal(new Subtest("b", SubtestStatus.Fail, "assert_equals: expected 1 but got 2"), result.Subtests[1]);
        Assert.Equal(1, result.Passed);
        Assert.Equal(2, result.Total);
    }

    [Fact]
    public void A_harness_timeout_keeps_the_subtests_reported_so_far()
    {
        var result = TestharnessResult.Parse(
            """wpt-testharness-result {"status":2,"message":null,"tests":[{"name":"a","status":0,"message":null},{"name":"b","status":2,"message":"Test timed out"},{"name":"c","status":3,"message":null}]}""");

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Timeout, result.Status);
        Assert.Equal([SubtestStatus.Pass, SubtestStatus.Timeout, SubtestStatus.NotRun], result.Subtests.Select(subtest => subtest.Status));
        Assert.Equal(1, result.Passed);
        Assert.Equal(3, result.Total);
    }

    [Fact]
    public void A_page_timeout_counts_as_one_failed_subtest()
    {
        var result = TestharnessResult.PageTimeout(TimeSpan.FromSeconds(10));

        Assert.Equal(HarnessStatus.Timeout, result.Status);
        Assert.Equal("no result within 10 s", result.Message);
        Assert.Equal(0, result.Passed);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public void A_harness_error_without_subtests_counts_as_one_failed_subtest()
    {
        var result = TestharnessResult.Parse("""wpt-testharness-result {"status":1,"message":"Uncaught ReferenceError: x is not defined","tests":[]}""");

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Error, result.Status);
        Assert.Equal("Uncaught ReferenceError: x is not defined", result.Message);
        Assert.Equal(0, result.Passed);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public void A_harness_error_with_subtests_counts_the_subtests()
    {
        var result = TestharnessResult.Parse(
            """wpt-testharness-result {"status":1,"message":"error","tests":[{"name":"a","status":0,"message":null}]}""");

        Assert.NotNull(result);
        Assert.Equal(1, result.Passed);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public void The_crash_line_of_testharness_js_parses_as_a_harness_error()
    {
        var result = TestharnessResult.Parse(TestharnessResult.HarnessCrashLine("testharness.js failed: Uncaught TypeError (line 151)", []));

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Error, result.Status);
        Assert.Equal("testharness.js failed: Uncaught TypeError (line 151)", result.Message);
        Assert.Empty(result.Subtests);
    }

    [Fact]
    public void The_crash_line_keeps_the_subtests_that_finished_before()
    {
        var result = TestharnessResult.Parse(TestharnessResult.HarnessCrashLine("testharness.js failed",
            ["""{"name":"a","status":0,"message":null}""", "not json", """{"name":"b","status":1,"message":"nope"}"""]));

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Error, result.Status);
        Assert.Equal([new Subtest("a", SubtestStatus.Pass, null), new Subtest("b", SubtestStatus.Fail, "nope")], result.Subtests);
        Assert.Equal(1, result.Passed);
        Assert.Equal(2, result.Total);
    }

    [Theory]
    [InlineData("wpt-testharness-result {not json")]
    [InlineData("wpt-testharness-result [1, 2]")]
    public void An_unreadable_result_line_is_a_harness_error(string line)
    {
        var result = TestharnessResult.Parse(line);

        Assert.NotNull(result);
        Assert.Equal(HarnessStatus.Error, result.Status);
        Assert.StartsWith("unreadable result", result.Message);
        Assert.Equal(1, result.Total);
    }

    [Fact]
    public void Other_console_lines_are_no_result()
    {
        Assert.Null(TestharnessResult.Parse("hello"));
    }

    [Theory]
    [InlineData("<script src=/resources/testharness.js></script><script src=/resources/testharnessreport.js></script>", true)]
    [InlineData("<link rel=match href=ref.html><script src=/resources/testharness.js></script>", false)]
    [InlineData("<script>document.title = 'x'</script>", false)]
    public void Only_testharness_pages_that_are_no_reftests_are_testharness_tests(string html, bool expected)
    {
        Assert.Equal(expected, Testharness.IsTestharnessTest(html));
    }

    [Fact]
    public void A_page_runs_once_per_declared_variant()
    {
        Assert.Equal(["?1-1000", "?1001-last"], Testharness.Variants(
            "<meta name=\"variant\" content=\"?1-1000\">\n<meta name=variant content='?1001-last'><title>x</title>"));
        Assert.Empty(Testharness.Variants("<meta charset=utf-8><title>x</title>"));
    }

    [Fact]
    public void Each_subtest_is_a_test_of_the_baseline_and_a_page_without_subtests_is_one()
    {
        var result = TestharnessResult.Parse(
            """wpt-testharness-result {"status":0,"message":null,"tests":[{"name":"a\tb","status":0,"message":null},{"name":"c","status":1,"message":"x"}]}""");
        var broken = TestharnessResult.Parse("""wpt-testharness-result {"status":2,"message":"timeout","tests":[]}""");

        Assert.Equal([("dom/p.html\ta b", "pass"), ("dom/p.html\tc", "fail")], Testharness.PerSubtest("dom/p.html", result!));
        Assert.Equal([("dom/q.html", "timeout")], Testharness.PerSubtest("dom/q.html", broken!));
    }

    [Theory]
    [InlineData("tests/x/baseline-testharness.txt", new[] { "dom/events/" }, true)]
    [InlineData("tests/x/baseline-testharness-il.txt", new[] { "dom/events/" }, true)]
    [InlineData("tests/x/baseline-testharness.txt", new[] { "dom/events/scrolling/" }, false)]
    [InlineData("tests/x/baseline-testharness.txt", new string[0], false)]
    [InlineData("tests/x/baseline-testharness-all.txt", new string[0], true)]
    [InlineData("tests/x/baseline-testharness-all.txt", new[] { "dom/events/" }, false)]
    public void Only_a_run_of_the_baselines_whole_scope_may_update_it(string baselineFile, string[] directories, bool whole) =>
        Assert.Equal(whole, Testharness.WholeScope(baselineFile, directories));

    [Theory]
    [InlineData("css/cssom/CSS.html", new[] { "css", "css/cssom" })]
    [InlineData("css/cssom/support/x/y.html", new[] { "css", "css/cssom" })]
    [InlineData("html/semantics/forms/the-input-element/range.html", new[] { "html", "html/semantics", "html/semantics/forms" })]
    [InlineData("dom/nodes/Node-cloneNode.html?1-10", new[] { "dom", "dom/nodes" })]
    [InlineData("streams/piping/general.any.html", new[] { "streams", "streams/piping" })]
    [InlineData("webcodecs/a.any.html", new[] { "webcodecs" })]
    public void A_page_counts_in_its_first_and_second_folder_and_below_html_semantics_in_the_third(string page, string[] folders) =>
        Assert.Equal(folders, Testharness.Folders(page));

    [Fact]
    public void The_table_per_folder_has_the_passed_subtests_of_all_in_each_folder()
    {
        var table = Testharness.FolderTable(new Dictionary<string, (int, int)>
        {
            ["html/semantics/forms"] = (1, 4),
            ["css/cssom"] = (2, 3),
            ["css"] = (2, 3),
            ["webaudio"] = (0, 0),
        });

        Assert.Contains("| Folder | Subtests passed | Subtests | % |\n|---|---:|---:|---:|\n| css | 2 | 3 | 66.7 |\n| css/cssom | 2 | 3 | 66.7 |\n"
            + "| html/semantics/forms | 1 | 4 | 25.0 |\n| webaudio | 0 | 0 | 0.0 |\n", table, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tests/x/baseline-testharness-all.txt", true)]
    [InlineData("tests/x/baseline-testharness.txt", false)]
    [InlineData("-", false)]
    public void Only_the_baseline_of_every_page_is_written_folder_by_folder(string baselineFile, bool all) =>
        Assert.Equal(all, Testharness.IsAllPagesBaseline(baselineFile));
}
