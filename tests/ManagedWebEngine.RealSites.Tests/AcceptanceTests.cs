namespace ManagedWebEngine.RealSites.Tests;

/// <summary>The acceptance list, the target script's answer and the verdict's rules of the acceptance check (#1490).</summary>
public sealed class AcceptanceTests
{
    private static readonly AcceptanceSite Site = new("example", "https://example.org/", 0.6,
        [new Step(StepKind.Scroll, "800"), new Step(StepKind.Click, "a.more")]);

    [Fact]
    public void Acceptance_list_reads_sites_thresholds_and_indented_steps()
    {
        var sites = SiteList.ParseAcceptance("""
            # comment
            wikipedia https://de.wikipedia.org/wiki/Wien min-similarity=0.75
              scroll -1200
              # an indented comment
              click #searchInput
              type Donau Ufer
              key Enter
              navigate https://de.wikipedia.org/
              wait 1.5

            github https://github.com/login
            """);

        Assert.Equal(2, sites.Count);
        Assert.Equal(0.75, sites[0].MinSimilarity);
        Assert.Equal(
            [new Step(StepKind.Scroll, "-1200"), new Step(StepKind.Click, "#searchInput"), new Step(StepKind.Type, "Donau Ufer"),
                new Step(StepKind.Key, "Enter"), new Step(StepKind.Navigate, "https://de.wikipedia.org/"), new Step(StepKind.Wait, "1.5")],
            sites[0].Steps);
        Assert.Equal("github", sites[1].Name);
        Assert.Equal(SiteList.DefaultMinSimilarity, sites[1].MinSimilarity);
        Assert.Empty(sites[1].Steps);
        Assert.Equal("type Donau Ufer", sites[0].Steps[2].ToString());
    }

    [Theory]
    [InlineData("  scroll 100", "a step before the first site")]
    [InlineData("a https://a.org/\n  jump 3", "unknown step")]
    [InlineData("a https://a.org/\n  Scroll 3", "unknown step")]
    [InlineData("a https://a.org/\n  scroll many", "a number of px")]
    [InlineData("a https://a.org/\n  scroll 0", "a number of px")]
    [InlineData("a https://a.org/\n  click", "a CSS selector")]
    [InlineData("a https://a.org/\n  navigate ftp://a.org/", "an http or https URL")]
    [InlineData("a https://a.org/\n  wait -1", "a number of seconds")]
    [InlineData("a https://a.org/ min-similarity=1.5", "min-similarity")]
    [InlineData("a https://a.org/ threshold=0.5", "min-similarity")]
    [InlineData("a https://a.org/\na https://b.org/", "used twice")]
    [InlineData("A https://a.org/", "lower-case")]
    public void Acceptance_list_rejects_malformed_lines(string text, string message)
    {
        var exception = Assert.Throws<FormatException>(() => SiteList.ParseAcceptance(text));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_repository_acceptance_list_parses_and_holds_the_real_sites_and_the_sign_in_pages()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "tests", "acceptance-sites.txt")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var sites = SiteList.LoadAcceptance(Path.Combine(root, "tests", "acceptance-sites.txt"));
        var names = sites.Select(site => site.Name).ToHashSet();
        Assert.Superset(SiteList.Load(Path.Combine(root, "tests", "real-sites.txt")).Select(site => site.Name).ToHashSet(), names);
        Assert.Superset(new HashSet<string> { "google-signin", "microsoft-signin", "github-signin" }, names);
    }

    [Theory]
    [InlineData("{\"found\":true,\"visible\":true,\"x\":10.5,\"y\":20,\"hit\":true}", true, true, 10.5, 20.0, true)]
    [InlineData("\"{\\\"found\\\":true,\\\"visible\\\":true,\\\"x\\\":1,\\\"y\\\":900,\\\"hit\\\":null}\"", true, true, 1.0, 900.0, null)]
    [InlineData("{\"found\":true,\"visible\":false}", true, false, 0.0, 0.0, null)]
    [InlineData("{\"found\":false,\"error\":\"SyntaxError\"}", false, false, 0.0, 0.0, null)]
    [InlineData("not json", false, false, 0.0, 0.0, null)]
    public void Target_answer_parses_in_both_browsers_forms(string json, bool found, bool visible, double x, double y, bool? hit)
    {
        Assert.Equal((found, visible, x, y, hit), Acceptance.ParseTarget(json));
    }

    [Fact]
    public void Target_problem_names_missing_invisible_outside_and_covered_targets()
    {
        Assert.Contains("no element matches", Acceptance.TargetProblem("a", (false, false, 0, 0, null)), StringComparison.Ordinal);
        Assert.Contains("is visible", Acceptance.TargetProblem("a", (true, false, 0, 0, null)), StringComparison.Ordinal);
        Assert.Contains("outside the viewport", Acceptance.TargetProblem("a", (true, true, 5, 2000, null)), StringComparison.Ordinal);
        Assert.Contains("covered", Acceptance.TargetProblem("a", (true, true, 5, 5, false)), StringComparison.Ordinal);
        Assert.Null(Acceptance.TargetProblem("a", (true, true, 5, 5, true)));
        Assert.True(Acceptance.OutsideViewport((true, true, 5, RunOptions.Height + 10, null)));
        Assert.False(Acceptance.OutsideViewport((true, true, 5, 5, true)));
    }

    private static StepOutcome State(string label, string? problem = null, bool screenshot = true) =>
        new(label, screenshot ? label + ".png" : null, problem, [], 0, 0);

    private static AcceptanceBrowser Browser(params StepOutcome[] steps) => new(PageStatus.Loaded, null, null, null, steps);

    [Fact]
    public void Verdict_passes_when_every_state_is_similar_enough_and_every_step_was_done()
    {
        var engine = Browser(State("load"), State("scroll 800"), State("click a.more"));
        Assert.Empty(Acceptance.Judge(Site, engine, engine, [0.9, 0.6, 0.7]));
    }

    [Fact]
    public void Verdict_fails_on_low_similarity_missing_screenshots_and_unreachable_targets()
    {
        var engine = Browser(State("load"), State("scroll 800", screenshot: false), State("click a.more", "no element matches \"a.more\""));
        var chromium = Browser(State("load"), State("scroll 800"), State("click a.more", "no element matches \"a.more\""));

        var reasons = Acceptance.Judge(Site, engine, chromium, [0.59, null, 0.9]);

        Assert.Equal(3, reasons.Count);
        Assert.Contains(reasons, reason => reason.StartsWith("load: similarity ~59 % below 60 %", StringComparison.Ordinal));
        Assert.Contains("step 1: no screenshot of ManagedWebEngine", reasons);
        Assert.Contains(reasons, reason => reason.StartsWith("step 2 (click a.more): no element matches", StringComparison.Ordinal)
            && reason.EndsWith("the step is out of date)", StringComparison.Ordinal));
    }

    [Fact]
    public void Verdict_fails_on_crash_hang_load_failure_and_without_chromium()
    {
        var crashed = new AcceptanceBrowser(PageStatus.Loaded, null, "page crashed (Exited): gone", null, [State("load")]);
        Assert.Contains("crash: page crashed (Exited): gone", Acceptance.Judge(Site, crashed, Browser(State("load")), [0.9]));

        var hung = new AcceptanceBrowser(PageStatus.Loaded, null, null, "the engine did not answer within 15 s", [State("load")]);
        Assert.Equal(["hang: the engine did not answer within 15 s"],
            Acceptance.Judge(Site, hung, Browser(State("load"), State("scroll 800"), State("click a.more")), [0.9, null, null]));

        var timedOut = new AcceptanceBrowser(PageStatus.TimedOut, "no load event within 30 s", null, null, [State("load")]);
        Assert.Contains("load: timed out (no load event within 30 s)", Acceptance.Judge(Site, timedOut, Browser(State("load")), [0.9]));
        Assert.Empty(Acceptance.Judge(Site with { Steps = [] }, timedOut, timedOut, [0.9]));

        var reasons = Acceptance.Judge(Site, Browser(State("load")), AcceptanceBrowser.NotRun("Chromium not available: missing"), []);
        Assert.Equal(["no comparison: Chromium not available: missing"], reasons);
    }

    [Fact]
    public void A_site_that_did_not_load_in_both_browsers_because_of_the_network_is_not_measurable_not_failed()
    {
        var timedOut = new AcceptanceBrowser(PageStatus.TimedOut, "no load event within 30 s", null, null, [State("load")]);
        var unreachable = new AcceptanceBrowser(PageStatus.NotReachable, "no connection", null, null, [State("load")]);
        var site = Site with { Steps = [] };

        // Both timed out, even though their half-loaded screenshots differ: no verdict, and not a failure.
        var both = new AcceptanceResult(site, timedOut, timedOut, [0.1], ["load: similarity ~10 % below 60 %"]);
        Assert.True(both.NotMeasurable);
        Assert.False(both.Passed);
        Assert.False(both.Failed);
        Assert.Equal("not measurable", both.Verdict);
        Assert.Contains("in the engine (timed out", both.NotMeasurableReason, StringComparison.Ordinal);
        Assert.True(new AcceptanceResult(site, unreachable, timedOut, [], []).NotMeasurable);

        // Only the engine timing out is the engine's failure; a crash or hang is never put down to the network.
        var engineOnly = new AcceptanceResult(site, timedOut, Browser(State("load")), [0.9], Acceptance.Judge(site, timedOut, Browser(State("load")), [0.9]));
        Assert.True(engineOnly.Failed);
        var crashed = timedOut with { Crash = "page crashed" };
        Assert.False(new AcceptanceResult(site, crashed, timedOut, [], ["crash: page crashed"]).NotMeasurable);

        var failed = new AcceptanceResult(Site, Browser(State("load")), Browser(State("load")), [0.1], ["load: similarity ~10 % below 60 %"]);
        var passed = new AcceptanceResult(Site with { Name = "ok" }, Browser(State("load")), Browser(State("load")), [1.0], []);
        Assert.Equal("passed\t1 of 2 sites passed, 1 not measurable because of the network (example)\n",
            Acceptance.Verdict([passed, new AcceptanceResult(Site, timedOut, timedOut, [], [])]));
        Assert.Equal("failed\t1 of 3 sites failed (example), 1 passed, 1 not measurable because of the network (ok)\n",
            Acceptance.Verdict([failed, new AcceptanceResult(Site with { Name = "ok" }, timedOut, timedOut, [], []), passed]));
        Assert.StartsWith("not measurable\tno site could be measured", Acceptance.Verdict([both]), StringComparison.Ordinal);

        var report = Acceptance.Report([both, passed], "140.0", null, RunOptions.Default, "2026-12-28", TimeSpan.FromMinutes(1));
        Assert.Contains("2 sites: **1 passed**, **0 failed**, **1 not measurable**", report, StringComparison.Ordinal);
        Assert.Contains("| [example](#example) | **not measurable** |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Report_has_the_table_the_rules_and_both_screenshots_of_every_state()
    {
        var engine = Browser(State("example/step-00-engine"), State("example/step-01-engine"), State("example/step-02-engine", "covered"));
        var chromium = Browser(State("example/step-00-chromium"), State("example/step-01-chromium"), State("example/step-02-chromium"));
        var failed = new AcceptanceResult(Site, engine, chromium, [0.9, 0.8, 0.7], ["step 2 (click a.more): covered"]);
        var passed = new AcceptanceResult(Site with { Name = "other", Steps = [] }, Browser(State("load")), Browser(State("load")), [1.0], []);

        var report = Acceptance.Report([failed, passed], "140.0", null, RunOptions.Default, "2026-12-21", TimeSpan.FromMinutes(2));

        Assert.Contains("2 sites: **1 passed**, **1 failed**", report, StringComparison.Ordinal);
        Assert.Contains("| [example](#example) | **failed** | 2 | ~70 % (60 %) |", report, StringComparison.Ordinal);
        Assert.Contains("| [other](#other) | passed | 0 |", report, StringComparison.Ordinal);
        Assert.Contains("A site **passes** when", report, StringComparison.Ordinal);
        Assert.Contains("![example in ManagedWebEngine](example/step-02-engine.png)", report, StringComparison.Ordinal);
        Assert.Contains("![example in Chromium](example/step-02-chromium.png)", report, StringComparison.Ordinal);
        Assert.Contains("| 2 | `click a.more` |", report, StringComparison.Ordinal);
    }
}
