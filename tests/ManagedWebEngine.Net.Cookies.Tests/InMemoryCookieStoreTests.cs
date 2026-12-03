using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cookies.Tests;

public sealed class InMemoryCookieStoreTests
{
    [Fact]
    public void Keeps_at_most_50_cookies_per_domain_and_drops_the_least_recently_used()
    {
        var clock = new TestClock();
        var store = new InMemoryCookieStore(clock);
        Set(store, "https://www.example.com/", "keep=1; Domain=example.com");
        for (var i = 0; i < InMemoryCookieStore.MaxCookiesPerDomain; i++)
        {
            // Reading "keep" (the only cookie of www) makes it recently used, so the oldest of the others goes first.
            clock.Advance();
            store.GetCookies(Url("https://www.example.com/"), CookieContext.Navigation);
            clock.Advance();
            Set(store, "https://example.com/", $"c{i}=1");
        }

        var names = store.GetCookies(Url("https://www.example.com/"), CookieContext.Navigation).Select(c => c.Name).ToList();
        var all = store.GetCookies(Url("https://example.com/"), CookieContext.Navigation).Select(c => c.Name).ToList();

        Assert.Equal(["keep"], names);
        Assert.Equal(InMemoryCookieStore.MaxCookiesPerDomain, all.Count);
        Assert.DoesNotContain("c0", all);
        Assert.Contains("keep", all);
    }

    [Fact]
    public void Keeps_at_most_3000_cookies_in_total()
    {
        var store = new InMemoryCookieStore();
        for (var site = 0; site <= InMemoryCookieStore.MaxCookies / 10; site++)
        {
            var lines = Enumerable.Range(0, 10).Select(i => $"c{i}=1").ToArray();
            Set(store, $"https://site{site}.com/", lines);
        }

        Assert.Empty(store.GetCookies(Url("https://site0.com/"), CookieContext.Navigation));
        Assert.Equal(10, store.GetCookies(Url($"https://site{InMemoryCookieStore.MaxCookies / 10}.com/"), CookieContext.Navigation).Count);
    }

    [Fact]
    public void Expires_and_max_age_are_capped_at_400_days()
    {
        var store = new InMemoryCookieStore();
        var before = DateTimeOffset.UtcNow;

        Set(store, "https://example.com/", "a=1; Max-Age=999999999", "b=1; Expires=Fri, 01 Jan 2100 00:00:00 GMT");

        Assert.All(store.GetCookies(Url("https://example.com/"), CookieContext.Navigation),
            cookie => Assert.InRange(cookie.Expires!.Value, before.AddDays(399), DateTimeOffset.UtcNow.AddDays(400)));
    }

    [Fact]
    public void Ip_hosts_get_no_subdomain_cookies_and_localhost_is_its_own_site()
    {
        var store = new InMemoryCookieStore();

        Set(store, "http://127.0.0.1/", "ip=1; Domain=0.0.1", "exact=1; Domain=127.0.0.1");
        Set(store, "http://localhost:5000/", "local=1; Domain=localhost");

        Assert.Equal(["exact"], store.GetCookies(Url("http://127.0.0.1/"), CookieContext.Navigation).Select(c => c.Name));
        var local = Assert.Single(store.GetCookies(Url("http://localhost:5000/"), CookieContext.Navigation));
        Assert.True(local.HostOnly);
        Assert.Equal(["local"], store.GetCookies(Url("http://localhost/x"),
            CookieContext.Subresource(Url("http://localhost:5000/"))).Select(c => c.Name));
    }

    [Theory]
    [InlineData("www.example.com", "example.com")]
    [InlineData("a.b.example.co.uk", "example.co.uk")]
    [InlineData("example.test", "example.test")]
    [InlineData("user.github.io", "user.github.io")]
    [InlineData("co.uk", null)]
    [InlineData("localhost", null)]
    [InlineData("10.0.0.1", null)]
    public void Registrable_domain_from_the_built_in_suffix_list(string host, string? expected) =>
        Assert.Equal(expected, PublicSuffixes.RegistrableDomain(host));

    [Theory]
    [InlineData("https://www.example.com/a", "https://example.com")]
    [InlineData("https://shop.example.co.uk:8443/", "https://example.co.uk")]
    [InlineData("http://www.example.com/", "http://example.com")]
    [InlineData("https://alice.github.io/", "https://alice.github.io")]
    [InlineData("http://localhost:8080/", "http://localhost")]
    [InlineData("http://127.0.0.1:8080/", "http://127.0.0.1")]
    [InlineData("https://WWW.Example.COM/", "https://example.com")]
    public void Site_is_the_scheme_and_the_registrable_domain_or_the_whole_host(string url, string expected)
    {
        Assert.True(Primitives.Url.TryParse(url, null, out var parsed));
        Assert.Equal(expected, PublicSuffixes.Site(parsed!));
    }

    private static void Set(InMemoryCookieStore store, string url, params string[] lines)
    {
        var headers = new HeaderList();
        foreach (var line in lines)
        {
            headers.Add("Set-Cookie", line);
        }

        store.SetCookies(Url(url), headers, CookieContext.Navigation);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

        public void Advance() => _now += TimeSpan.FromSeconds(1);

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static Url Url(string href) => Primitives.Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);
}
