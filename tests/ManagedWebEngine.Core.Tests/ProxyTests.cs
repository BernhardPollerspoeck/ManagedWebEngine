using System.Collections.Concurrent;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Net;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The page's proxy goes with every request of the page: document, subresources and redirects.</summary>
public sealed class ProxyTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly ProxySettings ProxyA = new(ProxyScheme.Http, "proxy-a.test", 3128, "user", "secret", "intranet.test; *.local");
    private static readonly ProxySettings ProxyB = new(ProxyScheme.Socks5, "proxy-b.test", 1080);

    [Fact]
    public void Proxy_settings_map_to_the_request_proxy()
    {
        var proxy = Page.ToProxyRoute(ProxyA)!;

        Assert.Equal((ProxyProtocol.Http, "proxy-a.test", 3128, "user", "secret"),
            (proxy.Scheme, proxy.Host, proxy.Port, proxy.User, proxy.Password));
        Assert.Equal(["intranet.test", "*.local"], proxy.Bypass);
        Assert.Equal(ProxyProtocol.Socks5, Page.ToProxyRoute(ProxyB)!.Scheme);
        Assert.Equal(ProxyProtocol.Https, Page.ToProxyRoute(ProxyA with { Scheme = ProxyScheme.Https })!.Scheme);
        Assert.Empty(Page.ToProxyRoute(ProxyB)!.Bypass);
        Assert.Null(Page.ToProxyRoute(null));
    }

    [Fact]
    public async Task Pages_send_every_request_with_their_own_proxy_and_without_one_directly()
    {
        var transport = new Recording();
        await using var connection = InProcessEngine.Start(Services(transport));
        PageId a = new(1), b = new(2), direct = new(3);
        await connection.SendAsync(new CreatePage(a, 100, 100, 1, ProxyA), Token);
        await connection.SendAsync(new CreatePage(b, 100, 100, 1, ProxyB), Token);
        await connection.SendAsync(new CreatePage(direct, 100, 100, 1), Token);

        await connection.SendAsync(new Navigate(a, new NavigationId(1), "http://example.test/a/start"), Token);
        await connection.SendAsync(new Navigate(b, new NavigationId(2), "http://example.test/b"), Token);
        await connection.SendAsync(new Navigate(direct, new NavigationId(3), "http://example.test/direct"), Token);
        await WaitForCompleteAsync(connection, a, b, direct);

        // Page a: the document, its redirect target and the linked style sheet, all through proxy a.
        Assert.Equal(["proxy-a.test"], transport.ProxiesOf("/a/"));
        Assert.Equal(3, transport.Requests.Count(r => r.Url.Contains("/a/", StringComparison.Ordinal)));
        Assert.Equal(["proxy-b.test"], transport.ProxiesOf("/b"));
        Assert.Equal(["direct"], transport.ProxiesOf("/direct"));
        var first = transport.Requests.First(r => r.Url.Contains("/a/", StringComparison.Ordinal)).Proxy!;
        Assert.Equal(("user", "secret"), (first.User, first.Password));
    }

    [Fact]
    public async Task SetProxy_applies_from_the_next_navigation_on()
    {
        var transport = new Recording();
        await using var connection = InProcessEngine.Start(Services(transport));
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 100, 100, 1), Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "http://example.test/first"), Token);
        await WaitForCompleteAsync(connection, page);

        await connection.SendAsync(new SetProxy(page, ProxyB), Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(2), "http://example.test/second"), Token);
        await WaitForCompleteAsync(connection, page);
        await connection.SendAsync(new SetProxy(page, null), Token);
        await connection.SendAsync(new Reload(page, new NavigationId(3)), Token);
        await WaitForCompleteAsync(connection, page);

        Assert.Equal(["direct"], transport.ProxiesOf("/first"));
        Assert.Equal(["proxy-b.test", "direct"], transport.Requests.Where(r => r.Url.Contains("/second", StringComparison.Ordinal))
            .Select(r => r.Proxy?.Host ?? "direct").Distinct());
    }

    [Fact]
    public async Task A_failing_proxy_fails_the_navigation_with_connection_failed()
    {
        var services = Services(new Recording()) with { Http = new FailingProxy() };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 100, 100, 1, ProxyA), Token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "http://example.test/"), Token);

        NavigationFailed? failed = null;
        await foreach (var message in connection.ReadMessagesAsync(Token))
        {
            Assert.IsNotType<EngineFault>(message);
            if (message is NavigationFailed navigationFailed)
            {
                failed = navigationFailed;
                break;
            }
        }

        Assert.Equal(NavigationError.ConnectionFailed, failed!.Error);
    }

    private static EngineServices Services(IHttpTransport transport) => Fakes.Services() with
    {
        Http = transport,
        Html = new LinkingParser(),
        CssParser = new EmptyCssParser(),
    };

    /// <summary>Reads messages, acknowledging frames, until every page reported Complete.</summary>
    private static async Task WaitForCompleteAsync(IEngineConnection connection, params PageId[] pages)
    {
        var pending = pages.ToHashSet();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            Assert.IsNotType<NavigationFailed>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), Token);
            }

            if (message is LoadStateChanged { State: LoadState.Complete } && pending.Remove(message.Page) && pending.Count == 0)
            {
                return;
            }
        }
    }

    /// <summary>Records every request with its proxy; ".../start" redirects to ".../target", ".css" answers a style sheet.</summary>
    private sealed class Recording : IHttpTransport
    {
        private readonly ConcurrentQueue<(string Url, ProxyRoute? Proxy)> _requests = new();

        public IReadOnlyList<(string Url, ProxyRoute? Proxy)> Requests => [.. _requests];

        public IEnumerable<string> ProxiesOf(string path) =>
            Requests.Where(r => r.Url.Contains(path, StringComparison.Ordinal)).Select(r => r.Proxy?.Host ?? "direct").Distinct();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            _requests.Enqueue((request.Url.Href, request.Proxy));
            var headers = new HeaderList();
            var redirect = request.Url.Path.EndsWith("/start", StringComparison.Ordinal);
            if (redirect)
            {
                headers.Add("Location", "target");
            }

            headers.Add("Content-Type", request.Url.Path.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "text/html");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = redirect ? 302 : 200,
                StatusText = redirect ? "Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream("<p>done"u8.ToArray()),
            });
        }
    }

    private sealed class FailingProxy : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) =>
            throw new NetException(NetErrorKind.ConnectionRefused, $"The proxy {request.Proxy?.Host} refused the connection.");
    }

    /// <summary>Parses anything into a document whose head links "site.css" relative to the document.</summary>
    private sealed class LinkingParser : IHtmlParser
    {
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
        {
            var document = new Document(options.DocumentUrl);
            var html = document.AppendChild(document.CreateElement("html"));
            var head = html.AppendChild(document.CreateElement("head"));
            var link = document.CreateElement("link");
            link.SetAttribute("rel", "stylesheet");
            link.SetAttribute("href", "site.css");
            head.AppendChild(link);
            html.AppendChild(document.CreateElement("body"));
            return new HtmlParseResult(document, "UTF-8", EncodingConfidence.Irrelevant);
        }

        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) =>
            throw new NotSupportedException();
    }

    private sealed class EmptyCssParser : ICssParser
    {
        public StyleSheet ParseStyleSheet(string text, in CssParseOptions options) => new([], options.BaseUrl, options.Origin);

        public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options) => new([]);

        public SelectorList? ParseSelector(string text) => null;
    }
}
