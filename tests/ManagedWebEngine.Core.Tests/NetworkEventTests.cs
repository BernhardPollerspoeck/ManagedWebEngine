using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using static ManagedWebEngine.Core.Tests.TextSelectionTests;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The network events of a page (#1211) with the real HTTP transport against a local server: sent only while the host has
/// them on, one started, response and finished (or failed) per request in order, and the response bodies on request.
/// </summary>
public sealed class NetworkEventTests
{
    private static readonly PageId Id = TextSelectionTests.Page;

    private const string Css = "p { color: blue }";

    private static LocalHttpServer Server() => LocalHttpServer.Respond(request => request.Target switch
    {
        "/page" => LocalHttpServer.Response("HTTP/1.1 200 OK",
            "<link rel=stylesheet href=/site.css><p>Hi<img src=\"http://127.0.0.1:1/gone.png\"><img src=/missing.png>",
            ("Content-Type", "text/html; charset=utf-8")),
        "/site.css" => LocalHttpServer.Response("HTTP/1.1 200 OK", Css, ("Content-Type", "text/css"), ("X-Test", "yes")),
        "/missing.png" => LocalHttpServer.Response("HTTP/1.1 404 Not Found", "nope", ("Content-Type", "text/plain")),
        _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "<p>start", ("Content-Type", "text/html")),
    });

    [Fact]
    public async Task Requests_are_reported_in_order_only_while_enabled_and_their_bodies_can_be_fetched()
    {
        await using var server = Server();
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/"));

        await session.SendAsync(new SetNetworkEnabled(Id, true));
        await session.SendAsync(new Navigate(Id, new NavigationId(2), server.Url("/page")));
        var seen = new List<EngineMessage>();
        await session.ReadUntilAsync<EngineMessage>(m =>
        {
            seen.Add(m);
            return m is LoadStateChanged { State: LoadState.Complete } complete && complete.Navigation == new NavigationId(2);
        });

        // The page's icon request (#1298, /favicon.ico after the document is parsed) is not part of this test.
        var started = seen.OfType<NetworkRequestStarted>().Where(s => !s.Url.EndsWith("/favicon.ico", StringComparison.Ordinal)).ToList();
        Assert.Equal(
            [
                ("GET", server.Url("/page"), NetworkResourceType.Document, ""),
                ("GET", server.Url("/site.css"), NetworkResourceType.Stylesheet, server.Url("/page")),
                ("GET", "http://127.0.0.1:1/gone.png", NetworkResourceType.Image, server.Url("/page")),
                ("GET", server.Url("/missing.png"), NetworkResourceType.Image, server.Url("/page")),
            ],
            started.Select(s => (s.Method, s.Url, s.Type, s.Initiator)));
        Assert.Equal(started.Count, started.Select(s => s.NetworkRequestId).Distinct().Count());
        var css = started[1].NetworkRequestId;

        // Each request: started, then the response, then finished; the unreachable image fails.
        var cssMessages = seen.Where(m => m is NetworkRequestStarted s && s.NetworkRequestId == css
            || m is NetworkResponseReceived r && r.NetworkRequestId == css || m is NetworkRequestFinished f && f.NetworkRequestId == css).ToList();
        Assert.Collection(cssMessages,
            m => Assert.IsType<NetworkRequestStarted>(m),
            m =>
            {
                var response = Assert.IsType<NetworkResponseReceived>(m);
                Assert.Equal((200, "OK", "text/css"), (response.Status, response.StatusText, response.MimeType));
                Assert.Contains(new NetworkHeader("X-Test", "yes"), response.Headers);
            },
            m =>
            {
                var finished = Assert.IsType<NetworkRequestFinished>(m);
                Assert.Equal(Css.Length, finished.Size);
                Assert.InRange(finished.WaitMs, 0, finished.DurationMs);
            });
        Assert.Equal(404, seen.OfType<NetworkResponseReceived>().Single(r => r.NetworkRequestId == started[3].NetworkRequestId).Status);
        var failed = Assert.Single(seen.OfType<NetworkRequestFailed>());
        Assert.Equal(started[2].NetworkRequestId, failed.NetworkRequestId);
        Assert.False(failed.Cancelled);

        await session.SendAsync(new GetResponseBody(Id, 7, css));
        var body = await session.ReadUntilAsync<ResponseBody>(b => b.RequestId == 7);
        Assert.True(body.Found);
        Assert.Equal(("text/css", Css), (body.MimeType, System.Text.Encoding.UTF8.GetString(body.Body)));

        // Off: no events, and the bodies are dropped.
        await session.SendAsync(new SetNetworkEnabled(Id, false));
        await session.SendAsync(new Navigate(Id, new NavigationId(3), server.Url("/page")));
        seen.Clear();
        await session.ReadUntilAsync<EngineMessage>(m =>
        {
            seen.Add(m);
            return m is LoadStateChanged { State: LoadState.Complete } complete && complete.Navigation == new NavigationId(3);
        });
        Assert.DoesNotContain(seen, m => m is NetworkRequestStarted or NetworkResponseReceived or NetworkRequestFinished or NetworkRequestFailed);
        await session.SendAsync(new GetResponseBody(Id, 8, css));
        Assert.False((await session.ReadUntilAsync<ResponseBody>(b => b.RequestId == 8)).Found);
    }

    [Fact]
    public async Task Intercepted_requests_wait_for_the_host_which_continues_fulfills_or_fails_them()
    {
        await using var server = Server();
        await using var session = await Session.OpenAsync(string.Empty, new HttpClientTransport(), server.Url("/"));

        await session.SendAsync(new SetExtraRequestHeaders(Id, [new NetworkHeader("X-Extra", "1"), new NetworkHeader("User-Agent", "spoofed")]));
        await session.SendAsync(new SetRequestInterception(Id, true));
        await session.SendAsync(new Navigate(Id, new NavigationId(2), server.Url("/page")));
        var paused = new List<RequestPaused>();
        await session.ReadUntilAsync<EngineMessage>(m =>
        {
            if (m is RequestPaused request)
            {
                paused.Add(request);
                ResolvePausedRequest answer = request.Url switch
                {
                    var url when url.EndsWith("/page", StringComparison.Ordinal) => new(Id, request.InterceptId, PausedRequestAction.Continue,
                        Headers: [new NetworkHeader("X-Routed", "yes")]),
                    var url when url.EndsWith("/site.css", StringComparison.Ordinal) => new(Id, request.InterceptId, PausedRequestAction.Fulfill,
                        Status: 200, ResponseHeaders: [new NetworkHeader("Content-Type", "text/css")], Body: "p { color: red }"u8.ToArray()),
                    _ => new(Id, request.InterceptId, PausedRequestAction.Fail, Error: "BlockedByClient"),
                };
                _ = session.SendAsync(answer);
            }

            return m is LoadStateChanged { State: LoadState.Complete } complete && complete.Navigation == new NavigationId(2);
        });

        // The page's icon request (#1298) pauses too, but whether before or after the load event is not part of this test.
        paused.RemoveAll(p => p.Url.EndsWith("/favicon.ico", StringComparison.Ordinal));
        Assert.Equal([server.Url("/page"), server.Url("/site.css"), "http://127.0.0.1:1/gone.png", server.Url("/missing.png")],
            paused.Select(p => p.Url));
        Assert.Equal(NetworkResourceType.Stylesheet, paused[1].Type);
        lock (server.Received)
        {
            // Only the continued document went out, with the host's header and the extra one, but the engine's own User-Agent.
            var document = Assert.Single(server.Received, r => r.Target is not ("/" or "/favicon.ico"));
            Assert.Equal("/page", document.Target);
            Assert.Contains(new KeyValuePair<string, string>("X-Routed", "yes"), document.Headers);
            Assert.Contains(new KeyValuePair<string, string>("X-Extra", "1"), document.Headers);
            Assert.DoesNotContain(document.Headers, h => h.Key == "User-Agent" && h.Value == "spoofed");
        }

        // Off again: requests go out without waiting.
        await session.SendAsync(new SetRequestInterception(Id, false));
        await session.SendAsync(new Navigate(Id, new NavigationId(3), server.Url("/page")));
        var more = await session.ReadUntilAsync<EngineMessage>(m =>
            m is RequestPaused { Url: var url } && !url.EndsWith("/favicon.ico", StringComparison.Ordinal)
            || m is LoadStateChanged { State: LoadState.Complete } complete && complete.Navigation == new NavigationId(3));
        Assert.IsType<LoadStateChanged>(more);
    }
}
