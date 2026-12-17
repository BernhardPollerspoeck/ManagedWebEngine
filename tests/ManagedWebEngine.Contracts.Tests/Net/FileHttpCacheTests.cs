using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cache;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// The HTTP cache on disk (#1431) beyond the cache contract: what survives a restart, what never reaches the disk, the size
/// limit, damaged files and the one-engine-per-folder lock.
/// </summary>
public sealed class FileHttpCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "mwe-file-cache-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void A_cached_response_is_served_from_disk_after_a_restart()
    {
        using (var cache = new FileHttpCache(_folder))
        {
            Assert.True(Store(cache, "https://example.test/app.js", "console.log(1)", ("Cache-Control", "max-age=600"), ("Content-Type", "text/javascript")));
        }

        using var reopened = new FileHttpCache(_folder);
        var hit = reopened.Lookup(Request("https://example.test/app.js"));

        Assert.NotNull(hit);
        Assert.True(hit.IsFresh);
        Assert.Equal((200, "console.log(1)", "text/javascript"), (hit.Status, Encoding.UTF8.GetString(hit.Body), hit.Headers.Get("Content-Type")));
        Assert.Single(Directory.GetFiles(Path.Combine(_folder, "bodies")));
    }

    [Fact]
    public async Task A_no_store_response_is_never_written()
    {
        using var cache = new FileHttpCache(_folder);

        Assert.False(Store(cache, "https://example.test/secret", "token", ("Cache-Control", "no-store, max-age=600")));
        Assert.False(cache.Store(Request("https://example.test/secret", ("Cache-Control", "no-store")),
            Response("https://example.test/secret", 200, "token", ("Cache-Control", "max-age=600")), Encoding.UTF8.GetBytes("token")));
        await cache.WhenBodiesWrittenAsync();
        cache.Flush();

        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "bodies")));
        Assert.DoesNotContain("secret", File.ReadAllText(Path.Combine(_folder, "index.json")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_revalidation_with_304_updates_the_entry_on_disk()
    {
        var clock = new ManualClock();
        using (var cache = new FileHttpCache(_folder, clock: clock))
        {
            Store(cache, "https://example.test/site.css", "body", ("Cache-Control", "max-age=60"), ("ETag", "\"v1\""), ("X-Version", "1"));
            clock.Advance(TimeSpan.FromSeconds(61));
            var stale = cache.Lookup(Request("https://example.test/site.css"));
            Assert.NotNull(stale);
            Assert.False(stale.IsFresh);
            var conditional = Request("https://example.test/site.css");
            cache.AddConditionalHeaders(stale, conditional.Headers);
            Assert.Equal("\"v1\"", conditional.Headers.Get("If-None-Match"));
            cache.Freshen(conditional, stale, Response("https://example.test/site.css", 304, "", ("Cache-Control", "max-age=60"), ("X-Version", "2")));
        }

        using var reopened = new FileHttpCache(_folder, clock: clock);
        var hit = reopened.Lookup(Request("https://example.test/site.css"));

        Assert.NotNull(hit);
        Assert.True(hit.IsFresh);
        Assert.Equal(("body", "2", "\"v1\""), (Encoding.UTF8.GetString(hit.Body), hit.Headers.Get("X-Version"), hit.Headers.Get("ETag")));
    }

    [Fact]
    public void The_size_limit_evicts_the_least_recently_used_also_after_a_restart()
    {
        var body = new string('x', 400);
        using (var cache = new FileHttpCache(_folder, maxBytes: 1500))
        {
            Store(cache, "https://example.test/a", body, ("Cache-Control", "max-age=600"));
            Store(cache, "https://example.test/b", body, ("Cache-Control", "max-age=600"));
            Store(cache, "https://example.test/c", body, ("Cache-Control", "max-age=600"));
            // a is used again, so b is the least recently used when d needs room.
            Assert.NotNull(cache.Lookup(Request("https://example.test/a")));
            Store(cache, "https://example.test/d", body, ("Cache-Control", "max-age=600"));

            Assert.Null(cache.Lookup(Request("https://example.test/b")));
            Assert.True(cache.SizeInBytes <= 1500);
        }

        using var reopened = new FileHttpCache(_folder, maxBytes: 1500);
        Assert.NotNull(reopened.Lookup(Request("https://example.test/a")));
        Assert.Null(reopened.Lookup(Request("https://example.test/b")));
        Assert.NotNull(reopened.Lookup(Request("https://example.test/d")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_folder, "bodies")).Length);
    }

    [Fact]
    public void A_damaged_index_is_moved_aside_and_the_cache_starts_empty()
    {
        using (var cache = new FileHttpCache(_folder))
        {
            Store(cache, "https://example.test/a", "body", ("Cache-Control", "max-age=600"));
        }

        File.WriteAllText(Path.Combine(_folder, "index.json"), "{\"version\":1,\"entries\":[{\"key\":");

        using var reopened = new FileHttpCache(_folder);
        Assert.Null(reopened.Lookup(Request("https://example.test/a")));
        Assert.Single(Directory.GetFiles(_folder, "index.json.damaged-*"));
        // The bodies the damaged index named are deleted.
        Assert.Empty(Directory.GetFiles(Path.Combine(_folder, "bodies")));
        Assert.True(Store(reopened, "https://example.test/a", "again", ("Cache-Control", "max-age=600")));
        Assert.Equal("again", Encoding.UTF8.GetString(reopened.Lookup(Request("https://example.test/a"))!.Body));
    }

    [Fact]
    public void A_damaged_body_is_dropped_and_never_served()
    {
        using (var cache = new FileHttpCache(_folder))
        {
            Store(cache, "https://example.test/a", "the original body", ("Cache-Control", "max-age=600"));
            Store(cache, "https://example.test/b", "another body", ("Cache-Control", "max-age=600"));
        }

        var bodies = Directory.GetFiles(Path.Combine(_folder, "bodies"));
        var torn = bodies.Single(path => File.ReadAllText(path) == "the original body");
        // The same length, other bytes: only the hash tells.
        File.WriteAllText(torn, "the changed  body");
        File.Delete(bodies.Single(path => path != torn));

        using var reopened = new FileHttpCache(_folder);
        Assert.Null(reopened.Lookup(Request("https://example.test/a")));
        Assert.Null(reopened.Lookup(Request("https://example.test/b")));
        Assert.Equal(0, reopened.SizeInBytes);
    }

    [Fact]
    public void A_second_engine_on_the_same_folder_falls_back_to_memory()
    {
        using var first = new FileHttpCache(_folder);

        Assert.Throws<IOException>(() => new FileHttpCache(_folder));
        var second = FileHttpCache.OpenOrInMemory(_folder);

        Assert.IsType<MemoryHttpCache>(second);
        Assert.True(Store(second, "https://example.test/a", "body", ("Cache-Control", "max-age=600")));
        Assert.Null(first.Lookup(Request("https://example.test/a")));
    }

    [Fact]
    public void The_partition_is_kept_across_a_restart()
    {
        using (var cache = new FileHttpCache(_folder))
        {
            cache.Store(Request("https://cdn.test/lib.js") with { TopLevelSite = "https://a.test", FrameSite = "https://a.test" },
                Response("https://cdn.test/lib.js", 200, "lib", ("Cache-Control", "max-age=600")), Encoding.UTF8.GetBytes("lib"));
        }

        using var reopened = new FileHttpCache(_folder);
        Assert.Null(reopened.Lookup(Request("https://cdn.test/lib.js") with { TopLevelSite = "https://b.test", FrameSite = "https://b.test" }));
        Assert.NotNull(reopened.Lookup(Request("https://cdn.test/lib.js") with { TopLevelSite = "https://a.test", FrameSite = "https://a.test" }));
    }

    private static bool Store(IHttpCache cache, string url, string body, params (string Name, string Value)[] headers) =>
        cache.Store(Request(url), Response(url, 200, body, headers), Encoding.UTF8.GetBytes(body));

    private static HttpRequest Request(string url, params (string Name, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (name, value) in headers)
        {
            list.Add(name, value);
        }

        return new HttpRequest(ParseUrl(url), "GET", list);
    }

    private static HttpResponse Response(string url, int status, string body, params (string Name, string Value)[] headers)
    {
        var list = new HeaderList();
        foreach (var (name, value) in headers)
        {
            list.Add(name, value);
        }

        return new HttpResponse
        {
            Url = ParseUrl(url),
            Status = status,
            StatusText = "Status",
            Headers = list,
            Protocol = HttpProtocol.Http11,
            Body = new MemoryStream(Encoding.UTF8.GetBytes(body)),
        };
    }

    private static Url ParseUrl(string href) => Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
