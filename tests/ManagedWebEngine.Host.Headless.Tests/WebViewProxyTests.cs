using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The proxy of a web view core (#1481) end to end, with the engine in this process and in the renderer process: two views
/// with two local proxies, which answer for every host themselves. The page's documents, its sub-resources, fetch, a
/// WebSocket, a srcdoc iframe and a cross-site iframe (a frame of its own renderer process out of process) all arrive at the
/// proxy of their view, and a change at run time sends the next navigation through the new proxy.
/// </summary>
public sealed class WebViewProxyTests
{
    private const string PageHtml = """
        <!DOCTYPE html><title>proxy</title>
        <img src="/image.png" width="10" height="10">
        <iframe src="http://frame.test/frame"></iframe>
        <iframe srcdoc="<img src='/srcdoc.png'>"></iframe>
        <script>
          fetch('/data');
          new WebSocket('ws://%HOST%/socket');
        </script>
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_request_of_a_view_goes_through_its_own_proxy_and_a_change_applies_from_the_next_navigation(bool outOfProcess)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        using var proxyA = new RecordingProxy();
        using var proxyB = new RecordingProxy();
        await using var connectionA = outOfProcess ? HeadlessEngine.StartOutOfProcess() : HeadlessEngine.Start();
        await using var connectionB = outOfProcess ? HeadlessEngine.StartOutOfProcess() : HeadlessEngine.Start();
        var viewA = new WebViewCore { Connection = connectionA, Proxy = proxyA.Settings };
        var viewB = new WebViewCore { Connection = connectionB, Proxy = proxyB.Settings };
        viewA.StartReading();
        viewB.StartReading();
        viewA.SetViewport(400, 300, 1);
        viewB.SetViewport(400, 300, 1);
        try
        {
            viewA.Navigate("http://a.test/page");
            viewB.Navigate("http://b.test/page");
            string[] expected = ["/page", "/image.png", "/srcdoc.png", "/data", "CONNECT"];
            await proxyA.WaitForAsync("a.test", expected, timeout.Token);
            await proxyB.WaitForAsync("b.test", expected, timeout.Token);
            await proxyA.WaitForAsync("frame.test", ["/frame"], timeout.Token);
            await proxyB.WaitForAsync("frame.test", ["/frame"], timeout.Token);
            Assert.DoesNotContain(proxyA.Seen, line => line.Contains("b.test", StringComparison.Ordinal));
            Assert.DoesNotContain(proxyB.Seen, line => line.Contains("a.test", StringComparison.Ordinal));

            // Changed at run time: the next navigation of view A goes through proxy B, and proxy A hears nothing more.
            var before = proxyA.Seen.Count;
            viewA.Proxy = proxyB.Settings;
            viewA.Navigate("http://c.test/page");
            await proxyB.WaitForAsync("c.test", ["/page", "/image.png", "/data"], timeout.Token);
            Assert.Equal(before, proxyA.Seen.Count);
        }
        finally
        {
            viewA.StopReading();
            viewB.StopReading();
        }
    }

    /// <summary>A proxy that answers every request itself (a page for a document, 404 for the rest) and logs "host/path".</summary>
    private sealed class RecordingProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public RecordingProxy()
        {
            _listener.Start();
            _ = AcceptAsync();
        }

        public ProxySettings Settings => new(ProxyScheme.Http, "127.0.0.1", ((IPEndPoint)_listener.LocalEndpoint).Port);

        public ConcurrentQueue<string> Lines { get; } = new();

        public List<string> Seen => [.. Lines];

        public async Task WaitForAsync(string host, string[] paths, CancellationToken cancellationToken)
        {
            while (!paths.All(path => Lines.Any(line => line.StartsWith(host, StringComparison.Ordinal) && line.EndsWith(path, StringComparison.Ordinal)
                || (path == "CONNECT" && line == "CONNECT " + host + ":80"))))
            {
                try
                {
                    await Task.Delay(20, cancellationToken);
                }
                catch (OperationCanceledException exception)
                {
                    throw new TimeoutException($"Waiting for {host} {string.Join(' ', paths)}; the proxy saw: {string.Join(", ", Lines)}", exception);
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_stop.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var head = new List<byte>();
                    var one = new byte[1];
                    while (head.Count < 4 || !head.TakeLast(4).SequenceEqual("\r\n\r\n"u8.ToArray()))
                    {
                        if (await stream.ReadAsync(one, _stop.Token) == 0)
                        {
                            return;
                        }

                        head.Add(one[0]);
                    }

                    var parts = Encoding.ASCII.GetString([.. head]).Split("\r\n")[0].Split(' ');
                    string status = "200 OK", type = "text/plain", body = string.Empty;
                    if (parts[0] == "CONNECT")
                    {
                        // The WebSocket's tunnel: logged and refused, the page's socket fails.
                        Lines.Enqueue("CONNECT " + parts[1]);
                        status = "502 Bad Gateway";
                    }
                    else
                    {
                        var uri = new Uri(parts[1]);
                        Lines.Enqueue(uri.Host + uri.PathAndQuery);
                        if (uri.AbsolutePath == "/page")
                        {
                            (type, body) = ("text/html", PageHtml.Replace("%HOST%", uri.Authority, StringComparison.Ordinal));
                        }
                        else if (uri.AbsolutePath == "/frame")
                        {
                            (type, body) = ("text/html", "<!DOCTYPE html><title>frame</title><p>frame");
                        }
                        else
                        {
                            status = "404 Not Found";
                        }
                    }

                    var bytes = Encoding.UTF8.GetBytes(body);
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), _stop.Token);
                    await stream.WriteAsync(bytes, _stop.Token);
                }
                catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }
}
