namespace ManagedWebEngine.RealSites.Tests;

public class SummaryTests
{
    private static readonly Site Wikipedia = new("wikipedia", "https://de.wikipedia.org/wiki/Wien");
    private static readonly Site Orf = new("orf", "https://orf.at/");

    private static BrowserResult Loaded(string browser, double seconds, int consoleErrors, int failedRequests) => new(
        PageStatus.Loaded, null, seconds, 200,
        [.. Enumerable.Range(1, consoleErrors).Select(i => $"{browser} error {i} | with a pipe")],
        ["Uncaught TypeError: x is undefined"],
        [.. Enumerable.Range(1, failedRequests).Select(i => new FailedRequest($"https://cdn.example/{i}.js", "HTTP 404"))],
        [new FailedRequest("https://fonts.example/a.woff2", "net::ERR_FAILED")],
        $"wikipedia/{browser}.png", $"wikipedia/{browser}-full.png");

    private static string Build(IReadOnlyList<SiteResult> results, string? chromiumError = null, string prefix = "") =>
        Summary.Build(results, chromiumError is null ? "140.0" : null, chromiumError, RunOptions.Default, "2026-12-05",
            TimeSpan.FromMinutes(3), prefix);

    [Fact]
    public void The_table_has_a_row_per_site_with_status_load_time_errors_failed_requests_and_similarity()
    {
        var summary = Build([new SiteResult(Wikipedia, Loaded("engine", 4.25, 5, 2), Loaded("chromium", 1.04, 0, 1), 0.8749)]);

        Assert.StartsWith("## Real sites\n\n1 sites. ManagedWebEngine loaded **1**. Chromium 140.0 loaded **1**. \n\n", summary, StringComparison.Ordinal);
        Assert.Contains("| Site | ManagedWebEngine | s | Errors | Failed requests | Chromium | s | Errors | Failed requests | Similarity |\n", summary, StringComparison.Ordinal);
        Assert.Contains("| [wikipedia](https://de.wikipedia.org/wiki/Wien) | loaded | 4.3 | 6 | 2 | loaded | 1.0 | 1 | 1 | ~87 % |\n", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void With_layout_metrics_the_summary_has_the_style_and_layout_figures_per_site()
    {
        var figures = new LayoutFigures(12, 340.4, 9, 1234.56, 2, 6120.2, 6000.1, 45_000, "Insertion 17, Initial 1")
        {
            LongestTasks =
            [
                new LongTaskSplit(6000.1, 120.4, 2400.6, 3300, 44_000, 2, "Insertion, StyleSheets")
                {
                    BoxTreeMs = 30, TextMs = 900, ParseMs = 40, PaintMs = 20, RasterMs = 60, ImageDecodeMs = 10, WaitMs = 0, OtherMs = 50,
                },
                new LongTaskSplit(80, 75, 0, 0, 0, 0, "") { OtherMs = 5 },
            ],
        };
        var engine = Loaded("engine", 4, 0, 0) with
        {
            Evidence = new PageEvidence(null, null, null, null, 1, 10, 20, 3, 6200, []) { Layout = figures },
        };
        var results = new[]
        {
            new SiteResult(Wikipedia, engine, Loaded("chromium", 1, 0, 0), 0.5, EngineMasked: Loaded("engine", 4, 0, 0)),
        };

        var summary = Summary.Build(results, "140.0", null, RunOptions.Default with { LayoutMetrics = true }, "2026-12-22", TimeSpan.FromMinutes(1));

        Assert.Contains("### Style and layout\n\n| Site | Run | Style recalcs | Style ms | Layouts | Layout ms | Long tasks StyleLayout | their ms | longest ms | Restyled elements | Full style recalcs |\n",
            summary, StringComparison.Ordinal);
        Assert.Contains("| wikipedia | ManagedWebEngine | 12 | 340 | 9 | 1235 | 2 | 6120 | 6000 | 45000 | Insertion 17, Initial 1 |\n", summary, StringComparison.Ordinal);
        Assert.Contains("| wikipedia | Firefox mask | - | - | - | - | - | - | - | - | - |\n", summary, StringComparison.Ordinal);
        Assert.Contains("#### Longest tasks\n\n| Site | Run | Task ms | Script ms | Style ms | Layout ms | Box tree ms | Text ms | Parse ms | Paint ms | Raster ms | "
            + "Image decode ms | Wait ms | Rest ms | Assigned | Restyled | Full recalcs |\n"
            + "|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---|\n"
            + "| wikipedia | ManagedWebEngine | 6000 | 120 | 2401 | 3300 | 30 | 900 | 40 | 20 | 60 | 10 | 0 | 50 | 99% | 44000 | 2 (Insertion, StyleSheets) |\n"
            + "| wikipedia | ManagedWebEngine | 80 | 75 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 0 | 5 | 94% | 0 | - |\n", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("### Style and layout", Build(results), StringComparison.Ordinal);
    }

    [Fact]
    public void Each_site_shows_both_first_screens_side_by_side_and_its_first_errors()
    {
        var summary = Build([new SiteResult(Wikipedia, Loaded("engine", 4, 5, 4), Loaded("chromium", 1, 0, 0), 0.5)]);

        Assert.Contains("### wikipedia\n\nhttps://de.wikipedia.org/wiki/Wien\n\n| ManagedWebEngine | Chromium |\n|---|---|\n"
            + "| ![wikipedia in ManagedWebEngine](wikipedia/engine.png) | ![wikipedia in Chromium](wikipedia/chromium.png) |\n"
            + "| [full page](wikipedia/engine-full.png) | [full page](wikipedia/chromium-full.png) |\n", summary, StringComparison.Ordinal);
        Assert.Contains("**ManagedWebEngine**: loaded, 5 console errors, 1 uncaught script errors, 4 failed requests, 1 web fonts failed.\n"
            + "- script: `Uncaught TypeError: x is undefined`\n"
            + "- console: `engine error 1 \\| with a pipe`\n- console: `engine error 2 \\| with a pipe`\n- console: `engine error 3 \\| with a pipe`\n"
            + "- request: HTTP 404 `https://cdn.example/1.js`\n- request: HTTP 404 `https://cdn.example/2.js`\n- request: HTTP 404 `https://cdn.example/3.js`\n"
            + "- font: net::ERR_FAILED `https://fonts.example/a.woff2`\n", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("engine error 4", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void An_uncaught_error_shows_its_message_and_the_first_frames_of_its_stack()
    {
        var engine = Loaded("engine", 4, 0, 0) with
        {
            ScriptErrors = ["Uncaught TypeError: no\n    at f (https://a.example/a.js:1:2)\n    at g (https://a.example/a.js:3:4)\n"
                + "    at h (https://a.example/a.js:5:6)\n    at https://a.example/:7:8"],
        };
        var summary = Build([new SiteResult(Wikipedia, engine, Loaded("chromium", 1, 0, 0), 0.5)]);

        Assert.Contains("- script: `Uncaught TypeError: no`\n  - `at f (https://a.example/a.js:1:2)`\n  - `at g (https://a.example/a.js:3:4)`\n"
            + "  - `at h (https://a.example/a.js:5:6)`\n", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("https://a.example/:7:8", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_run_with_the_firefox_mask_shows_it_as_a_third_column_with_the_evidence_of_each_page()
    {
        var evidence = new PageEvidence("https://de.wikipedia.org/wiki/Wien", "Wien", "Wien ist die Hauptstadt", 2, 3, 812.4, 1500, 4, 420,
            ["180.0 ms Script https://de.wikipedia.org/a.js"]);
        var masked = Loaded("engine-firefox", 3, 1, 0) with { Evidence = evidence };
        var summary = Build([new SiteResult(Wikipedia, Loaded("engine", 4, 0, 0), Loaded("chromium", 1, 0, 0), 0.5, masked)]);

        Assert.Contains("| Site | ManagedWebEngine | s | Errors | Failed requests | Firefox mask | s | Errors | Failed requests | Chromium | s | Errors | Failed requests | Similarity |\n", summary, StringComparison.Ordinal);
        Assert.Contains("| [wikipedia](https://de.wikipedia.org/wiki/Wien) | loaded | 4.0 | 1 | 0 | loaded | 3.0 | 2 | 0 | loaded | 1.0 | 1 | 0 | ~50 % |\n", summary, StringComparison.Ordinal);
        Assert.Contains("| ![wikipedia in ManagedWebEngine](wikipedia/engine.png) | ![wikipedia in ManagedWebEngine with the Firefox mask](wikipedia/engine-firefox.png) | ![wikipedia in Chromium](wikipedia/chromium.png) |\n", summary, StringComparison.Ordinal);
        Assert.Contains("**ManagedWebEngine (Firefox mask)**: loaded, 1 console errors", summary, StringComparison.Ordinal);
        Assert.Contains("- page: https://de.wikipedia.org/wiki/Wien, title \"Wien\", 2 iframes, 3 documents committed\n"
            + "- script 812 ms, tasks 1500 ms, long tasks 4 (420 ms), longest: 180.0 ms Script https://de.wikipedia.org/a.js\n"
            + "- text: `Wien ist die Hauptstadt`\n", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_evidence_is_read_from_the_json_the_script_gives_also_when_it_comes_as_a_json_string()
    {
        const string json = "{\"url\":\"https://a.example/\",\"title\":\"A\",\"text\":\"Hello\",\"iframes\":1}";

        Assert.Equal(("https://a.example/", "A", "Hello", 1), PageEvidence.ParsePage(json));
        Assert.Equal(("https://a.example/", "A", "Hello", 1), PageEvidence.ParsePage(System.Text.Json.JsonSerializer.Serialize(json)));
        Assert.Equal((null, null, null, null), PageEvidence.ParsePage("not json"));
    }

    [Fact]
    public void The_report_section_links_the_screenshots_from_one_folder_up()
    {
        var summary = Build([new SiteResult(Wikipedia, Loaded("engine", 4, 0, 0), Loaded("chromium", 1, 0, 0), 0.5)], prefix: "real-sites");

        Assert.Contains("![wikipedia in ManagedWebEngine](real-sites/wikipedia/engine.png)", summary, StringComparison.Ordinal);
        Assert.Contains("[full page](real-sites/wikipedia/chromium-full.png)", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_site_neither_browser_reaches_is_marked_not_reachable()
    {
        var unreachable = new BrowserResult(PageStatus.NotReachable, "NameResolution: orf.at", null, null, [], [], [], [], null, null);
        var summary = Build([new SiteResult(Orf, unreachable, unreachable with { Reason = "net::ERR_NAME_NOT_RESOLVED" }, null)]);

        Assert.Contains("1 sites. ManagedWebEngine loaded **0**. Chromium 140.0 loaded **0**. Not reachable from either browser: 1.\n\n", summary, StringComparison.Ordinal);
        Assert.Contains("| [orf](https://orf.at/) | not reachable | | | | not reachable | | | | - |\n", summary, StringComparison.Ordinal);
        Assert.Contains("### orf\n\nhttps://orf.at/\n\nNot reachable: NameResolution: orf.at\n", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Chromium_its_column_says_not_run_and_the_header_gives_the_reason()
    {
        var timedOut = Loaded("engine", 0, 1, 0) with { Status = PageStatus.TimedOut, LoadSeconds = null, Reason = "no load event within 30 s" };
        var summary = Build([new SiteResult(Wikipedia, timedOut, BrowserResult.NotRun("Chromium not available: missing"), null)],
            chromiumError: "Executable doesn't exist");

        Assert.Contains("ManagedWebEngine loaded **0**. Chromium: not run (Executable doesn't exist). \n\n", summary, StringComparison.Ordinal);
        Assert.Contains("| timed out | - | 2 | 0 | not run | | | | - |\n", summary, StringComparison.Ordinal);
        Assert.Contains("**ManagedWebEngine**: timed out (no load event within 30 s), ", summary, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_that_loaded_with_an_http_error_shows_its_status()
    {
        Assert.Equal("loaded (HTTP 403)", Summary.Status(Loaded("engine", 1, 0, 0) with { HttpStatus = 403 }));
        Assert.Equal("~100 %", Summary.Percent(0.999));
        Assert.Equal("-", Summary.Percent(null));
    }
}
