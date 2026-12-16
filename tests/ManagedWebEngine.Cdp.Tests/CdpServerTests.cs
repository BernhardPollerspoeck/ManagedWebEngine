using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Host.Headless.Tests;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>A CDP client on a <see cref="ClientWebSocket"/> against the server on a free port, with the real engine.</summary>
public sealed class CdpServerTests : IAsyncLifetime
{
    private const string IndexPage = """
        <!DOCTYPE html>
        <html><head><title>CDP index</title></head>
        <body style="margin:0;background-color:#ffffff">
        <div style="width:100px;height:50px;background-color:rgb(0,128,255)"></div>
        <a href="second.html" style="display:block;width:200px;height:40px;background-color:rgb(0,160,0)">Next</a>
        <img src="red-40x30.png" style="display:block">
        </body></html>
        """;

    private const string SecondPage = """
        <!DOCTYPE html>
        <html><head><title>CDP second</title></head><body style="margin:0"><p id="second">Second &amp; last</p></body></html>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-cdp-").FullName;
    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "index.html"), IndexPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "second.html"), SecondPage);
        // Solid red, BGRA8 premultiplied: the image arrives after DOMContentLoaded, so it shows only in the frame after load.
        var red = new byte[40 * 30 * 4];
        for (var i = 0; i < red.Length; i += 4)
        {
            (red[i], red[i + 1], red[i + 2], red[i + 3]) = (0, 0, 255, 255);
        }

        await File.WriteAllBytesAsync(Path.Combine(_folder, "red-40x30.png"), Host.Headless.PngEncoder.Encode(red, 40, 30, 40 * 4));
        _engine = HeadlessEngine.Start();
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private string IndexUrl => new Uri(Path.Combine(_folder, "index.html")).AbsoluteUri;

    [Fact]
    public async Task Version_target_navigation_screenshot_click_and_outer_html()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        var version = await http.GetFromJsonAsync<JsonObject>($"http://127.0.0.1:{_server.Port}/json/version", ct);
        Assert.Equal(_server.BrowserWebSocketUrl, version!["webSocketDebuggerUrl"]!.GetValue<string>());
        Assert.StartsWith($"ws://127.0.0.1:{_server.Port}/devtools/browser/", _server.BrowserWebSocketUrl, StringComparison.Ordinal);
        // The engine's own identity by default (#1274).
        Assert.Equal(UserAgents.Own(new UserAgentOptions()).UserAgent, version["User-Agent"]!.GetValue<string>());

        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var browserVersion = await client.SendAsync("Browser.getVersion");
        Assert.Equal("1.3", browserVersion["protocolVersion"]!.GetValue<string>());

        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var list = await http.GetFromJsonAsync<JsonArray>($"http://127.0.0.1:{_server.Port}/json/list", ct);
        Assert.Contains(list!, t => t!["id"]!.GetValue<string>() == targetId);
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);

        // The load of this navigation, told apart by its loader id: the late load of the target's about:blank must not count,
        // or the screenshot could show the index page before its image arrived.
        var loads = client.CollectEventsAsync("Page.lifecycleEvent", sessionId);
        var navigated = await client.SendAsync("Page.navigate", new JsonObject { ["url"] = IndexUrl }, sessionId);
        Assert.Equal(targetId, navigated["frameId"]!.GetValue<string>());
        Assert.Null(navigated["errorText"]);
        var loaderId = navigated["loaderId"]!.GetValue<string>();
        await loads(e => e["name"]!.GetValue<string>() == "load" && e["loaderId"]!.GetValue<string>() == loaderId);

        var screenshot = await client.SendAsync("Page.captureScreenshot", new JsonObject { ["format"] = "png" }, sessionId);
        var png = PngReader.Read(Convert.FromBase64String(screenshot["data"]!.GetValue<string>()));
        Assert.Equal((320, 240), (png.Width, png.Height));
        png.AssertColor(50, 25, 0, 128, 255);
        png.AssertColor(150, 25, 255, 255, 255);
        png.AssertColor(190, 85, 0, 160, 0);
        png.AssertColor(20, 105, 255, 0, 0);

        var clipped = await client.SendAsync("Page.captureScreenshot", new JsonObject
        {
            ["clip"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = 100, ["height"] = 400, ["scale"] = 1 },
            ["captureBeyondViewport"] = true,
        }, sessionId);
        var clip = PngReader.Read(Convert.FromBase64String(clipped["data"]!.GetValue<string>()));
        Assert.Equal((100, 400), (clip.Width, clip.Height));
        clip.AssertColor(50, 25, 0, 128, 255);
        clip.AssertColor(50, 70, 0, 160, 0);

        var frameNavigated = client.WaitForEventAsync("Page.frameNavigated", sessionId);
        foreach (var type in new[] { "mouseMoved", "mousePressed", "mouseReleased" })
        {
            await client.SendAsync("Input.dispatchMouseEvent", new JsonObject
            {
                ["type"] = type, ["x"] = 20, ["y"] = 70, ["button"] = type == "mouseMoved" ? "none" : "left", ["clickCount"] = 1,
            }, sessionId);
        }

        var frame = (await frameNavigated)["frame"]!;
        Assert.EndsWith("/second.html", frame["url"]!.GetValue<string>(), StringComparison.Ordinal);

        var document = await client.SendAsync("DOM.getDocument", sessionId: sessionId);
        var nodeId = document["root"]!["nodeId"]!.GetValue<int>();
        var outer = await client.SendAsync("DOM.getOuterHTML", new JsonObject { ["nodeId"] = nodeId }, sessionId);
        var html = outer["outerHTML"]!.GetValue<string>();
        Assert.StartsWith("<!DOCTYPE html><html><head><title>CDP second</title></head>", html, StringComparison.Ordinal);
        Assert.Contains("<p id=\"second\">Second &amp; last</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mouse_wheel_scrolls_the_scroll_container_under_the_pointer_else_the_page_and_reaches_wheel_listeners()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(Path.Combine(_folder, "wheel.html"), """
            <!DOCTYPE html>
            <html><head><title>CDP wheel</title></head>
            <body style="margin:0">
            <div id="box" style="width:200px;height:100px;overflow:auto"><div style="height:1000px"></div></div>
            <div style="height:2000px"></div>
            <script>
            window.wheels = [];
            window.addEventListener('wheel', function (e) { window.wheels.push(e.deltaX + ',' + e.deltaY + ',' + e.deltaMode); });
            </script>
            </body></html>
            """, ct);
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);
        var navigated = await client.SendAsync("Page.navigate",
            new JsonObject { ["url"] = new Uri(Path.Combine(_folder, "wheel.html")).AbsoluteUri }, sessionId);
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);
        // The scroll containers come from a laid out frame.
        await client.SendAsync("Page.captureScreenshot", new JsonObject { ["format"] = "png" }, sessionId);

        async Task<string> Evaluate(string expression) => (await client.SendAsync("Runtime.evaluate",
            new JsonObject { ["expression"] = expression, ["returnByValue"] = true }, sessionId))["result"]!["value"]!.ToString();

        async Task Wheel(int x, int y, int deltaY) => await client.SendAsync("Input.dispatchMouseEvent", new JsonObject
        {
            ["type"] = "mouseWheel", ["x"] = x, ["y"] = y, ["deltaX"] = 0, ["deltaY"] = deltaY,
        }, sessionId);

        // Until the scroll has ended (a smooth wheel would take a few frames).
        async Task WaitFor(string expression, string expected)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            while (await Evaluate(expression) != expected)
            {
                await Task.Delay(20, timeout.Token);
            }
        }

        // Over the scrollable element: it scrolls, not the page.
        await Wheel(50, 50, 300);
        await WaitFor("document.getElementById('box').scrollTop", "300");
        Assert.Equal("0", await Evaluate("window.scrollY"));

        // Outside of it: the page scrolls by the CSS px of the wheel.
        await Wheel(250, 150, 300);
        await WaitFor("window.scrollY", "300");
        Assert.Equal("300", await Evaluate("document.getElementById('box').scrollTop"));

        // The page's listeners saw both wheels with the CDP delta (CSS px, deltaMode 0 for pixels).
        Assert.Equal("""["0,300,0","0,300,0"]""", await Evaluate("JSON.stringify(window.wheels)"));

        // Other types stay as they are: an unknown one is refused.
        var unknown = await client.SendRawAsync("Input.dispatchMouseEvent",
            new JsonObject { ["type"] = "mouseSpin", ["x"] = 1, ["y"] = 1 }, sessionId);
        Assert.Equal(-32602, unknown["error"]!["code"]!.GetValue<int>());
    }

    [Fact]
    public async Task Unknown_methods_and_page_methods_without_a_session_answer_with_errors()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);

        var unknown = await client.SendRawAsync("Foo.bar");
        Assert.Equal(-32601, unknown["error"]!["code"]!.GetValue<int>());
        Assert.Equal("'Foo.bar' wasn't found", unknown["error"]!["message"]!.GetValue<string>());

        // The browser target has no realm: Runtime belongs to a page session.
        var evaluate = await client.SendRawAsync("Runtime.evaluate", new JsonObject { ["expression"] = "1 + 1" });
        Assert.Equal("'Runtime.evaluate' wasn't found", evaluate["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Runtime_evaluate_returns_values_remote_objects_and_exceptions_and_console_calls_arrive()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: sessionId);
        var loaded = client.WaitForEventAsync("Page.loadEventFired", sessionId);
        var navigated = await client.SendAsync("Page.navigate", new JsonObject { ["url"] = IndexUrl }, sessionId);
        await loaded;
        await client.WaitForLoadAsync(navigated["loaderId"]!.GetValue<string>(), sessionId);
        var contextCreated = client.WaitForEventAsync("Runtime.executionContextCreated", sessionId);
        await client.SendAsync("Runtime.enable", sessionId: sessionId);
        var context = (await contextCreated)["context"]!;
        Assert.True(context["auxData"]!["isDefault"]!.GetValue<bool>());
        Assert.Equal(targetId, context["auxData"]!["frameId"]!.GetValue<string>());

        async Task<JsonObject> Evaluate(string expression, bool byValue = false, bool awaitPromise = false) =>
            await client.SendAsync("Runtime.evaluate", new JsonObject
            {
                ["expression"] = expression, ["returnByValue"] = byValue, ["awaitPromise"] = awaitPromise,
            }, sessionId);

        // Primitives come by value, as in Chrome.
        Assert.Equal("""{"result":{"type":"number","value":2,"description":"2"}}""", (await Evaluate("1 + 1")).ToJsonString());
        Assert.Equal("""{"result":{"type":"string","value":"CDP index"}}""", (await Evaluate("document.title")).ToJsonString());
        Assert.Equal("""{"result":{"type":"undefined"}}""", (await Evaluate("undefined")).ToJsonString());
        Assert.Equal("""{"result":{"type":"number","unserializableValue":"NaN","description":"NaN"}}""", (await Evaluate("0/0")).ToJsonString());
        Assert.Equal("""{"result":{"type":"object","subtype":"null","value":null}}""", (await Evaluate("null")).ToJsonString());
        Assert.Equal("""{"result":{"type":"object","className":"Object","value":{"a":[1,"x"]},"description":"Object"}}""",
            (await Evaluate("({ a: [1, 'x'] })", byValue: true)).ToJsonString());

        // Objects come as remote objects, with their properties.
        var element = (await Evaluate("document.querySelector('a')"))["result"]!;
        Assert.Equal("node", element["subtype"]!.GetValue<string>());
        Assert.Equal("HTMLAnchorElement", element["className"]!.GetValue<string>());
        Assert.Equal("a", element["description"]!.GetValue<string>());
        var array = (await Evaluate("[10, 20]"))["result"]!;
        Assert.Equal("Array(2)", array["description"]!.GetValue<string>());
        var properties = await client.SendAsync("Runtime.getProperties",
            new JsonObject { ["objectId"] = array["objectId"]!.GetValue<string>(), ["ownProperties"] = true }, sessionId);
        Assert.Contains(properties["result"]!.AsArray(), p => p!["name"]!.GetValue<string>() == "1"
            && p["value"]!["value"]!.GetValue<int>() == 20);
        var called = await client.SendAsync("Runtime.callFunctionOn", new JsonObject
        {
            ["functionDeclaration"] = "function(i) { return this[i] + 1; }",
            ["objectId"] = array["objectId"]!.GetValue<string>(),
            ["arguments"] = new JsonArray(new JsonObject { ["value"] = 0 }),
        }, sessionId);
        Assert.Equal(11, called["result"]!["value"]!.GetValue<int>());
        await client.SendAsync("Runtime.releaseObject", new JsonObject { ["objectId"] = array["objectId"]!.GetValue<string>() }, sessionId);
        var released = await client.SendRawAsync("Runtime.getProperties",
            new JsonObject { ["objectId"] = array["objectId"]!.GetValue<string>() }, sessionId);
        Assert.NotNull(released["error"]);

        // Exceptions come as exception details with the thrown value.
        var thrown = await Evaluate("null.x");
        Assert.Equal("error", thrown["exceptionDetails"]!["exception"]!["subtype"]!.GetValue<string>());
        Assert.StartsWith("Uncaught TypeError", thrown["exceptionDetails"]!["text"]!.GetValue<string>(), StringComparison.Ordinal);

        // Promises are awaited, also those an animation frame or a timer settles.
        Assert.Equal(7, (await Evaluate("new Promise(r => setTimeout(() => r(7), 5))", awaitPromise: true))["result"]!["value"]!.GetValue<int>());
        Assert.Equal("number", (await Evaluate("new Promise(r => requestAnimationFrame(r))", awaitPromise: true))["result"]!["type"]!.GetValue<string>());
        var rejected = await Evaluate("Promise.reject(new Error('no'))", awaitPromise: true);
        Assert.Equal("Error: no", rejected["exceptionDetails"]!["exception"]!["description"]!.GetValue<string>().Split('\n')[0]);

        // Node 1 stays the document: nodes found from it get ids of their own, and a second query searches the document again.
        var root = (await client.SendAsync("DOM.getDocument", sessionId: sessionId))["root"]!["nodeId"]!.GetValue<int>();
        var link = (await client.SendAsync("DOM.querySelector", new JsonObject { ["nodeId"] = root, ["selector"] = "a" }, sessionId))["nodeId"]!.GetValue<int>();
        var image = (await client.SendAsync("DOM.querySelector", new JsonObject { ["nodeId"] = root, ["selector"] = "img" }, sessionId))["nodeId"]!.GetValue<int>();
        Assert.Equal(1, root);
        Assert.True(link > 1 && image > link, $"{link} {image}");
        var linkNode = await client.SendAsync("DOM.describeNode", new JsonObject { ["nodeId"] = link }, sessionId);
        Assert.Equal("A", linkNode["node"]!["nodeName"]!.GetValue<string>());
        var box = await client.SendAsync("DOM.getBoxModel", new JsonObject { ["nodeId"] = link }, sessionId);
        Assert.Equal(200, box["model"]!["width"]!.GetValue<int>());
        var documentNode = await client.SendAsync("DOM.describeNode", new JsonObject { ["nodeId"] = root }, sessionId);
        Assert.Equal("#document", documentNode["node"]!["nodeName"]!.GetValue<string>());

        // Console calls arrive as Runtime.consoleAPICalled.
        var console = client.WaitForEventAsync("Runtime.consoleAPICalled", sessionId);
        await Evaluate("console.warn('careful')");
        var call = await console;
        Assert.Equal("warning", call["type"]!.GetValue<string>());
        Assert.Equal("careful", call["args"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task Targets_are_listed_discovered_and_closed()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        await client.SendAsync("Target.setDiscoverTargets", new JsonObject { ["discover"] = true });

        var created = client.WaitForEventAsync("Target.targetCreated", null);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = IndexUrl }))["targetId"]!.GetValue<string>();
        Assert.Equal(targetId, (await created)["targetInfo"]!["targetId"]!.GetValue<string>());

        var targets = (await client.SendAsync("Target.getTargets"))["targetInfos"]!.AsArray();
        Assert.Contains(targets, t => t!["targetId"]!.GetValue<string>() == targetId && t["type"]!.GetValue<string>() == "page");

        var destroyed = client.WaitForEventAsync("Target.targetDestroyed", null);
        Assert.True((await client.SendAsync("Target.closeTarget", new JsonObject { ["targetId"] = targetId }))["success"]!.GetValue<bool>());
        Assert.Equal(targetId, (await destroyed)["targetId"]!.GetValue<string>());
        Assert.Empty((await client.SendAsync("Target.getTargets"))["targetInfos"]!.AsArray());
    }

    [Fact]
    public async Task Json_new_creates_a_target_with_a_page_websocket()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        using var response = await http.PutAsync($"http://127.0.0.1:{_server.Port}/json/new?{IndexUrl}", null, ct);
        var target = await response.Content.ReadFromJsonAsync<JsonObject>(ct);
        Assert.Equal("page", target!["type"]!.GetValue<string>());

        await using var client = await CdpTestClient.ConnectAsync(target["webSocketDebuggerUrl"]!.GetValue<string>(), ct);
        var tree = await client.SendAsync("Page.getFrameTree");
        Assert.Equal(target["id"]!.GetValue<string>(), tree["frameTree"]!["frame"]!["id"]!.GetValue<string>());
    }

    [Fact]
    public async Task Json_new_refuses_get()
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();

        using var response = await http.GetAsync($"http://127.0.0.1:{_server.Port}/json/new?{IndexUrl}", ct);

        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Empty(await http.GetFromJsonAsync<JsonArray>($"http://127.0.0.1:{_server.Port}/json/list", ct) ?? []);
    }

    [Theory]
    [InlineData("evil.example", System.Net.HttpStatusCode.Forbidden)]
    [InlineData("localhost", System.Net.HttpStatusCode.OK)]
    [InlineData("127.0.0.1", System.Net.HttpStatusCode.OK)]
    public async Task Only_an_ip_literal_or_localhost_is_accepted_as_host(string host, System.Net.HttpStatusCode expected)
    {
        var ct = TestContext.Current.CancellationToken;
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{_server.Port}/json/version");
        request.Headers.Host = $"{host}:{_server.Port}";

        using var response = await http.SendAsync(request, ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task A_websocket_with_an_origin_header_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "https://evil.example");

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(new Uri(_server.BrowserWebSocketUrl), ct));
    }

    [Fact]
    public async Task A_navigation_superseded_by_the_next_one_is_still_answered()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var sessionId = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();

        var first = client.SendAsync("Page.navigate", new JsonObject { ["url"] = IndexUrl }, sessionId);
        var second = client.SendAsync("Page.navigate", new JsonObject { ["url"] = IndexUrl.Replace("index.html", "second.html") }, sessionId);

        // The first one is aborted, by the engine's cancel or because its commit arrives after the second one started; only
        // if it committed before the second Navigate reached the engine does it succeed. Either way it gets an answer.
        Assert.Contains((await first)["errorText"]?.GetValue<string>(), new[] { "net::ERR_ABORTED", null });
        Assert.Null((await second)["errorText"]);
        var tree = await client.SendAsync("Page.getFrameTree", sessionId: sessionId);
        Assert.EndsWith("/second.html", tree["frameTree"]!["frame"]!["url"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Set_lifecycle_events_enabled_sends_the_lifecycle_events_the_current_document_already_had()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);
        var targetId = (await client.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank" }))["targetId"]!.GetValue<string>();
        var first = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: first);
        var loaderId = (await client.SendAsync("Page.navigate", new JsonObject { ["url"] = IndexUrl }, first))["loaderId"]!.GetValue<string>();
        await client.WaitForLoadAsync(loaderId, first);

        // A session that comes after the load, as Playwright's does for a new page whose about:blank loaded before it listened
        // (#1359): as in Chrome, enabling the lifecycle events sends the ones the document already had.
        var second = (await client.SendAsync("Target.attachToTarget",
            new JsonObject { ["targetId"] = targetId, ["flatten"] = true }))["sessionId"]!.GetValue<string>();
        await client.SendAsync("Page.enable", sessionId: second);
        var lifecycle = client.CollectEventsAsync("Page.lifecycleEvent", second);
        await client.SendAsync("Page.setLifecycleEventsEnabled", new JsonObject { ["enabled"] = true }, second);

        foreach (var name in new[] { "commit", "DOMContentLoaded", "load" })
        {
            await lifecycle(e => e["name"]!.GetValue<string>() == name && e["loaderId"]!.GetValue<string>() == loaderId
                && e["frameId"]!.GetValue<string>() == targetId);
        }
    }

    [Fact]
    public async Task Browser_close_completes_the_server()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var client = await CdpTestClient.ConnectAsync(_server.BrowserWebSocketUrl, ct);

        await client.SendAsync("Browser.close");

        await _server.Closed.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }
}

/// <summary>A small CDP client: numbered commands, answers matched by id, events kept until a test waits for them.</summary>
internal sealed class CdpTestClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _lock = new();
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> _answers = [];
    private readonly List<JsonObject> _events = [];
    private readonly List<(string Method, string? SessionId, Func<JsonObject, bool> Match, TaskCompletionSource<JsonObject> Waiter)> _waiters = [];
    private readonly List<(string Method, string? SessionId, Action<JsonObject> Collect)> _collectors = [];
    private Task _reader = Task.CompletedTask;
    private int _nextId;

    public static async Task<CdpTestClient> ConnectAsync(string url, CancellationToken cancellationToken)
    {
        var client = new CdpTestClient();
        await client._socket.ConnectAsync(new Uri(url), cancellationToken);
        client._reader = client.ReadAsync();
        return client;
    }

    /// <summary>Sends a command and returns its result; fails on an error answer.</summary>
    public async Task<JsonObject> SendAsync(string method, JsonObject? parameters = null, string? sessionId = null)
    {
        var answer = await SendRawAsync(method, parameters, sessionId);
        Assert.True(answer["error"] is null, $"{method}: {answer["error"]?.ToJsonString()}");
        return answer["result"]!.AsObject();
    }

    public async Task<JsonObject> SendRawAsync(string method, JsonObject? parameters = null, string? sessionId = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _answers[id] = answer;
        }

        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? [] };
        if (sessionId is not null)
        {
            message["sessionId"] = sessionId;
        }

        await _socket.SendAsync(Encoding.UTF8.GetBytes(message.ToJsonString()), WebSocketMessageType.Text, true, _stop.Token);
        return await answer.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>Every event received so far, as JSON text.</summary>
    public string EventsText()
    {
        lock (_lock)
        {
            return string.Join("\n", _events.Select(e => e.ToJsonString()));
        }
    }

    /// <summary>The params of the first event with this method (and session) that arrives from now on.</summary>
    public Task<JsonObject> WaitForEventAsync(string method, string? sessionId)
    {
        var waiter = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _waiters.Add((method, sessionId, _ => true, waiter));
        }

        return waiter.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Waits until the document of the navigation with this loader id has loaded: its Page.lifecycleEvent "load", also if it
    /// arrived before this call. Page.loadEventFired names no navigation: the target's first navigation (about:blank, which
    /// Target.createTarget starts without waiting for it) may finish right after Page.enable, and its loadEventFired then
    /// looks like the one of the navigation a test started next.
    /// </summary>
    public Task WaitForLoadAsync(string loaderId, string sessionId)
    {
        bool Match(JsonObject parameters) =>
            parameters["name"]?.GetValue<string>() == "load" && parameters["loaderId"]?.GetValue<string>() == loaderId;

        var waiter = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            if (_events.Any(e => e["method"]!.GetValue<string>() == "Page.lifecycleEvent" && e["sessionId"]?.GetValue<string>() == sessionId
                    && Match(e["params"]!.AsObject())))
            {
                return Task.CompletedTask;
            }

            _waiters.Add(("Page.lifecycleEvent", sessionId, Match, waiter));
        }

        return waiter.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    /// <summary>
    /// Starts keeping the events of a method from now on; the returned function waits for the first kept event that matches,
    /// also one that arrived before it was called.
    /// </summary>
    public Func<Func<JsonObject, bool>, Task<JsonObject>> CollectEventsAsync(string method, string? sessionId)
    {
        var kept = new List<JsonObject>();
        var arrived = new SemaphoreSlim(0);
        lock (_lock)
        {
            _collectors.Add((method, sessionId, e =>
            {
                lock (kept)
                {
                    kept.Add(e);
                }

                arrived.Release();
            }));
        }

        return async match =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (true)
            {
                lock (kept)
                {
                    if (kept.FirstOrDefault(match) is { } found)
                    {
                        return found;
                    }
                }

                await arrived.WaitAsync(timeout.Token);
            }
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _reader;
        }
        catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
        {
        }

        _socket.Dispose();
        _stop.Dispose();
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[1 << 16];
        using var message = new MemoryStream();
        while (true)
        {
            var received = await _socket.ReceiveAsync(buffer, _stop.Token);
            if (received.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            message.Write(buffer, 0, received.Count);
            if (!received.EndOfMessage)
            {
                continue;
            }

            var json = JsonNode.Parse(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length))!.AsObject();
            message.SetLength(0);
            lock (_lock)
            {
                if (json["id"] is { } id)
                {
                    if (_answers.Remove(id.GetValue<int>(), out var answer))
                    {
                        answer.TrySetResult(json);
                    }

                    continue;
                }

                _events.Add(json);
                var method = json["method"]!.GetValue<string>();
                var sessionId = json["sessionId"]?.GetValue<string>();
                foreach (var collector in _collectors.Where(c => c.Method == method && c.SessionId == sessionId))
                {
                    collector.Collect(json["params"]!.AsObject());
                }

                var index = _waiters.FindIndex(w => w.Method == method && w.SessionId == sessionId && w.Match(json["params"]!.AsObject()));
                if (index >= 0)
                {
                    _waiters[index].Waiter.TrySetResult(json["params"]!.AsObject());
                    _waiters.RemoveAt(index);
                }
            }
        }
    }
}
