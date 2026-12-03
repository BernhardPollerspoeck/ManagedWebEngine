using System.Net;
using System.Net.Sockets;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// WebSocket (#1198) on a real page with the real WebSocket transport against a local Kestrel echo server: the events in
/// order on the engine thread, text and binary messages, a close started by the server, the handshake's Origin and the
/// cookies of the page's cookie jar (the echo handshake's Set-Cookie stored, then sent), and a failed connection.
/// </summary>
public sealed class WebSocketTests
{
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Events_arrive_in_order_with_messages_close_codes_cookies_and_failures()
    {
        await using var sockets = await LocalWebSocketServer.StartAsync();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var unused = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var script = $$"""
            function log(...a) { console.log(a.join(' ')); }
            const base = 'ws://127.0.0.1:{{sockets.Port}}';
            const ws = new WebSocket(base + '/echo', ['chat']);
            ws.binaryType = 'arraybuffer';
            log('state', ws.readyState);
            ws.onopen = () => { log('open', ws.protocol, ws.readyState); ws.send('hi'); ws.send(new Uint8Array([7, 8])); };
            let received = 0;
            ws.onmessage = (e) => {
              log('message', typeof e.data === 'string' ? e.data : new Uint8Array(e.data).join(','));
              if (++received === 2) ws.send('close 4000 bye');
            };
            ws.onerror = () => log('unexpected error');
            ws.onclose = (e) => {
              log('close', e.code, e.reason, e.wasClean, ws.readyState);
              const headers = new WebSocket(base + '/headers');
              headers.onmessage = (m) => log('headers', m.data);
              headers.onclose = (c) => {
                log('headers close', c.code, c.reason);
                const failing = new WebSocket('ws://127.0.0.1:{{unused}}/');
                failing.onerror = () => log('error', failing.readyState);
                failing.onclose = (f) => { log('failed close', f.code, f.wasClean); console.log('done'); };
              };
            };
            log('script end');
            """;
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><script>" + script + "</script>", ("Content-Type", "text/html; charset=utf-8")));
        var services = Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            WebSockets = new ClientWebSocketTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        };
        await using var connection = InProcessEngine.Start(services);
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        var lines = await ConsoleUntilDone(connection, token);

        Assert.Equal([
            "state 0",
            "script end",
            "open chat 1",
            "message hi",
            "message 7,8",
            "close 4000 bye true 3",
            $"headers http://127.0.0.1:{server.Port}|session=ws",
            "headers close 1000 done",
            "error 3",
            "failed close 1006 false",
        ], lines);
    }

    [Fact]
    public async Task The_connection_goes_through_the_pages_proxy()
    {
        await using var sockets = await LocalWebSocketServer.StartAsync();
        using var proxy = new TunnelProxy(sockets.Port);
        // chat.test resolves nowhere: only the proxy, which tunnels every host to the echo server, reaches it.
        var script = $$"""
            const ws = new WebSocket('ws://chat.test:{{sockets.Port}}/echo');
            ws.onopen = () => ws.send('via proxy');
            ws.onmessage = (e) => { console.log('message ' + e.data); ws.close(); };
            ws.onclose = (e) => { console.log('close ' + e.wasClean); console.log('done'); };
            """;
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<!DOCTYPE html><script>" + script + "</script>", ("Content-Type", "text/html; charset=utf-8")));
        var services = Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            WebSockets = new ClientWebSocketTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        };
        await using var connection = InProcessEngine.Start(services);
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(Page, 400, 300, 1, new ProxySettings(ProxyScheme.Http, "127.0.0.1", proxy.Port)), token);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), server.Url("/page")), token);

        var lines = await ConsoleUntilDone(connection, token);

        Assert.Equal(["message via proxy", "close true"], lines);
        Assert.Equal([$"chat.test:{sockets.Port}"], proxy.Connects);
    }

    private static async Task<List<string>> ConsoleUntilDone(IEngineConnection connection, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var lines = new List<string>();
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            switch (message)
            {
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), token);
                    break;
                case ConsoleMessage { Text: "done" }:
                    return lines;
                case ConsoleMessage console:
                    lines.Add(console.Text);
                    break;
            }
        }

        throw new TimeoutException("The page did not log \"done\".");
    }
}
