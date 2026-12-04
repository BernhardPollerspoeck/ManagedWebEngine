using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>The contract of <see cref="ICookieStore"/> (RFC 6265bis), run against every implementation with a controllable clock.</summary>
public abstract class CookieStoreContract
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(Start);

    protected abstract ICookieStore CreateStore(TimeProvider time);

    [Fact]
    public void Stores_a_cookie_and_sends_it_back_to_the_same_host()
    {
        var store = CreateStore(_clock);

        Set(store, "https://example.com/", "id=42");

        Assert.Equal("id=42", Header(store, "https://example.com/other"));
        Assert.Equal("", Header(store, "https://other.com/"));
        Assert.Equal("", Header(store, "https://sub.example.com/"));
    }

    [Fact]
    public void A_cookie_with_the_same_name_domain_and_path_replaces_the_old_one()
    {
        var store = CreateStore(_clock);

        Set(store, "https://example.com/", "id=1");
        Set(store, "https://example.com/", "id=2");

        Assert.Equal("id=2", Header(store, "https://example.com/"));
    }

    [Fact]
    public void Clear_removes_every_cookie()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "id=1");

        store.Clear();

        Assert.Equal("", Header(store, "https://example.com/"));
    }

    [Fact]
    public void A_cookie_expires_at_its_expires_date_and_a_past_date_deletes_it()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "a=1; Expires=Tue, 01 Dec 2026 13:00:00 GMT", "b=1");

        Assert.Equal("a=1; b=1", Header(store, "https://example.com/"));
        Set(store, "https://example.com/", "b=1; Expires=Thu, 01 Jan 1970 00:00:00 GMT");
        _clock.Advance(TimeSpan.FromHours(2));

        Assert.Equal("", Header(store, "https://example.com/"));
    }

    [Fact]
    public void Max_age_wins_over_expires_in_either_order()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "a=1; Max-Age=60; Expires=Thu, 01 Jan 1970 00:00:00 GMT",
            "b=1; Expires=Fri, 01 Jan 2027 00:00:00 GMT; Max-Age=60", "c=1; Max-Age=0");

        Assert.Equal("a=1; b=1", Header(store, "https://example.com/"));
        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal("", Header(store, "https://example.com/"));
    }

    [Fact]
    public void A_domain_cookie_is_sent_to_subdomains_and_a_foreign_domain_is_rejected()
    {
        var store = CreateStore(_clock);

        Set(store, "https://www.example.com/", "wide=1; Domain=.Example.com", "foreign=1; Domain=other.com", "deeper=1; Domain=a.www.example.com");

        Assert.Equal("wide=1", Header(store, "https://example.com/"));
        Assert.Equal("wide=1", Header(store, "https://shop.example.com/"));
        Assert.Equal("", Header(store, "https://notexample.com/"));
        Assert.Equal("", Header(store, "https://other.com/"));
    }

    [Fact]
    public void A_domain_cookie_on_a_public_suffix_is_rejected()
    {
        var store = CreateStore(_clock);

        Set(store, "https://shop.example.co.uk/", "a=1; Domain=co.uk", "b=1; Domain=uk", "c=1; Domain=example.co.uk");

        Assert.Equal("c=1", Header(store, "https://www.example.co.uk/"));
        Assert.Equal("", Header(store, "https://other.co.uk/"));
    }

    [Fact]
    public void Path_matching_and_the_default_path()
    {
        var store = CreateStore(_clock);

        Set(store, "https://example.com/docs/page.html", "default=1");
        Set(store, "https://example.com/", "api=1; Path=/api", "root=1; Path=/");

        Assert.Equal("default=1; root=1", Header(store, "https://example.com/docs/other"));
        Assert.Equal("api=1; root=1", Header(store, "https://example.com/api/items"));
        Assert.Equal("api=1; root=1", Header(store, "https://example.com/api"));
        Assert.Equal("root=1", Header(store, "https://example.com/apis"));
        Assert.Equal("default=1; root=1", Header(store, "https://example.com/docs"));
        Assert.Equal("root=1", Header(store, "https://example.com/documents"));
    }

    [Fact]
    public void Longer_paths_come_first_then_older_cookies()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "first=1; Path=/");
        _clock.Advance(TimeSpan.FromSeconds(1));
        Set(store, "https://example.com/", "deep=1; Path=/a/b", "second=1; Path=/");

        Assert.Equal(["deep", "first", "second"], store.GetCookies(Url("https://example.com/a/b/c"), CookieContext.Navigation).Select(c => c.Name));
    }

    [Fact]
    public void Secure_cookies_are_not_set_from_http_and_not_sent_over_http()
    {
        var store = CreateStore(_clock);

        Set(store, "http://example.com/", "fromhttp=1; Secure");
        Set(store, "https://example.com/", "secure=1; Secure", "plain=1");

        Assert.Equal("plain=1", Header(store, "http://example.com/"));
        Assert.Equal("secure=1; plain=1", Header(store, "https://example.com/"));
    }

    [Fact]
    public void Http_cannot_overwrite_a_secure_cookie()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "id=secure; Secure");

        Set(store, "http://example.com/", "id=plain");

        Assert.Equal("id=secure", Header(store, "https://example.com/"));
    }

    [Fact]
    public void SameSite_defaults_to_lax_and_unknown_values_are_lax()
    {
        var store = CreateStore(_clock);

        Set(store, "https://example.com/", "a=1", "b=1; SameSite=Bogus", "c=1; SameSite=strict", "d=1; SameSite=None; Secure");

        Assert.Equal([CookieSameSite.Lax, CookieSameSite.Lax, CookieSameSite.Strict, CookieSameSite.None],
            store.GetCookies(Url("https://example.com/"), CookieContext.Navigation).Select(c => c.SameSite));
    }

    [Fact]
    public void SameSite_None_without_Secure_is_rejected()
    {
        var store = CreateStore(_clock);

        Set(store, "https://example.com/", "a=1; SameSite=None");

        Assert.Equal("", Header(store, "https://example.com/"));
    }

    [Fact]
    public void A_cross_site_top_level_navigation_sends_lax_and_none_but_not_strict()
    {
        var store = CreateStore(_clock);
        Set(store, "https://example.com/", "lax=1", "strict=1; SameSite=Strict", "none=1; SameSite=None; Secure");

        var crossSite = new CookieContext(Url("https://other.com/"), IsTopLevelNavigation: true);

        Assert.Equal("lax=1; none=1", Header(store, "https://example.com/", crossSite));
        Assert.Equal("lax=1; strict=1; none=1", Header(store, "https://example.com/", CookieContext.Navigation));
    }

    [Fact]
    public void A_cross_site_subresource_sends_only_None_and_Secure_cookies()
    {
        var store = CreateStore(_clock);
        Set(store, "https://cdn.com/", "lax=1", "strict=1; SameSite=Strict", "none=1; SameSite=None; Secure");

        Assert.Equal("none=1", Header(store, "https://cdn.com/image.png", CookieContext.Subresource(Url("https://example.com/"))));
    }

    [Fact]
    public void A_same_site_subresource_sends_all_cookies_but_another_scheme_is_cross_site()
    {
        var store = CreateStore(_clock);
        Set(store, "https://static.example.com/", "lax=1; Domain=example.com", "strict=1; SameSite=Strict; Domain=example.com");

        Assert.Equal("lax=1; strict=1", Header(store, "https://static.example.com/a.css", CookieContext.Subresource(Url("https://www.example.com/"))));
        Assert.Equal("", Header(store, "https://static.example.com/a.css", CookieContext.Subresource(Url("http://www.example.com/"))));
    }

    [Fact]
    public void A_cross_site_subresource_response_cannot_set_lax_or_strict_cookies()
    {
        var store = CreateStore(_clock);
        var crossSite = CookieContext.Subresource(Url("https://example.com/"));

        Set(store, "https://tracker.com/pixel", crossSite, "lax=1", "strict=1; SameSite=Strict", "none=1; SameSite=None; Secure");

        Assert.Equal("none=1", Header(store, "https://tracker.com/"));
    }

    [Fact]
    public void The_Secure_prefix_needs_Secure_from_a_secure_origin()
    {
        var store = CreateStore(_clock);

        Set(store, "http://example.com/", "__Secure-http=1; Secure");
        Set(store, "https://example.com/", "__Secure-missing=1", "__secure-lower=1", "__Secure-ok=1; Secure");

        Assert.Equal("__Secure-ok=1", Header(store, "https://example.com/"));
    }

    [Fact]
    public void The_Host_prefix_needs_Secure_no_Domain_and_Path_slash()
    {
        var store = CreateStore(_clock);

        Set(store, "https://www.example.com/a/b", "__Host-nopath=1; Secure", "__Host-domain=1; Secure; Path=/; Domain=example.com",
            "__Host-insecure=1; Path=/", "__Host-deep=1; Secure; Path=/a", "__Host-ok=1; Secure; Path=/");

        Assert.Equal("__Host-ok=1", Header(store, "https://www.example.com/"));
        Assert.True(store.GetCookies(Url("https://www.example.com/"), CookieContext.Navigation).Single().HostOnly);
    }

    [Fact]
    public void File_and_data_urls_have_no_cookies()
    {
        var store = CreateStore(_clock);
        var file = Url("file:///tmp/page.html");

        store.SetCookies(file, Headers("a=1"), CookieContext.Navigation);

        Assert.Empty(store.GetCookies(file, CookieContext.Navigation));
        Assert.Empty(store.GetCookies(Url("data:text/html,hi"), CookieContext.Navigation));
    }

    [Fact]
    public void Attributes_are_stored_on_the_cookie()
    {
        var store = CreateStore(_clock);

        Set(store, "https://www.example.com/", "id=7; Domain=example.com; Path=/; Secure; HttpOnly; Max-Age=3600; SameSite=Strict");

        var cookie = Assert.Single(store.GetCookies(Url("https://www.example.com/"), CookieContext.Navigation));
        Assert.Equal(("id", "7", "example.com", "/", false), (cookie.Name, cookie.Value, cookie.Domain, cookie.Path, cookie.HostOnly));
        Assert.Equal((true, true, CookieSameSite.Strict), (cookie.Secure, cookie.HttpOnly, cookie.SameSite));
        Assert.Equal(Start.AddHours(1), cookie.Expires);
        Assert.Equal(Start, cookie.Created);
    }

    [Fact]
    public void A_script_neither_reads_nor_sets_nor_replaces_http_only_cookies()
    {
        var store = CreateStore(_clock);
        var script = CookieContext.Script(Url("https://example.com/"));

        Set(store, "https://example.com/", "session=1; HttpOnly", "theme=dark");
        Set(store, "https://example.com/", script, "session=2", "token=3; HttpOnly", "lang=de");

        Assert.Equal("theme=dark; lang=de", Header(store, "https://example.com/", script));
        Assert.Equal("session=1; theme=dark; lang=de", Header(store, "https://example.com/"));
    }

    private static void Set(ICookieStore store, string url, params string[] lines) => Set(store, url, CookieContext.Navigation, lines);

    private static void Set(ICookieStore store, string url, CookieContext context, params string[] lines) =>
        store.SetCookies(Url(url), Headers(lines), context);

    private static string Header(ICookieStore store, string url, CookieContext? context = null) =>
        string.Join("; ", store.GetCookies(Url(url), context ?? CookieContext.Navigation).Select(c => c.Name + "=" + c.Value));

    private static HeaderList Headers(params string[] lines)
    {
        var headers = new HeaderList();
        foreach (var line in lines)
        {
            headers.Add("Set-Cookie", line);
        }

        return headers;
    }

    private static Url Url(string href) => Primitives.Url.TryParse(href, null, out var url) ? url! : throw new ArgumentException(href);

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}

public sealed class InMemoryCookieStoreContract : CookieStoreContract
{
    protected override ICookieStore CreateStore(TimeProvider time) => new InMemoryCookieStore(time);
}

/// <summary>The file-backed jar, each store in a folder of its own.</summary>
public sealed class FileCookieStoreContract : CookieStoreContract, IDisposable
{
    private readonly List<(FileCookieStore Store, string Folder)> _stores = [];

    protected override ICookieStore CreateStore(TimeProvider time)
    {
        var folder = Directory.CreateTempSubdirectory("mwe-cookies-").FullName;
        var store = new FileCookieStore(folder, time);
        _stores.Add((store, folder));
        return store;
    }

    public void Dispose()
    {
        foreach (var (store, folder) in _stores)
        {
            store.Dispose();
            Directory.Delete(folder, recursive: true);
        }
    }
}
