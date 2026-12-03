using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The CORS protocol of the resource loader (#1191) with the real HTTP transport against two local servers on different
/// ports, so two origins: the page's origin and the other one.
/// </summary>
public sealed class CorsTests : IAsyncDisposable
{
    private readonly LocalHttpServer _page;
    private readonly LocalHttpServer _other;
    private readonly InMemoryCookieStore _cookies = new();
    private readonly ResourceLoader _loader;

    public CorsTests()
    {
        _page = LocalHttpServer.Respond(request => request.Target switch
        {
            "/final" => LocalHttpServer.Response("HTTP/1.1 200 OK", "final", ("Access-Control-Allow-Origin", "null")),
            _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "same"),
        });
        _other = LocalHttpServer.Respond(request => (request.Method, request.Target) switch
        {
            (_, "/allowed") => LocalHttpServer.Response("HTTP/1.1 200 OK", "allowed",
                ("Access-Control-Allow-Origin", request.Header("Origin") ?? "-"), ("X-Secret", "s")),
            (_, "/star") => LocalHttpServer.Response("HTTP/1.1 200 OK", "star", ("Access-Control-Allow-Origin", "*")),
            (_, "/credentials") => LocalHttpServer.Response("HTTP/1.1 200 OK", "credentials",
                ("Access-Control-Allow-Origin", request.Header("Origin") ?? "-"), ("Access-Control-Allow-Credentials", "true")),
            ("OPTIONS", "/put") => LocalHttpServer.Response("HTTP/1.1 204 No Content", "",
                ("Access-Control-Allow-Origin", request.Header("Origin") ?? "-"), ("Access-Control-Allow-Methods", "PUT"),
                ("Access-Control-Allow-Headers", "X-Custom"), ("Access-Control-Max-Age", "60")),
            (_, "/put") => LocalHttpServer.Response("HTTP/1.1 200 OK", "put", ("Access-Control-Allow-Origin", request.Header("Origin") ?? "-")),
            ("OPTIONS", "/refused") => LocalHttpServer.Response("HTTP/1.1 204 No Content", "", ("Access-Control-Allow-Origin", "*")),
            (_, "/hop") => LocalHttpServer.Response("HTTP/1.1 302 Found", "",
                ("Location", $"http://localhost:{_page!.Port}/final"), ("Access-Control-Allow-Origin", request.Header("Origin") ?? "-")),
            _ => LocalHttpServer.Response("HTTP/1.1 200 OK", "denied"),
        });
        _loader = new ResourceLoader(new HttpClientTransport(), _cookies);
    }

    public async ValueTask DisposeAsync()
    {
        await _page.DisposeAsync();
        await _other.DisposeAsync();
    }

    private Url PageUrl => Fakes.Url(_page.Url("/page.html"));

    private RequestPolicy Policy(RequestMode mode, RequestCredentials credentials) =>
        new(PageUrl.Origin, mode, credentials) { Referrer = PageUrl };

    private Task<LoadedResource> Load(string url, RequestPolicy policy, DocumentRequest? request = null) =>
        _loader.LoadAsync(Fakes.Url(url), RequestDestination.Other, CookieContext.Subresource(PageUrl), TestContext.Current.CancellationToken,
            request, policy);

    [Fact]
    public async Task An_allowed_cross_origin_request_sends_origin_and_the_origin_as_referrer_and_is_cors_tainted()
    {
        var resource = await Load(_other.Url("/allowed"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin));

        var sent = Assert.Single(_other.Received);
        Assert.Equal(ResponseTainting.Cors, resource.Tainting);
        Assert.Equal(PageUrl.Origin.Serialize(), sent.Header("Origin"));
        Assert.Equal(PageUrl.Origin.Serialize() + "/", sent.Header("Referer"));
        Assert.Equal(["Content-Length"], Cors.ExposedHeaders(resource.Headers, credentials: false).Select(h => h.Key));
    }

    [Fact]
    public async Task A_cross_origin_response_without_allow_origin_is_a_network_error_and_a_same_origin_one_is_basic()
    {
        await Assert.ThrowsAsync<NetException>(() => Load(_other.Url("/denied"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin)));
        var same = await Load(_page.Url("/data"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin));

        Assert.Equal(ResponseTainting.Basic, same.Tainting);
        var sent = Assert.Single(_page.Received);
        Assert.Null(sent.Header("Origin"));
        Assert.Equal(PageUrl.Href, sent.Header("Referer"));
    }

    [Fact]
    public async Task A_request_that_is_not_simple_is_preflighted_once_and_a_refused_preflight_sends_nothing_more()
    {
        var put = new DocumentRequest("PUT", "x"u8.ToArray(), null) { Headers = [new("X-Custom", "1")] };

        await Load(_other.Url("/put"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin), put);
        await Load(_other.Url("/put"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin), put);
        await Assert.ThrowsAsync<NetException>(() => Load(_other.Url("/refused"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin), put));

        Assert.Equal(["OPTIONS /put", "PUT /put", "PUT /put", "OPTIONS /refused"], _other.Received.Select(r => $"{r.Method} {r.Target}"));
        Assert.Equal("PUT", _other.Received[0].Header("Access-Control-Request-Method"));
        Assert.Equal("x-custom", _other.Received[0].Header("Access-Control-Request-Headers"));
    }

    [Fact]
    public async Task Credentials_need_the_exact_origin_and_allow_credentials_and_same_origin_credentials_send_no_cookies_across_origins()
    {
        var headers = new HeaderList();
        headers.Add("Set-Cookie", "sid=1; Path=/");
        _cookies.SetCookies(Fakes.Url(_other.Url("/")), headers, CookieContext.Navigation);

        await Assert.ThrowsAsync<NetException>(() => Load(_other.Url("/star"), Policy(RequestMode.Cors, RequestCredentials.Include)));
        await Load(_other.Url("/credentials"), Policy(RequestMode.Cors, RequestCredentials.Include));
        await Load(_other.Url("/star"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin));

        Assert.Equal(["sid=1", "sid=1", null], _other.Received.Select(r => r.Header("Cookie")));
    }

    [Fact]
    public async Task A_redirect_from_another_origin_to_a_third_taints_the_origin_so_the_last_hop_sends_origin_null()
    {
        var resource = await Load(_other.Url("/hop"), Policy(RequestMode.Cors, RequestCredentials.SameOrigin));

        Assert.Equal("final", System.Text.Encoding.UTF8.GetString(resource.Body));
        Assert.Equal(PageUrl.Origin.Serialize(), Assert.Single(_other.Received).Header("Origin"));
        Assert.Equal("null", Assert.Single(_page.Received).Header("Origin"));
    }

    [Fact]
    public async Task A_no_cors_cross_origin_request_is_opaque_without_origin_and_a_same_origin_mode_request_may_not_leave()
    {
        var opaque = await Load(_other.Url("/denied"), Policy(RequestMode.NoCors, RequestCredentials.Include));
        await Assert.ThrowsAsync<NetException>(() => Load(_other.Url("/allowed"), Policy(RequestMode.SameOrigin, RequestCredentials.SameOrigin)));

        Assert.Equal(ResponseTainting.Opaque, opaque.Tainting);
        Assert.Null(Assert.Single(_other.Received).Header("Origin"));
    }
}
