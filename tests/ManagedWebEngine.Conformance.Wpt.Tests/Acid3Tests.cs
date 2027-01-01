using System.Text.Json;
using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class Acid3Tests
{
    private const string Log = "Test 07 failed: wrong nodeType\nTest 12 passed, but took 40ms (less than 30fps)\n"
        + "Test 69 failed: timeout -- could be a networking issue\nTotal elapsed time: 1.20s";

    [Fact]
    public void The_failed_subtests_are_read_from_the_log_with_their_message()
    {
        var failures = Acid3.Failures(Log);

        Assert.Equal([7, 69], failures.Keys);
        Assert.Equal("wrong nodeType", failures[7]);
        Assert.Equal("timeout -- could be a networking issue", failures[69]);
    }

    [Fact]
    public void A_subtest_is_passed_failed_or_not_run_when_the_time_limit_ended_the_run_before_it()
    {
        var results = Acid3.Results(new Acid3State(Index: 70, Total: 100, Score: 68, Log), 100);

        Assert.Equal(100, results.Count);
        Assert.Equal(new Acid3Subtest("pass", ""), results["test 00"]);
        Assert.Equal(new Acid3Subtest("pass", ""), results["test 12"]);
        Assert.Equal(new Acid3Subtest("fail", "wrong nodeType"), results["test 07"]);
        Assert.Equal(new Acid3Subtest("fail", "timeout -- could be a networking issue"), results["test 69"]);
        Assert.Equal(new Acid3Subtest("not run", ""), results["test 70"]);
        Assert.Equal(new Acid3Subtest("not run", ""), results["test 99"]);
    }

    [Fact]
    public void Without_a_state_no_subtest_ran()
    {
        Assert.All(Acid3.Results(null, 100).Values, subtest => Assert.Equal("not run", subtest.Result));
    }

    [Fact]
    public void The_line_names_the_score_and_the_subtests_not_reached()
    {
        Assert.Equal("Acid3: 98 of 100.", Acid3.Line(new Acid3State(100, 100, 98, Log), null));
        Assert.Equal("Acid3: 68 of 100 (30 subtests not reached: the time limit of 90 s passed).", Acid3.Line(new Acid3State(70, 100, 68, Log), null));
        Assert.Equal("Acid3: 68 of 100 (30 subtests not reached: Engine fault: boom).", Acid3.Line(new Acid3State(70, 100, 68, Log), "Engine fault: boom"));
        Assert.Equal("Acid3: did not run (Engine fault: boom).", Acid3.Line(null, "Engine fault: boom"));
    }

    [Fact]
    public void The_page_state_is_the_json_string_the_state_script_returns()
    {
        var json = JsonSerializer.Serialize(JsonSerializer.Serialize(new { index = 100, total = 100, score = 97, log = "Test 01 failed: x" }));

        Assert.Equal(new Acid3State(100, 100, 97, "Test 01 failed: x"), Acid3.ParseState(json));
        Assert.Null(Acid3.ParseState("null"));
        Assert.Null(Acid3.ParseState(null));
    }
}
