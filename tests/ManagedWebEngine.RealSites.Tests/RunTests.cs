using System.Net;
using System.Net.Sockets;
using ManagedWebEngine.Contracts.Tests.Net;

namespace ManagedWebEngine.RealSites.Tests;

/// <summary>
/// Whole runs against a local server, no network: both browsers where Chromium is installed, the engine alone with Chromium
/// skipped and its reason where it is not.
/// </summary>
public sealed class RunTests : IDisposable
{
    // Each site starts a fresh engine process, which under the load of the whole parallel test run can take well over 4 s to
    // its load event and first frame: the pages that load get the real run's timeout, the page that never loads one well
    // below its image's 30 s; both a short settle time.
    private static readonly RunOptions Loading = new(RunOptions.Default.SiteTimeout, TimeSpan.FromMilliseconds(200));

    private static readonly RunOptions Hanging = new(TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(200));

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mwe-real-sites-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static LocalHttpServer Pages() => new(async (request, socket) =>
    {
        var response = request.Target switch
        {
            "/first.html" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!doctype html><title>First</title><body style=\"margin:0;background:#2a6\">"
                + "<h1 style=\"font:32px sans-serif\">First page</h1><div style=\"height:1500px\"></div>"
                + "<img src=\"/missing.png\"><script>console.error('first page error'); undefinedFunction();</script></body>",
                ("Content-Type", "text/html; charset=utf-8")),
            "/steps.html" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!doctype html><title>Steps</title><body style=\"margin:0;background:#fff\">"
                + "<input id=\"name\" style=\"margin:20px;width:300px;height:30px\" oninput=\"console.error('typed ' + this.value)\">"
                + "<div style=\"height:2000px\"></div><a id=\"next\" href=\"/second.html\" style=\"display:block;height:40px\">Next</a>"
                + "<div style=\"height:600px\"></div></body>",
                ("Content-Type", "text/html; charset=utf-8")),
            "/second.html" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!doctype html><title>Second</title><body style=\"margin:0;background:#fff\"><p>Second page</p></body>",
                ("Content-Type", "text/html; charset=utf-8")),
            "/cached.html" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!doctype html><title>Cached</title><link rel=\"stylesheet\" href=\"/cached.css\"><body><p>Cached</p>"
                + "<script src=\"/cached.js\"></script></body>",
                ("Content-Type", "text/html; charset=utf-8")),
            "/cached.css" => LocalHttpServer.Response("HTTP/1.1 200 OK", "body { background: #2a6 }",
                ("Content-Type", "text/css"), ("Cache-Control", "max-age=600")),
            "/cached.js" => LocalHttpServer.Response("HTTP/1.1 200 OK", "document.title = 'Cached and run';",
                ("Content-Type", "text/javascript"), ("Cache-Control", "max-age=600")),
            "/hanging.html" => LocalHttpServer.Response("HTTP/1.1 200 OK",
                "<!doctype html><title>Hanging</title><body><p>Waiting for an image</p><img src=\"/never.png\"></body>",
                ("Content-Type", "text/html; charset=utf-8")),
            _ => null,
        };
        if (response is null && request.Target == "/never.png")
        {
            // Never answers within the test: the load event cannot come.
            await Task.Delay(TimeSpan.FromSeconds(30));
            return;
        }

        await socket.SendAsync(response ?? LocalHttpServer.Response("HTTP/1.1 404 Not Found", "missing"));
    });

    private static async Task<bool> ChromiumInstalledAsync()
    {
        var (runner, _) = await ChromiumRunner.TryStartAsync();
        if (runner is null)
        {
            return false;
        }

        await runner.DisposeAsync();
        return true;
    }

    [Fact]
    public async Task Acceptance_steps_click_type_scroll_and_follow_a_link_in_both_browsers_and_judge_the_site()
    {
        await using var server = Pages();
        var site = new AcceptanceSite("steps", server.Url("/steps.html"), 0.6,
        [
            new Step(StepKind.Click, "#name"), new Step(StepKind.Type, "abc"), new Step(StepKind.Scroll, "300"),
            new Step(StepKind.Click, "#next"), new Step(StepKind.Click, "#missing"),
        ]);

        var results = await Acceptance.RunAsync([site], _folder, Loading);

        var result = Assert.Single(results);
        var engine = result.Engine;
        Assert.Equal(PageStatus.Loaded, engine.Status);
        Assert.Null(engine.Crash);
        Assert.Null(engine.Hang);
        Assert.Equal(["load", "click #name", "type abc", "scroll 300", "click #next", "click #missing"], engine.Steps.Select(step => step.Label));
        Assert.All(engine.Steps, step => Assert.True(File.Exists(Path.Combine(_folder, step.Screenshot!))));
        Assert.All(engine.Steps.Take(5), step => Assert.Null(step.Problem));
        // The text went into the field through the input messages: its input listener saw every key.
        Assert.Contains("typed abc", engine.Steps[2].Errors);
        Assert.Contains("no element matches \"#missing\"", engine.Steps[5].Problem, StringComparison.Ordinal);
        Assert.False(result.Passed);
        var report = await File.ReadAllTextAsync(Path.Combine(_folder, "report.md"), TestContext.Current.CancellationToken);
        Assert.Contains("](steps/step-05-engine.png)", report, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(_folder, "results.json")));
        if (await ChromiumInstalledAsync())
        {
            Assert.Equal(6, result.Chromium.Steps.Count);
            Assert.Contains("typed abc", result.Chromium.Steps[2].Errors);
            Assert.All(result.Chromium.Steps.Take(5), step => Assert.Null(step.Problem));
            Assert.All(result.Similarities, similarity => Assert.NotNull(similarity));
            // After the link both show the second page, white with one line of text.
            Assert.True(result.Similarities[4] > 0.9, $"similarity after the link {result.Similarities[4]}");
            Assert.Contains(result.Reasons, reason => reason.Contains("in Chromium too: the step is out of date", StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(result.Reasons, reason => reason.StartsWith("no comparison: ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Two_small_pages_give_a_summary_with_both_browsers_screenshots()
    {
        await using var server = Pages();
        var sites = new[] { new Site("first", server.Url("/first.html")), new Site("second", server.Url("/second.html")) };

        var results = await RealSiteRun.RunAsync(sites, _folder, Loading with { LayoutMetrics = true });

        var chromium = await ChromiumInstalledAsync();
        var summary = await File.ReadAllTextAsync(Path.Combine(_folder, "summary.md"), TestContext.Current.CancellationToken);
        Assert.True(File.Exists(Path.Combine(_folder, "results.json")));
        Assert.Contains("](first/engine.png)", summary, StringComparison.Ordinal);
        Assert.Contains($"]({Path.GetFileName(_folder)}/first/engine.png)",
            await File.ReadAllTextAsync(Path.Combine(_folder, "report-section.md"), TestContext.Current.CancellationToken), StringComparison.Ordinal);

        var first = results[0].Engine;
        Assert.Equal(PageStatus.Loaded, first.Status);
        Assert.NotNull(first.LoadSeconds);
        Assert.Equal(200, first.HttpStatus);
        Assert.Contains("first page error", first.ConsoleErrors);
        Assert.Contains(first.ScriptErrors, error => error.Contains("undefinedFunction", StringComparison.Ordinal));
        Assert.Contains(first.FailedRequests, request => request.Url.EndsWith("/missing.png", StringComparison.Ordinal) && request.Reason == "HTTP 404");
        foreach (var site in sites)
        {
            Assert.True(File.Exists(Path.Combine(_folder, site.Name, "engine.png")));
            Assert.True(File.Exists(Path.Combine(_folder, site.Name, "engine-full.png")));
        }

        // The evidence of the bot-check investigation (#1389): the page as it was before the screenshots, and its script time.
        Assert.NotNull(first.Evidence);
        Assert.Equal(server.Url("/first.html"), first.Evidence.FinalUrl);
        Assert.Equal("First", first.Evidence.Title);
        Assert.StartsWith("First page", first.Evidence.Text, StringComparison.Ordinal);
        Assert.Equal(0, first.Evidence.Iframes);
        Assert.Equal(1, first.Evidence.Documents);
        Assert.NotNull(first.Evidence.ScriptMs);
        // Its scripts with their compile and run time (#1650), through the child's "scripttime" lines.
        Assert.NotEmpty(first.Evidence.Scripts);
        Assert.Contains("\n- scripts: ", summary, StringComparison.Ordinal);

        // The style and layout figures (#1477): the engine laid the page out at least once, and the summary has their section.
        Assert.NotNull(first.Evidence.Layout);
        Assert.True(first.Evidence.Layout.Layouts > 0);
        Assert.True(first.Evidence.Layout.StyleRecalcs > 0);
        Assert.Contains("### Style and layout\n", summary, StringComparison.Ordinal);
        Assert.Contains("| first | ManagedWebEngine | ", summary, StringComparison.Ordinal);

        // The first page is taller than the viewport: its full page is too.
        Assert.True(new FileInfo(Path.Combine(_folder, "first", "engine-full.png")).Length
            > new FileInfo(Path.Combine(_folder, "first", "engine.png")).Length);

        if (chromium)
        {
            var other = results[0].Chromium;
            Assert.Equal(PageStatus.Loaded, other.Status);
            Assert.Contains("first page error", other.ConsoleErrors);
            Assert.Contains(other.ScriptErrors, error => error.Contains("undefinedFunction", StringComparison.Ordinal));
            Assert.Contains(other.FailedRequests, request => request.Url.EndsWith("/missing.png", StringComparison.Ordinal) && request.Reason == "HTTP 404");
            Assert.True(File.Exists(Path.Combine(_folder, "second", "chromium.png")));
            Assert.Contains("](first/chromium.png)", summary, StringComparison.Ordinal);
            Assert.Equal("First", other.Evidence?.Title);
            Assert.NotNull(other.Evidence?.ScriptMs);
            Assert.Null(other.Evidence?.Layout);
            Assert.All(results, result => Assert.NotNull(result.Similarity));
        }
        else
        {
            Assert.Equal(PageStatus.NotRun, results[0].Chromium.Status);
            Assert.Contains("Chromium: not run (", summary, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Out_of_process_the_sandboxed_renderer_renders_the_page_with_its_evidence()
    {
        // #1463: the engine in its renderer and network processes, the renderer under the seccomp filter (and on Linux Landlock
        // and the namespaces where the system allows them), as in the hosts.
        await using var server = Pages();
        var sites = new[] { new Site("first", server.Url("/first.html")) };

        var results = await RealSiteRun.RunAsync(sites, _folder, Loading with { OutOfProcess = true });

        var first = results[0].Engine;
        Assert.Equal(PageStatus.Loaded, first.Status);
        Assert.Equal(200, first.HttpStatus);
        Assert.Contains("first page error", first.ConsoleErrors);
        Assert.Contains(first.ScriptErrors, error => error.Contains("undefinedFunction", StringComparison.Ordinal));
        Assert.Equal("First", first.Evidence?.Title);
        Assert.StartsWith("First page", first.Evidence?.Text, StringComparison.Ordinal);
        Assert.True(new FileInfo(Path.Combine(_folder, "first", "engine-full.png")).Length
            > new FileInfo(Path.Combine(_folder, "first", "engine.png")).Length);
    }

    [Fact]
    public async Task With_a_cache_folder_a_second_run_sends_fewer_requests_to_the_network()
    {
        // #1431: the engine keeps its HTTP cache on disk across runs, as the demo window does; the style sheet and the script
        // (fresh for ten minutes) come from the cache the second time, the page itself (no freshness) from the server.
        await using var server = Pages();
        var sites = new[] { new Site("cached", server.Url("/cached.html")) };
        var options = Loading with { CacheFolder = Path.Combine(_folder, "cache") };

        var first = (await RealSiteRun.RunAsync(sites, Path.Combine(_folder, "first"), options))[0].Engine;
        var second = (await RealSiteRun.RunAsync(sites, Path.Combine(_folder, "second"), options))[0].Engine;

        Assert.Equal((PageStatus.Loaded, PageStatus.Loaded), (first.Status, second.Status));
        Assert.Equal(0, first.CacheHits);
        Assert.True(first.NetworkRequests >= 3, $"first run: {first.NetworkRequests} requests to the network");
        Assert.Equal(2, second.CacheHits);
        Assert.Equal(first.NetworkRequests - 2, second.NetworkRequests);
        // The server saw the engine's style sheet request once (Chromium, where installed, sends its own).
        lock (server.Received)
        {
            Assert.Equal(1, server.Received.Count(r => r.Target == "/cached.css" && r.Header("User-Agent")?.Contains("Chrome", StringComparison.Ordinal) != true));
        }

        Assert.Contains("were served from the cache", await File.ReadAllTextAsync(Path.Combine(_folder, "second", "summary.md"),
            TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_that_never_loads_times_out_and_a_closed_port_is_not_reachable()
    {
        await using var server = Pages();
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var sites = new[] { new Site("hanging", server.Url("/hanging.html")), new Site("closed", $"http://127.0.0.1:{port}/") };

        var results = await RealSiteRun.RunAsync(sites, _folder, Hanging);

        var hanging = results[0];
        Assert.Equal(PageStatus.TimedOut, hanging.Engine.Status);
        Assert.Null(hanging.Engine.LoadSeconds);
        Assert.Equal("no load event within 10 s", hanging.Engine.Reason);
        // What was there by the timeout is still shown.
        Assert.Equal(Path.Combine("hanging", "engine.png"), hanging.Engine.Screenshot);
        var closedSite = results[1];
        Assert.Equal(PageStatus.NotReachable, closedSite.Engine.Status);
        Assert.Null(closedSite.Engine.Screenshot);
        Assert.True(Summary.NotReachable(closedSite));
        if (await ChromiumInstalledAsync())
        {
            Assert.Equal(PageStatus.TimedOut, hanging.Chromium.Status);
            Assert.NotNull(hanging.Chromium.Screenshot);
            Assert.Equal(PageStatus.NotReachable, closedSite.Chromium.Status);
        }

        var summary = await File.ReadAllTextAsync(Path.Combine(_folder, "summary.md"), TestContext.Current.CancellationToken);
        Assert.Contains("| [hanging](" + sites[0].Url + ") | timed out |", summary, StringComparison.Ordinal);
        Assert.Contains("Not reachable from either browser: 1.", summary, StringComparison.Ordinal);
    }
}
