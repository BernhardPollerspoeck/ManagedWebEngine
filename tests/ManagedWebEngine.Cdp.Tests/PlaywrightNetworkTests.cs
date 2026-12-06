using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host.Headless;
using Microsoft.Playwright;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// Playwright's network APIs against the CDP server's Network and Fetch domains (#1309), on pages of a local HTTP server:
/// request and response events, waitForResponse with json(), extra headers, and page.route with fulfill, abort and continue.
/// </summary>
public abstract class PlaywrightNetworkTests : IAsyncLifetime
{
    // A 1x1 PNG.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;
    private LocalHttpServer _http = null!;
    private int _refusedPort;

    protected abstract bool OutOfProcess { get; }

    public async ValueTask InitializeAsync()
    {
        // A port nobody listens on: the connection is refused.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        _refusedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        _http = LocalHttpServer.Respond(Answer);
        _engine = OutOfProcess ? HeadlessEngine.StartOutOfProcess() : HeadlessEngine.Start();
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        await _http.DisposeAsync();
    }

    private byte[] Answer(ReceivedRequest request) => request.Target switch
    {
        "/events.html" => Html($$"""
            <!DOCTYPE html><html><head><title>Events</title></head><body>
            <img id="pic" src="/pic.png" width="10" height="10">
            <p id="status">Waiting</p>
            <script>
              fetch('/api/data').then(r => r.json()).then(d => { document.getElementById('status').textContent = 'Value ' + d.value; });
              fetch('http://127.0.0.1:{{_refusedPort}}/refused').catch(() => {});
            </script>
            </body></html>
            """),
        "/routes.html" => Html("""
            <!DOCTYPE html><html><head><title>Routes</title></head><body>
            <p id="mock">Waiting</p>
            <script>
              const mocked = fetch('/api/missing').then(r => r.json()).then(d => {
                document.getElementById('mock').textContent = d.value;
                return d.value;
              });
              const echoed = fetch('/echo').then(r => r.text());
              const image = new Promise(resolve => {
                const img = document.createElement('img');
                img.onload = () => resolve('load');
                img.onerror = () => resolve('error');
                document.body.appendChild(img);
                img.src = '/pic.png';
              });
              Promise.all([mocked, echoed, image]).then(values => console.log('done ' + values.join(' ')));
            </script>
            </body></html>
            """),
        "/api/data" => LocalHttpServer.Response("HTTP/1.1 200 OK", """{"value":42}""", ("Content-Type", "application/json")),
        "/echo" => LocalHttpServer.Response("HTTP/1.1 200 OK",
            request.Headers.FirstOrDefault(header => string.Equals(header.Key, "X-Test", StringComparison.OrdinalIgnoreCase)).Value ?? "none",
            ("Content-Type", "text/plain")),
        "/pic.png" => LocalHttpServer.Response("HTTP/1.1 200 OK", Png, ("Content-Type", "image/png")),
        _ => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "missing", ("Content-Type", "text/plain")),
    };

    private static byte[] Html(string html) => LocalHttpServer.Response("HTTP/1.1 200 OK", html, ("Content-Type", "text/html; charset=utf-8"));

    [Fact]
    public async Task Playwright_sees_requests_responses_failures_and_extra_headers()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        var requests = new List<string>();
        var responses = new List<(string Url, int Status)>();
        var finished = new List<string>();
        var failed = new TaskCompletionSource<IRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Request += (_, request) => requests.Add(request.Url);
        page.Response += (_, response) => responses.Add((response.Url, response.Status));
        page.RequestFinished += (_, request) => finished.Add(request.Url);
        page.RequestFailed += (_, request) => failed.TrySetResult(request);
        await page.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { ["X-Extra"] = "from-playwright" });

        var apiResponse = page.WaitForResponseAsync("**/api/data");
        var picFinished = page.WaitForRequestFinishedAsync(new() { Predicate = request => request.Url.EndsWith("/pic.png", StringComparison.Ordinal) });
        await page.GotoAsync(_http.Url("/events.html"));
        var response = await apiResponse;
        await picFinished;
        var refused = await failed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(200, response.Status);
        Assert.Equal("application/json", response.Headers["content-type"]);
        Assert.Equal(42, (await response.JsonAsync())!.Value.GetProperty("value").GetInt32());
        Assert.Equal("fetch", response.Request.ResourceType);
        Assert.Contains(_http.Url("/pic.png"), requests);
        Assert.Contains(_http.Url("/api/data"), requests);
        Assert.Contains((_http.Url("/pic.png"), 200), responses);
        Assert.Contains(_http.Url("/pic.png"), finished);
        Assert.Equal($"http://127.0.0.1:{_refusedPort}/refused", refused.Url);
        Assert.NotNull(refused.Failure);
        lock (_http.Received)
        {
            Assert.All(_http.Received, received => Assert.Contains(received.Headers,
                header => string.Equals(header.Key, "X-Extra", StringComparison.OrdinalIgnoreCase) && header.Value == "from-playwright"));
        }
    }

    [Fact]
    public async Task Playwright_routes_fulfill_a_missing_api_abort_images_and_continue_with_a_header()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.RouteAsync("**/api/missing", route => route.FulfillAsync(new()
        {
            Status = 200, ContentType = "application/json", Body = JsonSerializer.Serialize(new { value = "mocked" }),
        }));
        await page.RouteAsync("**/*.png", route => route.AbortAsync());
        await page.RouteAsync("**/echo", route => route.ContinueAsync(new()
        {
            Headers = new Dictionary<string, string>(route.Request.Headers) { ["X-Test"] = "routed" },
        }));

        var done = page.WaitForConsoleMessageAsync(new() { Predicate = message => message.Text.StartsWith("done", StringComparison.Ordinal) });
        await page.GotoAsync(_http.Url("/routes.html"));

        Assert.Equal("done mocked routed error", (await done).Text);
        Assert.Equal("mocked", await page.EvaluateAsync<string>("() => document.getElementById('mock').textContent"));
        lock (_http.Received)
        {
            Assert.DoesNotContain(_http.Received, received => received.Target is "/api/missing" or "/pic.png");
        }
    }
}

public sealed class InProcessPlaywrightNetworkTests : PlaywrightNetworkTests
{
    protected override bool OutOfProcess => false;
}

/// <summary>The same with the engine in the renderer process and its network in the network process.</summary>
public sealed class OutOfProcessPlaywrightNetworkTests : PlaywrightNetworkTests
{
    protected override bool OutOfProcess => true;
}
