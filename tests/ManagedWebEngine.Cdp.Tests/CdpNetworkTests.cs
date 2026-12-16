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

    [Fact]
    public async Task A_password_the_person_typed_appears_in_no_network_or_fetch_event()
    {
        // #1392: a login page; its form and a script's request carry the password the person typed.
        const string login = """
            <!DOCTYPE html><html><head><title>Login</title><style>body{margin:0}input,button{position:absolute;left:0;margin:0;
            box-sizing:border-box;width:150px;height:20px}</style></head><body><form action="/api/session" method="post">
            <input name="user" style="top:0"><input name="pass" type="password" style="top:30px"><button style="top:60px">Go</button>
            </form></body></html>
            """;
        await using var http = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", login, ("Content-Type", "text/html")));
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
            ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*/api/*" }),
        }, sessionId);
        var navigated = await client.SendAsync("Page.navigate", new JsonObject { ["url"] = http.Url("/login") }, sessionId);
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);

        async Task Click(int y)
        {
            foreach (var type in new[] { "mousePressed", "mouseReleased" })
            {
                await client.SendAsync("Input.dispatchMouseEvent", new JsonObject
                {
                    ["type"] = type, ["x"] = 10, ["y"] = y, ["button"] = "left", ["clickCount"] = 1,
                }, sessionId);
            }
        }

        await Click(10);
        await client.SendAsync("Input.insertText", new JsonObject { ["text"] = "ann" }, sessionId);
        await Click(40);
        await client.SendAsync("Input.insertText", new JsonObject { ["text"] = "Pw-Secret-9" }, sessionId);

        // A script's request with the password in its body pauses without it.
        var paused = client.CollectEventsAsync("Fetch.requestPaused", sessionId);
        await client.SendAsync("Runtime.evaluate", new JsonObject
        {
            ["expression"] = "fetch('/api/check', { method: 'POST', body: 'p=' + document.querySelector('[name=pass]').value }).catch(() => {}); 1",
        }, sessionId);
        var check = await paused(e => e["request"]!["url"]!.GetValue<string>().EndsWith("/api/check", StringComparison.Ordinal));
        await client.SendAsync("Fetch.failRequest", new JsonObject { ["requestId"] = check["requestId"]!.DeepClone(), ["errorReason"] = "BlockedByClient" },
            sessionId);

        // The form's submission pauses without it too; continued, the server gets the real body.
        await Click(70);
        var session = await paused(e => e["request"]!["url"]!.GetValue<string>().EndsWith("/api/session", StringComparison.Ordinal));
        var loaded = client.WaitForEventAsync("Page.loadEventFired", sessionId);
        await client.SendAsync("Fetch.continueRequest", new JsonObject { ["requestId"] = session["requestId"]!.DeepClone() }, sessionId);
        await loaded;
        lock (http.Received)
        {
            Assert.Contains(http.Received, r => r.Target == "/api/session" && Encoding.UTF8.GetString(r.Body).Contains("Pw-Secret-9", StringComparison.Ordinal));
        }

        var postData = await client.SendRawAsync("Network.getRequestPostData", new JsonObject { ["requestId"] = session["networkId"]!.DeepClone() }, sessionId);
        Assert.DoesNotContain("Pw-Secret-9", postData.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Pw-Secret-9", client.EventsText(), StringComparison.Ordinal);
        Assert.Contains("Fetch.requestPaused", client.EventsText(), StringComparison.Ordinal);
    }
}
