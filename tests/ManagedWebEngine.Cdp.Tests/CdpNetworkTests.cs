using System.Text;
using System.Text.Json.Nodes;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// The Network and Fetch domains at the protocol level (#1309): Fetch.enable's patterns decide which requests pause, a paused
/// POST carries its body, Network.getRequestPostData and getResponseBody answer by the Network request id.
/// </summary>
public sealed class CdpNetworkTests : IAsyncLifetime
{
    private const string Page = """
        <!DOCTYPE html><html><head><title>Network</title></head><body><p>Network</p></body></html>
        """;

    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;
    private LocalHttpServer _http = null!;

    public async ValueTask InitializeAsync()
    {
        _http = LocalHttpServer.Respond(request => LocalHttpServer.Response("HTTP/1.1 200 OK", Page, ("Content-Type", "text/html")));
        _engine = HeadlessEngine.Start();
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        await _http.DisposeAsync();
    }

    [Fact]
    public async Task Only_requests_matching_the_fetch_patterns_pause_and_their_post_data_and_bodies_can_be_read()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);
        await client.SendAsync("Runtime.enable", sessionId: sessionId);
        await client.SendAsync("Network.enable", sessionId: sessionId);
        await client.SendAsync("Fetch.enable", new JsonObject
        {
            ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*/api/*", ["resourceType"] = "Fetch" }),
        }, sessionId);

        // The document matches no pattern: it goes out without a Fetch.requestPaused.
        var document = client.WaitForEventAsync("Network.responseReceived", sessionId);
        var navigated = await client.SendAsync("Page.navigate", new JsonObject { ["url"] = _http.Url("/page") }, sessionId);
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);
        var response = await document;
        Assert.Equal("Document", response["type"]!.GetValue<string>());
        Assert.Equal(200, response["response"]!["status"]!.GetValue<int>());
        var body = await client.SendAsync("Network.getResponseBody", new JsonObject { ["requestId"] = response["requestId"]!.DeepClone() }, sessionId);
        Assert.Equal(Page, Encoding.UTF8.GetString(Convert.FromBase64String(body["body"]!.GetValue<string>())));

        var willBeSent = client.WaitForEventAsync("Network.requestWillBeSent", sessionId);
        var paused = client.WaitForEventAsync("Fetch.requestPaused", sessionId);
        await client.SendAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = "fetch('/api/save', { method: 'POST', body: 'name=Ann' }).catch(() => {}); 1",
        }, sessionId);
        var request = await willBeSent;
        var pause = await paused;
        Assert.Equal("Fetch", pause["resourceType"]!.GetValue<string>());
        Assert.Equal(targetId, pause["frameId"]!.GetValue<string>());
        Assert.Equal(request["requestId"]!.GetValue<string>(), pause["networkId"]!.GetValue<string>());
        Assert.Equal(("POST", "name=Ann"), (pause["request"]!["method"]!.GetValue<string>(), pause["request"]!["postData"]!.GetValue<string>()));
        var postData = await client.SendAsync("Network.getRequestPostData", new JsonObject { ["requestId"] = request["requestId"]!.DeepClone() }, sessionId);
        Assert.Equal("name=Ann", postData["postData"]!.GetValue<string>());

        var failed = client.WaitForEventAsync("Network.loadingFailed", sessionId);
        await client.SendAsync("Fetch.failRequest", new JsonObject { ["requestId"] = pause["requestId"]!.DeepClone(), ["errorReason"] = "BlockedByClient" },
            sessionId);
        Assert.Equal(request["requestId"]!.GetValue<string>(), (await failed)["requestId"]!.GetValue<string>());
        lock (_http.Received)
        {
            Assert.DoesNotContain(_http.Received, received => received.Target == "/api/save");
        }
    }
}
