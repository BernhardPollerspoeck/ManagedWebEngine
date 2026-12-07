using System.Text.Json.Nodes;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// The Performance and Memory domains at the protocol level (#1330): Performance.getMetrics answers only between
/// Performance.enable and disable, with Chrome's metric names, and Memory.getDOMCounters counts the page's documents, nodes
/// and listeners.
/// </summary>
public sealed class CdpPerformanceTests : IAsyncLifetime
{
    // Top document: the document, its doctype, html, head, body, div, iframe, script and the script's text: 9 nodes. The
    // iframe's document: the document, html, head, body, p and its text: 6 nodes. Listeners: the div's, the document's and the
    // engine's own resize listener of matchMedia on the window whose document ran a script.
    private const string Page = """
        <!DOCTYPE html><html><head></head><body><div id=a></div><iframe srcdoc="<p>x</p>"></iframe><script>document.getElementById('a').addEventListener('click', () => {}); document.addEventListener('x', () => {});</script></body></html>
        """;

    private static readonly string[] MetricNames =
    [
        "Timestamp", "Documents", "Frames", "JSEventListeners", "Nodes", "LayoutCount", "RecalcStyleCount", "LayoutDuration",
        "RecalcStyleDuration", "ScriptDuration", "TaskDuration", "JSHeapUsedSize", "JSHeapTotalSize", "PaintDuration", "RasterDuration",
        "FrameCount", "CompositedFrameCount",
    ];

    // A box with a transform animation only: after its first frames the engine composites it from the last display list.
    private const string AnimatedPage = """
        <!DOCTYPE html><style>@keyframes k { from { transform: translateX(0px) } to { transform: translateX(100px) } }
        #box { width: 50px; height: 50px; background-color: blue; animation: k 60s linear infinite }</style><div id=box></div>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-cdp-performance-").FullName;
    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "page.html"), Page);
        await File.WriteAllTextAsync(Path.Combine(_folder, "animated.html"), AnimatedPage);
        _engine = HeadlessEngine.Start();
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Get_metrics_answers_between_enable_and_disable_and_the_dom_counters_count_the_page()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);
        var navigated = await client.SendAsync("Page.navigate",
            new JsonObject { ["url"] = new Uri(Path.Combine(_folder, "page.html")).AbsoluteUri }, sessionId);
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);

        // Before Performance.enable, as in Chrome: no metrics.
        Assert.Empty((await client.SendAsync("Performance.getMetrics", sessionId: sessionId))["metrics"]!.AsArray());

        await client.SendAsync("Performance.enable", new JsonObject { ["timeDomain"] = "timeTicks" }, sessionId);
        var first = Metrics(await client.SendAsync("Performance.getMetrics", sessionId: sessionId));
        var second = Metrics(await client.SendAsync("Performance.getMetrics", sessionId: sessionId));

        Assert.Equal(MetricNames, first.Keys);
        Assert.Equal((2, 2, 15, 3), (first["Documents"], first["Frames"], first["Nodes"], first["JSEventListeners"]));
        Assert.True(first["LayoutCount"] >= 1, $"LayoutCount {first["LayoutCount"]}");
        Assert.True(first["RecalcStyleCount"] >= 1, $"RecalcStyleCount {first["RecalcStyleCount"]}");
        Assert.True(first["LayoutDuration"] > 0 && first["LayoutDuration"] < 60, $"LayoutDuration {first["LayoutDuration"]} s");
        Assert.True(first["RecalcStyleDuration"] > 0 && first["RecalcStyleDuration"] < 60, $"RecalcStyleDuration {first["RecalcStyleDuration"]} s");
        Assert.True(first["ScriptDuration"] > 0 && first["ScriptDuration"] < 60, $"ScriptDuration {first["ScriptDuration"]} s");
        Assert.True(first["TaskDuration"] >= first["ScriptDuration"], $"TaskDuration {first["TaskDuration"]} s");
        Assert.True(first["JSHeapUsedSize"] > 0);
        Assert.Equal(first["JSHeapUsedSize"], first["JSHeapTotalSize"]);
        Assert.True(first["PaintDuration"] > 0 && first["PaintDuration"] < 60, $"PaintDuration {first["PaintDuration"]} s");
        Assert.True(first["RasterDuration"] > 0 && first["RasterDuration"] < 60, $"RasterDuration {first["RasterDuration"]} s");
        Assert.True(first["FrameCount"] >= 1, $"FrameCount {first["FrameCount"]}");
        Assert.True(first["CompositedFrameCount"] <= first["FrameCount"]);

        // The timestamp is in seconds and goes forward; the counters are cumulative.
        Assert.True(second["Timestamp"] >= first["Timestamp"] && second["Timestamp"] - first["Timestamp"] < 30);
        Assert.True(second["LayoutCount"] >= first["LayoutCount"]);
        Assert.True(second["FrameCount"] >= first["FrameCount"] && second["PaintDuration"] >= first["PaintDuration"]);

        var counters = await client.SendAsync("Memory.getDOMCounters", sessionId: sessionId);
        Assert.Equal((2, 15, 3), (counters["documents"]!.GetValue<int>(), counters["nodes"]!.GetValue<int>(),
            counters["jsEventListeners"]!.GetValue<int>()));

        await client.SendAsync("Performance.disable", sessionId: sessionId);
        Assert.Empty((await client.SendAsync("Performance.getMetrics", sessionId: sessionId))["metrics"]!.AsArray());
    }

    [Fact]
    public async Task Composited_frame_count_grows_while_a_transform_animation_runs()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);
        await client.SendAsync("Performance.enable", sessionId: sessionId);
        var navigated = await client.SendAsync("Page.navigate",
            new JsonObject { ["url"] = new Uri(Path.Combine(_folder, "animated.html")).AbsoluteUri }, sessionId);
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);

        // Wait for a state, not a time: the animation's frames are composited, so the count has to grow above what it was.
        var first = Metrics(await client.SendAsync("Performance.getMetrics", sessionId: sessionId));
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var latest = first;
        while (latest["CompositedFrameCount"] <= first["CompositedFrameCount"] && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, ct);
            latest = Metrics(await client.SendAsync("Performance.getMetrics", sessionId: sessionId));
        }

        Assert.True(latest["CompositedFrameCount"] > first["CompositedFrameCount"],
            $"CompositedFrameCount {first["CompositedFrameCount"]} -> {latest["CompositedFrameCount"]}, FrameCount {latest["FrameCount"]}");
        Assert.True(latest["FrameCount"] >= latest["CompositedFrameCount"]);
    }

    private static Dictionary<string, double> Metrics(JsonObject result) =>
        result["metrics"]!.AsArray().Select(metric => metric!.AsObject())
            .ToDictionary(metric => metric["name"]!.GetValue<string>(), metric => metric["value"]!.GetValue<double>());
}
