using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Site isolation (#1218) with the process manager: one local HTTP server answers as two sites, 127.0.0.1 and localhost
/// (different hosts without a registrable domain, so different sites). A cross-site iframe runs in its own renderer
/// process and looks the same as a same-site iframe, which stays in the page's process; clicks reach it; killing its
/// process shows a crashed frame inside the page, which keeps running.
/// </summary>
public sealed class SiteIsolationTests
{
    private static readonly PageId CrossSite = new(1);
    private static readonly PageId SameSite = new(2);

    private const string Green = "00FF00FF";
    private const string Red = "0000FFFF";
    private const string Blue = "FF0000FF";
    private const string CrashedFrame = "F5F4F4FF";

    [Fact]
    public async Task A_cross_site_iframe_runs_in_its_own_process_renders_like_in_process_gets_clicks_and_crashes_alone()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        await using var server = new TwoSiteServer();
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink"]);
        await using var reader = new Reader(manager, timeout.Token);

        await manager.SendAsync(new CreatePage(CrossSite, 300, 200, 1), timeout.Token);
        await manager.SendAsync(new CreatePage(SameSite, 300, 200, 1), timeout.Token);
        await manager.SendAsync(new Navigate(CrossSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=localhost")), timeout.Token);
        await manager.SendAsync(new Navigate(SameSite, new NavigationId(1), server.Url("127.0.0.1", "/page.html?frame=127.0.0.1")), timeout.Token);
        await reader.UntilAsync(_ => reader.Completed.Contains(CrossSite) && reader.Completed.Contains(SameSite)
            && reader.Color(CrossSite, 100, 50) == Green && reader.Color(SameSite, 100, 50) == Green);

        // The cross-site iframe has a renderer of its own; the same-site one stays in the page's process.
        var frameProcesses = manager.GetFrameProcessIds(CrossSite);
        var frameProcess = Assert.Single(frameProcesses);
        Assert.NotEqual(manager.GetProcessId(CrossSite), frameProcess);
        Assert.Empty(manager.GetFrameProcessIds(SameSite));

        // Composited from two processes, the page looks the same as with the iframe in its own process.
        Assert.Equal(reader.Pixels(SameSite), reader.Pixels(CrossSite));
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 150));

        // A click inside the iframe reaches its document in the other process (its handler turns it red).
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Down, 100, 50, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), timeout.Token);
        await manager.SendAsync(new PointerInput(CrossSite, PointerAction.Up, 100, 50, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), timeout.Token);
        await reader.UntilAsync(_ => reader.Color(CrossSite, 100, 50) == Red);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 150));

        // Killing the iframe's process shows the crashed frame inside the page; the page itself does not crash.
        using (var process = Process.GetProcessById(frameProcess))
        {
            process.Kill();
        }

        await reader.UntilAsync(_ => reader.Color(CrossSite, 100, 50) == CrashedFrame);
        Assert.Equal(Blue, reader.Color(CrossSite, 100, 150));
        Assert.DoesNotContain(reader.Seen, m => m is PageCrashed);
        Assert.Empty(manager.GetFrameProcessIds(CrossSite));

        // ... and keeps running: it answers and renders.
        await manager.SendAsync(new GetPageText(CrossSite, 7), timeout.Token);
        var text = (PageText)await reader.UntilAsync(m => m is PageText { RequestId: 7 });
        Assert.Contains("Below the frame", text.Text, StringComparison.Ordinal);
        await manager.SendAsync(new Resize(CrossSite, 320, 200, 1), timeout.Token);
        await reader.UntilAsync(m => m is FrameReady { Width: 320 } frame && frame.Page == CrossSite);
        Assert.Equal(CrashedFrame, reader.Color(CrossSite, 100, 50));
    }

    /// <summary>One HTTP server on 127.0.0.1 and localhost: the page with an iframe of the site named in its query, and the frame.</summary>
    private sealed class TwoSiteServer : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;
        private readonly int _port;

        public TwoSiteServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
            _listener.Prefixes.Add($"http://localhost:{_port}/");
            _listener.Start();
            _loop = Task.Run(ServeAsync);
        }

        public string Url(string host, string path) => $"http://{host}:{_port}{path}";

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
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

                var html = context.Request.Url!.AbsolutePath == "/page.html"
                    ? $"""
                      <!DOCTYPE html><html><body style="margin:0;background:#ffffff">
                      <iframe src="{Url(context.Request.QueryString["frame"]!, "/frame.html")}" style="display:block;border:0;width:200px;height:100px"></iframe>
                      <div style="height:100px;background:#0000ff;color:#0000ff">Below the frame</div>
                      </body></html>
                      """
                    : """
                      <!DOCTYPE html><html><body style="margin:0;height:100px;background:#00ff00" onclick="document.body.style.background = '#ff0000'"></body></html>
                      """;
                var body = Encoding.UTF8.GetBytes(html);
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = body.Length;
                try
                {
                    await context.Response.OutputStream.WriteAsync(body);
                    context.Response.Close();
                }
                catch (Exception exception) when (exception is HttpListenerException or IOException or ObjectDisposedException)
                {
                }
            }
        }
    }

    /// <summary>Reads the manager's messages, keeps every page's last frame and acknowledges it.</summary>
    private sealed class Reader(RendererProcessManager manager, CancellationToken cancellationToken) : IAsyncDisposable
    {
        private readonly IAsyncEnumerator<EngineMessage> _messages = manager.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        private readonly Dictionary<PageId, (byte[] Pixels, int Stride)> _frames = [];

        public List<EngineMessage> Seen { get; } = [];

        public HashSet<PageId> Completed { get; } = [];

        public byte[]? Pixels(PageId page) => _frames.TryGetValue(page, out var frame) ? frame.Pixels : null;

        public string? Color(PageId page, int x, int y) =>
            _frames.TryGetValue(page, out var frame) ? Convert.ToHexString(frame.Pixels, (y * frame.Stride) + (x * 4), 4) : null;

        public async Task<EngineMessage> UntilAsync(Func<EngineMessage, bool> done)
        {
            while (true)
            {
                try
                {
                    if (!await _messages.MoveNextAsync())
                    {
                        throw new InvalidOperationException("The manager's messages ended.");
                    }
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Timed out after: {string.Join(", ", Seen.TakeLast(15))}", exception);
                }

                var message = _messages.Current;
                Seen.Add(message);
                switch (message)
                {
                    case FrameReady frame:
                        _frames[frame.Page] = (manager.Frames.GetPixels(frame.Buffer).ToArray(), frame.Buffer.Stride);
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case LoadStateChanged { State: LoadState.Complete } complete:
                        Completed.Add(complete.Page);
                        break;
                }

                if (done(message))
                {
                    return message;
                }
            }
        }

        public ValueTask DisposeAsync() => _messages.DisposeAsync();
    }
}
