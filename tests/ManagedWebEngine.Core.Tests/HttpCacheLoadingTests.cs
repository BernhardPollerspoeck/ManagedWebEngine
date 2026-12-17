using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Loading through the HTTP cache (design section 9.7): repeated loads come from the cache, a reload revalidates.</summary>
public sealed class HttpCacheLoadingTests
{
    private const string PageUrl = "https://example.test/";
    private const string SheetUrl = "https://example.test/site.css";

    [Fact]
    public async Task Loading_a_page_twice_fetches_its_style_sheet_once_and_a_reload_sends_conditional_requests()
    {
        var transport = new ValidatingTransport();
        var services = Fakes.Services() with
        {
            Http = transport,
            HttpCache = new MemoryHttpCache(),
            Html = new LinkingParser(),
            CssParser = new EmptyCssParser(),
        };
        await using var connection = InProcessEngine.Start(services);
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);

        await connection.SendAsync(new Navigate(page, new NavigationId(1), PageUrl), TestContext.Current.CancellationToken);
        await ReadUntilCompleteAsync(connection, page, new NavigationId(1));
        await connection.SendAsync(new Navigate(page, new NavigationId(2), PageUrl), TestContext.Current.CancellationToken);
        await ReadUntilCompleteAsync(connection, page, new NavigationId(2));

        Assert.Single(transport.Requests, r => r.Url == SheetUrl);

        await connection.SendAsync(new Reload(page, new NavigationId(3)), TestContext.Current.CancellationToken);
        await ReadUntilCompleteAsync(connection, page, new NavigationId(3));

        var sheetRequests = transport.Requests.Where(r => r.Url == SheetUrl).ToList();
        Assert.Equal(2, sheetRequests.Count);
        Assert.Equal(("\"sheet\"", "max-age=0"), (sheetRequests[1].IfNoneMatch, sheetRequests[1].CacheControl));
        var reloaded = transport.Requests.Last(r => r.Url == PageUrl);
        Assert.Equal(("\"page\"", "max-age=0"), (reloaded.IfNoneMatch, reloaded.CacheControl));
    }

    [Fact]
    public async Task A_style_sheet_cached_on_disk_is_loaded_from_there_after_the_engine_restarts_under_the_pages_partition()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-engine-cache-").FullName;
        var transport = new ValidatingTransport();
        try
        {
            // Two engine lifetimes on one cache folder (#1431): the second start fetches only the page, which has no freshness.
            for (var start = 0; start < 2; start++)
            {
                using var cache = new FileHttpCache(folder);
                var services = Fakes.Services() with
                {
                    Http = transport,
                    HttpCache = cache,
                    Html = new LinkingParser(),
                    CssParser = new EmptyCssParser(),
                };
                await using var connection = InProcessEngine.Start(services);
                var page = new PageId(1);
                await connection.SendAsync(new CreatePage(page, 800, 600, 1), TestContext.Current.CancellationToken);
                await connection.SendAsync(new Navigate(page, new NavigationId(1), PageUrl), TestContext.Current.CancellationToken);
                await ReadUntilCompleteAsync(connection, page, new NavigationId(1));
            }

            var sheet = Assert.Single(transport.Requests, r => r.Url == SheetUrl);
            Assert.Equal(2, transport.Requests.Count(r => r.Url == PageUrl));
            // The sheet was cached for the page's top-level site and requested by the page itself.
            Assert.Equal(("https://example.test", "https://example.test"), (sheet.TopLevelSite, sheet.FrameSite));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task ReadUntilCompleteAsync(IEngineConnection connection, PageId page, NavigationId navigation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            Assert.IsNotType<EngineFault>(message);
            Assert.IsNotType<NavigationFailed>(message);
            if (message is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
            }

            if (message is LoadStateChanged { State: LoadState.Complete } complete && complete.Navigation == navigation)
            {
                return;
            }
        }
    }

    private sealed record Sent(string Url, string? IfNoneMatch, string? CacheControl, string? TopLevelSite = null, string? FrameSite = null);

    /// <summary>The page (ETag, no freshness) and its style sheet (ETag, fresh for an hour); answers a matching If-None-Match with 304.</summary>
    private sealed class ValidatingTransport : IHttpTransport
    {
        private readonly Lock _lock = new();
        private readonly List<Sent> _requests = [];

        public IReadOnlyList<Sent> Requests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _requests];
                }
            }
        }

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var ifNoneMatch = request.Headers.Get("If-None-Match");
            lock (_lock)
            {
                _requests.Add(new Sent(request.Url.Href, ifNoneMatch, request.Headers.Get("Cache-Control"), request.TopLevelSite, request.FrameSite));
            }

            var isSheet = request.Url.Href == SheetUrl;
            var etag = isSheet ? "\"sheet\"" : "\"page\"";
            var headers = new HeaderList();
            headers.Add("ETag", etag);
            if (isSheet)
            {
                headers.Add("Cache-Control", "max-age=3600");
            }

            var notModified = ifNoneMatch == etag;
            if (!notModified)
            {
                headers.Add("Content-Type", isSheet ? "text/css" : "text/html");
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = notModified ? 304 : 200,
                StatusText = notModified ? "Not Modified" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(notModified ? [] : isSheet ? "p { }"u8.ToArray() : "<p>page"u8.ToArray()),
            });
        }
    }

    /// <summary>Parses anything into a document whose head links the style sheet.</summary>
    private sealed class LinkingParser : IHtmlParser
    {
        public HtmlParseResult ParseDocument(ReadOnlySpan<byte> bytes, in HtmlParseOptions options)
        {
            var document = new Document(options.DocumentUrl);
            var html = document.AppendChild(document.CreateElement("html"));
            var head = html.AppendChild(document.CreateElement("head"));
            var link = document.CreateElement("link");
            link.SetAttribute("rel", "stylesheet");
            link.SetAttribute("href", SheetUrl);
            head.AppendChild(link);
            html.AppendChild(document.CreateElement("body"));
            return new HtmlParseResult(document, "UTF-8", EncodingConfidence.Irrelevant);
        }

        public IReadOnlyList<Node> ParseFragment(string markup, Element context, in HtmlParseOptions options) => throw new NotSupportedException();
    }

    private sealed class EmptyCssParser : ICssParser
    {
        public StyleSheet ParseStyleSheet(string text, in CssParseOptions options) => new([], options.BaseUrl, options.Origin);

        public DeclarationBlock ParseDeclarations(string text, in CssParseOptions options) => new([]);

        public SelectorList? ParseSelector(string text) => null;
    }
}
