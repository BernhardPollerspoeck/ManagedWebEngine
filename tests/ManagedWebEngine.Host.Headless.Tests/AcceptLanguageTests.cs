using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The Accept-Language header and <c>navigator.languages</c> of #1295 against a local server, with the engine in this process
/// and in the renderer process (and its network process): on a navigation, an image, a fetch, a worker's script and fetch,
/// a script's own header, masked as Firefox.
/// </summary>
public sealed class AcceptLanguageTests
{
    private static readonly PageId Page = new(1);

    private static readonly UserAgentOptions Options = new() { Languages = ["de-AT", "de", "en"] };

    private const string Chrome = "de-AT,de;q=0.9,en;q=0.8";
    private const string Firefox = "de-AT,de;q=0.7,en;q=0.3";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_request_carries_the_hosts_languages_and_navigator_shows_them(bool outOfProcess)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new RecordingServer();
        await using var connection = outOfProcess
            ? HeadlessEngine.StartOutOfProcess(userAgent: Options)
            : HeadlessEngine.Start(userAgent: Options);
        var acknowledged = Task.Run(async () =>
        {
            try
            {
                await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
                {
                    if (message is FrameReady frame)
                    {
                        await connection.SendAsync(new FrameAck(Page, frame.FrameId), timeout.Token);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, TestContext.Current.CancellationToken);
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), timeout.Token);

        // Own identity: Chrome's format.
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page.html")), timeout.Token);
        var requests = await server.WaitForAsync(timeout.Token, "/page.html", "/image.png", "/data", "/override", "/worker.js", "/worker-data",
            "/navigator?de-AT|de-AT,de,en", "/worker-navigator?de-AT|de-AT,de,en");
        Assert.Equal(Chrome, requests["/page.html"]);
        Assert.Equal(Chrome, requests["/image.png"]);
        Assert.Equal(Chrome, requests["/data"]);
        Assert.Equal(Chrome, requests["/worker.js"]);
        Assert.Equal(Chrome, requests["/worker-data"]);
        // A script's own Accept-Language wins over the default.
        Assert.Equal("fr", requests["/override"]);
        // navigator.language and navigator.languages in the window and in the worker are the keys waited for above.

        // The site on the host's mask list: Firefox's format, for the navigation and everything after it.
        server.Clear();
        await connection.SendAsync(new SetUserAgentMasks(Page, [new("127.0.0.1")]), timeout.Token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(2), server.Url("/page.html")), timeout.Token);
        var masked = await server.WaitForAsync(timeout.Token, "/page.html", "/image.png", "/data", "/override", "/worker.js", "/worker-data");
        Assert.Equal(Firefox, masked["/page.html"]);
        Assert.Equal(Firefox, masked["/image.png"]);
        Assert.Equal(Firefox, masked["/data"]);
        Assert.Equal(Firefox, masked["/worker.js"]);
        Assert.Equal(Firefox, masked["/worker-data"]);
        Assert.Equal("fr", masked["/override"]);

        await timeout.CancelAsync();
        await acknowledged;
    }

    private const string PageHtml = """
        <!DOCTYPE html><title>languages</title>
        <img src="/image.png" width="10" height="10">
        <script>
          fetch('/data');
          fetch('/override', { headers: { 'Accept-Language': 'fr' } });
          fetch('/navigator?' + navigator.language + '|' + navigator.languages.join(','));
          new Worker('/worker.js');
        </script>
        """;

    private const string WorkerScript = """
        fetch('/worker-data');
        fetch('/worker-navigator?' + navigator.language + '|' + navigator.languages.join(','));
        """;

    /// <summary>A server on 127.0.0.1 that records the Accept-Language of each request by its path (with the query when it has one that matters).</summary>
    private sealed class RecordingServer : IAsyncDisposable
    {
        private readonly object _lock = new();
        private readonly Dictionary<string, string> _requests = [];
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly int _port;

        public RecordingServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url(string path) => $"http://127.0.0.1:{_port}{path}";

        public void Clear()
        {
            lock (_lock)
            {
                _requests.Clear();
            }
        }

        /// <summary>Waits until every key was requested; the key is the path, with the query for the navigator reports.</summary>
        public async Task<Dictionary<string, string>> WaitForAsync(CancellationToken cancellationToken, params string[] keys)
        {
            while (true)
            {
                lock (_lock)
                {
                    if (keys.All(_requests.ContainsKey))
                    {
                        return new Dictionary<string, string>(_requests);
                    }
                }

                await Task.Delay(50, cancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            // Close alone: after Stop, Close removes the prefixes again and so binds the port anew, which fails with "Address
            // already in use" once another test has taken the port.
            _listener.Close();
            await _loop;
        }

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                var path = context.Request.Url!.AbsolutePath;
                var key = path.EndsWith("navigator", StringComparison.Ordinal) ? path + "?" + Uri.UnescapeDataString(context.Request.Url.Query.TrimStart('?')) : path;
                lock (_lock)
                {
                    _requests[key] = context.Request.Headers["Accept-Language"] ?? string.Empty;
                }

                var (type, body) = path switch
                {
                    "/page.html" => ("text/html; charset=utf-8", Encoding.UTF8.GetBytes(PageHtml)),
                    "/worker.js" => ("text/javascript", Encoding.UTF8.GetBytes(WorkerScript)),
                    _ => ("text/plain", "ok"u8.ToArray()),
                };
                context.Response.ContentType = type;
                context.Response.ContentLength64 = body.Length;
                try
                {
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
                {
                }
            }
        }
    }
}
