using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.Cache;

namespace ManagedWebEngine.Core.Tests;

public sealed class ResourceLoaderTests
{
    private static readonly ResourceLoader Loader = new(new NoNetwork(), new InMemoryCookieStore());

    [Fact]
    public async Task Decodes_base64_and_percent_encoded_data_urls()
    {
        var base64 = await Loader.LoadAsync(Fakes.Url("data:text/css;charset=utf-8;base64,cCB7IH0="), RequestDestination.Style, CookieContext.Navigation,
            TestContext.Current.CancellationToken);
        var plain = await Loader.LoadAsync(Fakes.Url("data:text/html,%3Cp%3Ehi"), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken);

        Assert.Equal(("text/css", "utf-8", "p { }"), (base64.MimeType, base64.Charset, Encoding.UTF8.GetString(base64.Body)));
        Assert.Equal(("text/html", "<p>hi"), (plain.MimeType, Encoding.UTF8.GetString(plain.Body)));
        Assert.Equal(200, plain.Status);
    }

    [Fact]
    public async Task Reads_file_urls_with_the_mime_type_of_the_extension()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("mwe-loader-").FullName, "page.html");
        await File.WriteAllTextAsync(path, "<p>file", TestContext.Current.CancellationToken);

        var loaded = await Loader.LoadAsync(Fakes.Url(new Uri(path).AbsoluteUri), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken);

        Assert.Equal(("text/html", "<p>file"), (loaded.MimeType, Encoding.UTF8.GetString(loaded.Body)));
    }

    [Fact]
    public async Task A_missing_file_and_an_unknown_scheme_fail_with_a_net_exception()
    {
        var missing = await Assert.ThrowsAsync<NetException>(() => Loader.LoadAsync(Fakes.Url("file:///no/such/file.html"),
            RequestDestination.Document, CookieContext.Navigation, TestContext.Current.CancellationToken));
        var scheme = await Assert.ThrowsAsync<NetException>(() => Loader.LoadAsync(Fakes.Url("gopher://example.test/"),
            RequestDestination.Document, CookieContext.Navigation, TestContext.Current.CancellationToken));

        Assert.Equal(NetErrorKind.Other, missing.Kind);
        Assert.Equal(NetErrorKind.UnsupportedScheme, scheme.Kind);
    }

    [Fact]
    public async Task Follows_redirects_relative_to_the_current_url()
    {
        var transport = new Redirecting();
        var loaded = await new ResourceLoader(transport, new InMemoryCookieStore()).LoadAsync(Fakes.Url("http://example.test/a/start"), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken);

        Assert.Equal("http://example.test/a/target", loaded.Url.Href);
        Assert.Equal(["http://example.test/a/start", "http://example.test/a/target"], transport.Requested);
    }

    [Fact]
    public async Task A_cacheable_redirect_is_cached_per_hop()
    {
        var transport = new PermanentRedirect();
        var loader = new ResourceLoader(transport, new InMemoryCookieStore(), new MemoryHttpCache());

        await loader.LoadAsync(Fakes.Url("http://example.test/old"), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken);
        var second = await loader.LoadAsync(Fakes.Url("http://example.test/old"), RequestDestination.Document, CookieContext.Navigation,
            TestContext.Current.CancellationToken);

        Assert.Equal("http://example.test/new", second.Url.Href);
        Assert.Equal(["http://example.test/old", "http://example.test/new", "http://example.test/new"], transport.Requested);
    }

    [Theory]
    [InlineData("text/html; charset=\"ISO-8859-1\"", "text/html", "ISO-8859-1")]
    [InlineData("Text/CSS", "text/css", null)]
    [InlineData("", null, null)]
    public void Parses_content_type(string value, string? mimeType, string? charset) =>
        Assert.Equal((mimeType, charset), ResourceLoader.ParseContentType(value));

    [Fact]
    public async Task Every_redirect_hop_stores_its_cookies_and_sends_the_matching_ones()
    {
        var transport = new Redirecting { SetCookieOnRedirect = "hop=1; Path=/" };
        var cookies = new InMemoryCookieStore();
        cookies.SetCookies(Fakes.Url("http://example.test/"), SetCookie("early=0"), CookieContext.Navigation);

        await new ResourceLoader(transport, cookies).LoadAsync(Fakes.Url("http://example.test/a/start"), RequestDestination.Document,
            CookieContext.Navigation, TestContext.Current.CancellationToken);

        Assert.Equal(["early=0", "early=0; hop=1"], transport.CookieHeaders);
    }

    [Fact]
    public async Task A_cross_site_subresource_sends_only_none_cookies_and_cannot_set_lax_ones()
    {
        var transport = new Redirecting { SetCookieOnTarget = "fromimage=1" };
        var cookies = new InMemoryCookieStore();
        var site = Fakes.Url("https://cdn.example/");
        cookies.SetCookies(site, SetCookie("lax=1", "none=1; SameSite=None; Secure"), CookieContext.Navigation);

        await new ResourceLoader(transport, cookies).LoadAsync(Fakes.Url("https://cdn.example/target"), RequestDestination.Image,
            CookieContext.Subresource(Fakes.Url("https://page.example/")), TestContext.Current.CancellationToken);

        Assert.Equal(["none=1"], transport.CookieHeaders);
        Assert.Equal(["lax", "none"], cookies.GetCookies(site, CookieContext.Navigation).Select(c => c.Name));
    }

    private static HeaderList SetCookie(params string[] lines)
    {
        var headers = new HeaderList();
        foreach (var line in lines)
        {
            headers.Add("Set-Cookie", line);
        }

        return headers;
    }

    private sealed class NoNetwork : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) =>
            throw new NetException(NetErrorKind.ConnectionRefused, "No network in this test.");
    }

    private sealed class Redirecting : IHttpTransport
    {
        public List<string> Requested { get; } = [];

        public List<string?> CookieHeaders { get; } = [];

        public string? SetCookieOnRedirect { get; init; }

        public string? SetCookieOnTarget { get; init; }

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requested.Add(request.Url.Href);
            CookieHeaders.Add(request.Headers.Get("Cookie"));
            var headers = new HeaderList();
            var redirect = request.Url.Path.EndsWith("/start", StringComparison.Ordinal);
            if (redirect)
            {
                headers.Add("Location", "target");
            }

            if ((redirect ? SetCookieOnRedirect : SetCookieOnTarget) is { } setCookie)
            {
                headers.Add("Set-Cookie", setCookie);
            }

            headers.Add("Content-Type", "text/html");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = redirect ? 302 : 200,
                StatusText = redirect ? "Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes("<p>done")),
            });
        }
    }

    /// <summary>/old answers 301 to /new (cacheable for an hour); /new answers 200 without freshness or validators.</summary>
    private sealed class PermanentRedirect : IHttpTransport
    {
        public List<string> Requested { get; } = [];

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requested.Add(request.Url.Href);
            var headers = new HeaderList();
            var redirect = request.Url.Path == "/old";
            if (redirect)
            {
                headers.Add("Location", "/new");
                headers.Add("Cache-Control", "max-age=3600");
            }

            headers.Add("Content-Type", "text/html");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = redirect ? 301 : 200,
                StatusText = redirect ? "Moved Permanently" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes("<p>new")),
            });
        }
    }
}
