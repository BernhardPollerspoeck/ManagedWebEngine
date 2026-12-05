using System.Text.Json.Nodes;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host.Headless.Tests;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>
/// The split view and the mask list of the test browser (#1276): the web host in process with the real engine, its pages served
/// by a local HTTP server that records the User-Agent of every request (the mask list is by site, so file: pages never mask).
/// </summary>
public sealed class UserAgentMaskTests : IAsyncLifetime
{
    private const string Site = "127.0.0.1";

    // A link over the top 100 px, below it the page's navigator.userAgent.
    private const string UaPage = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><title>UA</title>
        <style>body { margin: 0; background: #fff; font: 16px sans-serif; } #link { display: block; height: 100px; background: #00f; color: #fff; }</style>
        </head><body><a id="link" href="/other.html">Other page</a><p id="ua"></p>
        <script>document.getElementById('ua').textContent = navigator.userAgent;</script></body></html>
        """;

    private WebHostServer _server = null!;
    private LocalHttpServer _http = null!;

    public async ValueTask InitializeAsync()
    {
        _server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        // /broken.html answers only the own identity: with the Firefox identity the server closes the connection unanswered.
        _http = new LocalHttpServer(async (request, socket) =>
        {
            if (request.Target == "/broken.html" && IsFirefox(request))
            {
                return;
            }

            await socket.SendAsync(LocalHttpServer.Response("HTTP/1.1 200 OK",
                request.Target.StartsWith("/ua.html", StringComparison.Ordinal) ? UaPage : "<!DOCTYPE html><title>Other</title><p>Other</p>",
                ("Content-Type", "text/html; charset=utf-8"), ("Cache-Control", "no-store")));
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _http.DisposeAsync();
    }

    [Fact]
    public async Task The_split_view_loads_a_test_page_masked_that_takes_input_and_is_closed_with_the_split_view_and_the_tab()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(_http.Url("/ua.html"));

        // Before the split view nothing carries the Firefox identity.
        Assert.All(Requests(), request => Assert.DoesNotContain("Firefox", request.Header("User-Agent"), StringComparison.Ordinal));
        Assert.Empty(_server.MaskSites);

        var start = client.Count;
        await client.SendAsync(SplitOpen(300, 300));
        var testFrame = await WaitForTestFrameAsync(client, start);
        await WaitForRequestAsync(r => r.Target == "/ua.html" && IsFirefox(r), "the test load with the Firefox identity");
        Assert.Equal(1, _server.TestPageCount);
        Assert.Equal(300, PngReader.Read(testFrame.Png!).Width);
        // The test page reports no mask and changes no list.
        Assert.DoesNotContain(Messages(client, start), m => m.Type is "mask-active" or "navigation");
        Assert.Empty(_server.MaskSites);

        // A click on the test side follows its link in the test page, masked, and leaves the tab's own page as it is.
        start = client.Count;
        await client.SendAsync(Pointer("down", 50, 50, "test"));
        await client.SendAsync(Pointer("up", 50, 50, "test"));
        await WaitForRequestAsync(r => r.Target == "/other.html" && IsFirefox(r), "the test page's link with the Firefox identity");
        Assert.DoesNotContain(Messages(client, start), m => m.Type == "navigation");

        await client.SendAsync("split-close");
        await WaitUntilAsync(() => _server.TestPageCount == 0, "the test page closed with the split view");

        // A tab closed with its split view open closes the test page too.
        start = client.Count;
        await client.SendAsync(SplitOpen(300, 300));
        await WaitForTestFrameAsync(client, start);
        Assert.Equal(1, _server.TestPageCount);
        await client.CloseAsync();
        await WaitUntilAsync(() => _server.PageCount == 0 && _server.TestPageCount == 0, "both pages closed with the tab");
    }

    [Fact]
    public async Task A_failed_test_load_is_reported_on_the_test_side_and_not_as_a_failure_of_the_tab()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(_http.Url("/broken.html"));
        var start = client.Count;

        await client.SendAsync(SplitOpen(300, 300));

        var failed = await client.WaitAsync(m => m.Type == "failed", start, "the failed test load");
        Assert.Equal("test", failed.Message["side"]?.GetValue<string>());
        Assert.Equal(_http.Url("/broken.html"), failed.Message["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task Continue_as_firefox_masks_the_site_for_every_tab_and_ending_the_mask_reloads_with_the_own_identity()
    {
        await using var first = await WebHostClient.ConnectAsync(_server.Port);
        await using var second = await WebHostClient.ConnectAsync(_server.Port);
        await first.NavigateAsync(_http.Url("/ua.html"));
        await second.NavigateAsync(_http.Url("/ua.html?second"));

        // "Rechts funktioniert": the warning page in the tab, then "Continue as Firefox" by keyboard (Tab, Enter).
        var start = first.Count;
        await first.SendAsync("mask-warning");
        await first.WaitAsync(m => m.Type == "load" && m.Message["state"]!.GetValue<string>() == "complete", start, "the warning page loaded");
        await first.SendAsync(Key("down", "Tab"));
        await first.SendAsync(Key("up", "Tab"));
        await first.SendAsync(Key("down", "Enter"));

        var active = await first.WaitAsync(m => m.Type == "mask-active", start, "mask-active");
        Assert.Equal(Site, active.Message["site"]!.GetValue<string>());
        Assert.Contains("Firefox/", active.Message["userAgent"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal([new UserAgentMaskSite(Site)], _server.MaskSites);
        await WaitForRequestAsync(r => r.Target == "/ua.html" && IsFirefox(r), "the warning page's URL loaded masked");

        // The other tab on the same site is masked too, and a new tab gets the list at creation.
        await second.WaitAsync(m => m.Type == "mask-active", what: "mask-active in the other tab");
        await second.AwaitLoadAsync(() => second.SendAsync("reload"));
        await WaitForRequestAsync(r => r.Target == "/ua.html?second" && IsFirefox(r), "the other tab's reload masked");
        await using (var third = await WebHostClient.ConnectAsync(_server.Port))
        {
            await third.NavigateAsync(_http.Url("/ua.html?third"));
            await WaitForRequestAsync(r => r.Target == "/ua.html?third" && IsFirefox(r), "a new tab's load masked");
            await third.WaitAsync(m => m.Type == "mask-active", what: "mask-active in a new tab");
        }

        // Another site ends the mask of that tab (the indicator goes); the site stays on the list.
        start = second.Count;
        await second.NavigateAsync(new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "probe.html")).AbsoluteUri);
        var ended = await second.WaitAsync(m => m.Type == "mask-ended", start, "mask-ended after another site");
        Assert.Equal(Site, ended.Message["site"]!.GetValue<string>());
        Assert.Equal([new UserAgentMaskSite(Site)], _server.MaskSites);

        // "Maskierung beenden": off the list, and the page loads again with the own identity.
        start = first.Count;
        var before = Requests().Count;
        await first.AwaitLoadAsync(() => first.SendAsync(new JsonObject { ["type"] = "unmask", ["site"] = Site }));
        await first.WaitAsync(m => m.Type == "mask-ended", start, "mask-ended after ending the mask");
        Assert.Empty(_server.MaskSites);
        var reloaded = Requests().Skip(before).Single(r => r.Target == "/ua.html");
        Assert.DoesNotContain("Firefox", reloaded.Header("User-Agent"), StringComparison.Ordinal);
    }

    private List<ReceivedRequest> Requests()
    {
        lock (_http.Received)
        {
            return [.. _http.Received];
        }
    }

    private static bool IsFirefox(ReceivedRequest request) => request.Header("User-Agent")?.Contains("Firefox/", StringComparison.Ordinal) == true;

    private Task WaitForRequestAsync(Func<ReceivedRequest, bool> match, string what) => WaitUntilAsync(() => Requests().Any(match), what);

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"No {what} within 30 s.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }

    private static List<Received> Messages(WebHostClient client, int from) =>
        [.. Enumerable.Range(from, client.Count - from).Select(client.At)];

    private static Task<Received> WaitForTestFrameAsync(WebHostClient client, int from) =>
        client.WaitAsync(m => m.Type == "frame" && m.Message["side"]?.GetValue<string>() == "test", from, "a frame of the test page");

    private static JsonObject SplitOpen(int width, int height) =>
        new() { ["type"] = "split-open", ["width"] = width, ["height"] = height, ["dpr"] = 1, ["zoom"] = 1 };

    private static JsonObject Pointer(string action, double x, double y, string side) => new()
    {
        ["type"] = "pointer", ["side"] = side, ["action"] = action, ["x"] = x, ["y"] = y, ["button"] = 0,
        ["buttons"] = action == "down" ? 1 : 0, ["modifiers"] = 0,
    };

    private static JsonObject Key(string action, string key) =>
        new() { ["type"] = "key", ["action"] = action, ["key"] = key, ["code"] = key, ["modifiers"] = 0, ["repeat"] = false };
}
