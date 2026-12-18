using System.Globalization;
using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// The contract of <see cref="IHttpCache"/> (design section 9.7, RFC 9111 subset): freshness from Cache-Control, Expires,
/// Date, Age and the Last-Modified heuristic; revalidation with ETag and Last-Modified; no-store, Vary and the size limit.
/// </summary>
public abstract class HttpCacheContract
{
    private const string PageUrl = "https://example.test/site.css";

    private readonly ManualClock _clock = new();

    protected abstract IHttpCache CreateCache(TimeProvider clock, long maxBytes);

    private IHttpCache CreateCache(long maxBytes = 1024 * 1024) => CreateCache(_clock, maxBytes);

    [Fact]
    public void A_response_within_max_age_is_a_fresh_hit()
    {
        var cache = CreateCache();

        Assert.True(Store(cache, Request(), Response(200, "body", ("Cache-Control", "max-age=60"))));
        _clock.Advance(TimeSpan.FromSeconds(59));
        var hit = cache.Lookup(Request());

        Assert.NotNull(hit);
        Assert.True(hit.IsFresh);
        Assert.Equal((200, "body"), (hit.Status, Encoding.UTF8.GetString(hit.Body)));
        Assert.Equal(PageUrl, hit.Url.Href);
    }

    [Fact]
    public void An_unknown_url_is_a_miss()
    {
        var cache = CreateCache();
        Store(cache, Request(), Response(200, "body", ("Cache-Control", "max-age=60")));

        Assert.Null(cache.Lookup(Request("https://example.test/other.css")));
    }

    [Fact]
    public void A_stale_response_is_revalidated_with_its_etag_and_a_304_keeps_the_body_with_updated_headers()
    {
        var cache = CreateCache();
        Store(cache, Request(), Response(200, "body", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""), ("X-Version", "1")));
        _clock.Advance(TimeSpan.FromSeconds(61));

        var stale = cache.Lookup(Request());
        Assert.NotNull(stale);
        Assert.False(stale.IsFresh);
        var conditional = Request();
        cache.AddConditionalHeaders(stale, conditional.Headers);
        Assert.Equal("\"v1\"", conditional.Headers.Get("If-None-Match"));

        var freshened = cache.Freshen(conditional, stale, Response(304, "", ("Cache-Control", "max-age=60"), ("X-Version", "2")).Response);
        var again = cache.Lookup(Request());

        Assert.Equal((200, "body", "2"), (freshened.Status, Encoding.UTF8.GetString(freshened.Body), freshened.Headers.Get("X-Version")));
        Assert.NotNull(again);
        Assert.True(again.IsFresh);
        Assert.Equal(("body", "2", "\"v1\""), (Encoding.UTF8.GetString(again.Body), again.Headers.Get("X-Version"), again.Headers.Get("ETag")));
    }

    [Fact]
    public void A_stale_response_revalidated_with_a_200_is_replaced()
    {
        var cache = CreateCache();
        Store(cache, Request(), Response(200, "old", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\"")));
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.False(cache.Lookup(Request())!.IsFresh);

        Store(cache, Request(), Response(200, "new", ("Cache-Control", "max-age=60"), ("ETag", "\"v2\"")));
        var hit = cache.Lookup(Request());

        Assert.NotNull(hit);
        Assert.True(hit.IsFresh);
        Assert.Equal(("new", "\"v2\""), (Encoding.UTF8.GetString(hit.Body), hit.Headers.Get("ETag")));
    }

    [Fact]
    public void Last_modified_is_sent_as_if_modified_since()
    {
        var cache = CreateCache();
        var lastModified = HttpDate(_clock.GetUtcNow() - TimeSpan.FromDays(1));
        Store(cache, Request(), Response(200, "body", ("Cache-Control", "no-cache"), ("Last-Modified", lastModified)));

        var stale = cache.Lookup(Request());
        var headers = new HeaderList();
        cache.AddConditionalHeaders(stale!, headers);

        Assert.False(stale!.IsFresh);
        Assert.Equal(lastModified, headers.Get("If-Modified-Since"));
        Assert.Null(headers.Get("If-None-Match"));
    }

    [Fact]
    public void No_store_in_the_response_or_the_request_keeps_the_response_out()
    {
        var cache = CreateCache();

        Assert.False(Store(cache, Request(), Response(200, "secret", ("Cache-Control", "no-store, max-age=60"))));
        Assert.Null(cache.Lookup(Request()));

        Assert.False(Store(cache, Request(headers: ("Cache-Control", "no-store")), Response(200, "body", ("Cache-Control", "max-age=60"))));
        Assert.Null(cache.Lookup(Request()));

        Store(cache, Request(), Response(200, "body", ("Cache-Control", "max-age=60")));
        Assert.Null(cache.Lookup(Request(headers: ("Cache-Control", "no-store"))));
    }

    [Fact]
    public void No_cache_and_a_request_max_age_of_zero_make_a_stored_response_stale()
    {
        var cache = CreateCache();
        Store(cache, Request("https://example.test/a"), Response(200, "a", ("Cache-Control", "no-cache"), ("ETag", "\"a\"")));
        Store(cache, Request("https://example.test/b"), Response(200, "b", ("Cache-Control", "max-age=60")));

        Assert.False(cache.Lookup(Request("https://example.test/a"))!.IsFresh);
        Assert.False(cache.Lookup(Request("https://example.test/b", ("Cache-Control", "max-age=0")))!.IsFresh);
        Assert.False(cache.Lookup(Request("https://example.test/b", ("Cache-Control", "no-cache")))!.IsFresh);
        Assert.True(cache.Lookup(Request("https://example.test/b"))!.IsFresh);
    }

    [Fact]
    public void Vary_matches_on_the_request_headers_and_vary_star_is_not_stored()
    {
        var cache = CreateCache();
        Store(cache, Request(headers: ("Accept-Language", "de")), Response(200, "deutsch", ("Cache-Control", "max-age=60"),
            ("Vary", "Accept-Language")));

        Assert.Equal("deutsch", Encoding.UTF8.GetString(cache.Lookup(Request(headers: ("Accept-Language", "de")))!.Body));
        Assert.Null(cache.Lookup(Request(headers: ("Accept-Language", "en"))));
        Assert.Null(cache.Lookup(Request()));

        Assert.False(Store(cache, Request("https://example.test/star"), Response(200, "any", ("Cache-Control", "max-age=60"), ("Vary", "*"))));
        Assert.Null(cache.Lookup(Request("https://example.test/star")));
    }

    [Fact]
    public void The_least_recently_used_response_goes_when_the_size_limit_is_reached()
    {
        var cache = CreateCache(maxBytes: 2500);
        var body = new string('x', 1000);
        Store(cache, Request("https://example.test/a"), Response(200, body, ("Cache-Control", "max-age=60")));
        Store(cache, Request("https://example.test/b"), Response(200, body, ("Cache-Control", "max-age=60")));
        Assert.NotNull(cache.Lookup(Request("https://example.test/a")));

        Store(cache, Request("https://example.test/c"), Response(200, body, ("Cache-Control", "max-age=60")));

        Assert.NotNull(cache.Lookup(Request("https://example.test/a")));
        Assert.Null(cache.Lookup(Request("https://example.test/b")));
        Assert.NotNull(cache.Lookup(Request("https://example.test/c")));
    }

    [Fact]
    public void A_response_larger_than_the_limit_is_not_stored()
    {
        var cache = CreateCache(maxBytes: 500);

        Assert.False(Store(cache, Request(), Response(200, new string('x', 1000), ("Cache-Control", "max-age=60"))));
        Assert.Null(cache.Lookup(Request()));
    }

    [Fact]
    public void Without_explicit_freshness_ten_percent_of_the_time_since_last_modified_is_fresh()
    {
        var cache = CreateCache();
        var now = _clock.GetUtcNow();
        Store(cache, Request(), Response(200, "body", ("Date", HttpDate(now)), ("Last-Modified", HttpDate(now - TimeSpan.FromDays(10)))));

        _clock.Advance(TimeSpan.FromHours(23));
        Assert.True(cache.Lookup(Request())!.IsFresh);
        _clock.Advance(TimeSpan.FromHours(2));
        Assert.False(cache.Lookup(Request())!.IsFresh);
    }

    [Fact]
    public void Expires_counts_from_date_and_age_counts_against_max_age()
    {
        var cache = CreateCache();
        var now = _clock.GetUtcNow();
        Store(cache, Request("https://example.test/expires"),
            Response(200, "e", ("Date", HttpDate(now)), ("Expires", HttpDate(now + TimeSpan.FromSeconds(100)))));
        Store(cache, Request("https://example.test/age"), Response(200, "a", ("Cache-Control", "max-age=100"), ("Age", "90")));
        Store(cache, Request("https://example.test/expired"), Response(200, "x", ("Expires", "0"), ("ETag", "\"x\"")));

        _clock.Advance(TimeSpan.FromSeconds(11));

        Assert.True(cache.Lookup(Request("https://example.test/expires"))!.IsFresh);
        Assert.False(cache.Lookup(Request("https://example.test/age"))!.IsFresh);
        Assert.False(cache.Lookup(Request("https://example.test/expired"))!.IsFresh);
        _clock.Advance(TimeSpan.FromSeconds(90));
        Assert.False(cache.Lookup(Request("https://example.test/expires"))!.IsFresh);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(203, true)]
    [InlineData(204, true)]
    [InlineData(300, true)]
    [InlineData(301, true)]
    [InlineData(404, true)]
    [InlineData(410, true)]
    [InlineData(302, false)]
    [InlineData(500, false)]
    public void Only_listed_statuses_are_stored(int status, bool stored)
    {
        var cache = CreateCache();

        Assert.Equal(stored, Store(cache, Request(), Response(status, "", ("Cache-Control", "max-age=60"))));
        Assert.Equal(stored, cache.Lookup(Request()) is not null);
    }

    [Fact]
    public void Only_get_requests_are_stored_and_looked_up()
    {
        var cache = CreateCache();
        var post = new HttpRequest(ParseUrl(PageUrl), "POST", new HeaderList());

        Assert.False(Store(cache, post, Response(200, "posted", ("Cache-Control", "max-age=60"))));
        Store(cache, Request(), Response(200, "body", ("Cache-Control", "max-age=60")));
        Assert.Null(cache.Lookup(post));
    }

    [Fact]
    public void The_fragment_is_not_part_of_the_key()
    {
        var cache = CreateCache();
        Store(cache, Request(PageUrl + "#one"), Response(200, "body", ("Cache-Control", "max-age=60")));

        Assert.NotNull(cache.Lookup(Request(PageUrl + "#two")));
    }

    [Fact]
    public void A_response_cached_under_one_top_level_site_is_not_served_to_another()
    {
        var cache = CreateCache();
        var forA = Request() with { TopLevelSite = "https://a.test", FrameSite = "https://a.test" };
        var forB = Request() with { TopLevelSite = "https://b.test", FrameSite = "https://b.test" };
        Store(cache, forA, Response(200, "body", ("Cache-Control", "max-age=60")));

        Assert.Null(cache.Lookup(forB));
        Assert.Null(cache.Lookup(forA with { FrameSite = "https://b.test" }));
        Assert.NotNull(cache.Lookup(Request() with { TopLevelSite = "https://a.test", FrameSite = "https://a.test" }));
    }

    [Fact]
    public void Clear_removes_one_sites_responses_or_all()
    {
        var cache = CreateCache();
        Store(cache, Request(), Response(200, "css", ("Cache-Control", "max-age=60")));
        Store(cache, Request("https://other.test/a.js"), Response(200, "js", ("Cache-Control", "max-age=60")));
        Store(cache, Request("https://cdn.test/b.js") with { TopLevelSite = "https://example.test" }, Response(200, "js", ("Cache-Control", "max-age=60")));
        Store(cache, Request("http://example.test/plain.css"), Response(200, "css", ("Cache-Control", "max-age=60")));

        // One site over both schemes.
        cache.Clear("https://example.test");
        Assert.Null(cache.Lookup(Request("http://example.test/plain.css")));

        Assert.Null(cache.Lookup(Request()));
        Assert.Null(cache.Lookup(Request("https://cdn.test/b.js") with { TopLevelSite = "https://example.test" }));
        Assert.NotNull(cache.Lookup(Request("https://other.test/a.js")));
        cache.Clear();
        Assert.Null(cache.Lookup(Request("https://other.test/a.js")));
    }

    private static bool Store(IHttpCache cache, HttpRequest request, (HttpResponse Response, byte[] Body) response) =>
        cache.Store(request, response.Response, response.Body);

    private static HttpRequest Request(params (string Name, string Value)[] headers) => Request(PageUrl, headers);

    private static HttpRequest Request(string url, params (string Name, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (name, value) in headers)
        {
            list.Add(name, value);
        }

        return new HttpRequest(ParseUrl(url), "GET", list);
    }

    private static (HttpResponse Response, byte[] Body) Response(int status, string body, params (string Name, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (name, value) in headers)
        {
            list.Add(name, value);
        }

        var bytes = Encoding.UTF8.GetBytes(body);
        return (new HttpResponse
        {
            Url = ParseUrl(PageUrl),
            Status = status,
            StatusText = "Status",
            Headers = list,
            Protocol = HttpProtocol.Http11,
            Body = new MemoryStream(bytes),
        }, bytes);
    }

    private static Url ParseUrl(string href) => Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);

    private static string HttpDate(DateTimeOffset time) => time.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}

public sealed class MemoryHttpCacheContract : HttpCacheContract
{
    protected override IHttpCache CreateCache(TimeProvider clock, long maxBytes) =>
        new ManagedWebEngine.Net.Cache.MemoryHttpCache(maxBytes, clock);
}

public sealed class FileHttpCacheContract : HttpCacheContract, IDisposable
{
    private readonly List<ManagedWebEngine.Net.Cache.FileHttpCache> _caches = [];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mwe-cache-contract-" + Guid.NewGuid().ToString("N"));

    protected override IHttpCache CreateCache(TimeProvider clock, long maxBytes)
    {
        var cache = new ManagedWebEngine.Net.Cache.FileHttpCache(Path.Combine(_root, _caches.Count.ToString(CultureInfo.InvariantCulture)), maxBytes, clock);
        _caches.Add(cache);
        return cache;
    }

    public void Dispose()
    {
        foreach (var cache in _caches)
        {
            cache.Dispose();
        }

        Directory.Delete(_root, recursive: true);
    }
}
