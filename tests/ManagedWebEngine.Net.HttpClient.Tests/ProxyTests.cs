using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.HttpClient.Tests;

/// <summary>
/// Requests through in-process HTTP and SOCKS5 proxies on loopback. The proxies send every host to the target server, so a
/// ".test" host (which does not resolve) is reachable only through a proxy.
/// </summary>
public sealed class ProxyTests : IDisposable
{
    private readonly TargetServer _target = new("target");
    private readonly HttpClientTransport _transport = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _transport.Dispose();
        _target.Dispose();
    }

    [Fact]
    public async Task Http_url_goes_to_an_http_proxy_in_absolute_form()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);

        var body = await GetAsync("http://site.test/page?x=1", Proxy(ProxyProtocol.Http, proxy));

        Assert.Equal("target", body);
        Assert.Equal(["GET http://site.test/page?x=1 HTTP/1.1"], proxy.Log);
        Assert.Equal(["GET /page?x=1 HTTP/1.1 host=site.test"], _target.Log);
    }

    [Fact]
    public async Task Https_url_goes_through_a_connect_tunnel_of_the_http_proxy()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);

        // The target speaks no TLS: the handshake fails, but it went through the tunnel.
        await Assert.ThrowsAsync<NetException>(() => GetAsync("https://secure.test/", Proxy(ProxyProtocol.Http, proxy)));

        Assert.Equal(["CONNECT secure.test:443 HTTP/1.1"], proxy.Log);
        Assert.Equal(["tls"], _target.Log);
    }

    [Fact]
    public async Task Http_url_goes_through_a_socks5_proxy_with_the_host_name()
    {
        using var socks = new Socks5Server(_target.EndPoint);

        var body = await GetAsync("http://site.test:8080/", Proxy(ProxyProtocol.Socks5, socks));

        Assert.Equal("target", body);
        Assert.Equal(["site.test:8080"], socks.Log);
    }

    [Fact]
    public async Task Socks5_proxy_gets_user_and_password()
    {
        using var socks = new Socks5Server(_target.EndPoint, "user", "secret");

        var body = await GetAsync("http://site.test/", Proxy(ProxyProtocol.Socks5, socks) with { User = "user", Password = "secret" });

        Assert.Equal("target", body);
        Assert.Equal(["site.test:80"], socks.Log);
    }

    [Fact]
    public async Task Http_proxy_authentication_sends_user_and_password()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint, "user", "secret");
        var withCredentials = Proxy(ProxyProtocol.Http, proxy) with { User = "user", Password = "secret" };

        var body = await GetAsync("http://site.test/", withCredentials);
        await using var refused = await _transport.SendAsync(Request("http://site.test/", Proxy(ProxyProtocol.Http, proxy)), Token);

        Assert.Equal("target", body);
        Assert.Equal(407, refused.Status);
        Assert.Single(_target.Log);
    }

    [Fact]
    public async Task Request_without_a_proxy_connects_directly()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);
        await GetAsync("http://site.test/", Proxy(ProxyProtocol.Http, proxy));

        // A name the proxy would also serve: only the direct connection logs it at the target without a proxy line.
        var body = await GetAsync($"http://direct.localhost:{_target.Port}/direct", proxy: null);

        Assert.Equal("target", body);
        Assert.Equal(["GET http://site.test/ HTTP/1.1"], proxy.Log);
        Assert.Contains($"GET /direct HTTP/1.1 host=direct.localhost:{_target.Port}", _target.Log);
    }

    [Fact]
    public async Task Two_proxies_do_not_mix()
    {
        using var first = new HttpProxyServer(_target.EndPoint);
        using var second = new Socks5Server(_target.EndPoint);
        var a = Proxy(ProxyProtocol.Http, first);
        var b = Proxy(ProxyProtocol.Socks5, second);

        await Task.WhenAll(
            GetAsync("http://a.test/1", a), GetAsync("http://b.test/1", b), GetAsync("http://a.test/2", a), GetAsync("http://b.test/2", b));

        Assert.Equal(["GET http://a.test/1 HTTP/1.1", "GET http://a.test/2 HTTP/1.1"], first.Log.Order());
        Assert.All(second.Log, entry => Assert.Equal("b.test:80", entry));
        Assert.NotEmpty(second.Log);
    }

    [Fact]
    public async Task Loopback_hosts_bypass_the_proxy()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);
        var settings = Proxy(ProxyProtocol.Http, proxy);

        Assert.Equal("target", await GetAsync($"http://127.0.0.1:{_target.Port}/", settings));
        Assert.Equal("target", await GetAsync($"http://localhost:{_target.Port}/", settings));

        Assert.Empty(proxy.Log);
        Assert.Equal(2, _target.Log.Count);
    }

    [Fact]
    public async Task Hosts_of_the_bypass_list_connect_directly()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);
        var settings = Proxy(ProxyProtocol.Http, proxy) with { Bypass = ["intranet.localhost", "*.corp.localhost"] };

        // "*.localhost" names resolve to loopback without DNS but are no loopback host for the proxy decision: only the
        // bypass list sends them directly, and the proxy (which would serve them too) never sees them.
        Assert.Equal("target", await GetAsync($"http://wiki.intranet.localhost:{_target.Port}/", settings));
        Assert.Equal("target", await GetAsync($"http://mail.corp.localhost:{_target.Port}/", settings));
        Assert.Equal("target", await GetAsync($"http://other.localhost:{_target.Port}/", settings));

        Assert.Equal([$"GET http://other.localhost:{_target.Port}/ HTTP/1.1"], proxy.Log);
    }

    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("WWW.Example.com", "example.com", true)]
    [InlineData("www.example.com", ".example.com", true)]
    [InlineData("notexample.com", "example.com", false)]
    [InlineData("a.b.internal", "*.internal", true)]
    [InlineData("internal", "*.internal", false)]
    [InlineData("10.1.2.3", "10.*", true)]
    [InlineData("110.1.2.3", "10.*", false)]
    [InlineData("anything", "*", true)]
    public void Bypass_patterns_match_hosts(string host, string pattern, bool bypassed) =>
        Assert.Equal(bypassed, ProxyRouteWebProxy.IsBypassed(host, [pattern]));

    [Theory]
    [InlineData(ProxyProtocol.Http)]
    [InlineData(ProxyProtocol.Socks5)]
    public async Task A_proxy_that_cannot_be_reached_is_connection_refused(ProxyProtocol scheme)
    {
        int port;
        using (var closed = new TargetServer("closed"))
        {
            port = closed.Port;
        }

        var failure = await Assert.ThrowsAsync<NetException>(() =>
            GetAsync("http://site.test/", new ProxyRoute(scheme, "127.0.0.1", port)));

        Assert.Equal(NetErrorKind.ConnectionRefused, failure.Kind);
    }

    [Fact]
    public async Task A_proxy_that_refuses_the_tunnel_is_connection_refused()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint, rejectConnect: true);

        var failure = await Assert.ThrowsAsync<NetException>(() => GetAsync("https://secure.test/", Proxy(ProxyProtocol.Http, proxy)));

        Assert.Equal(NetErrorKind.ConnectionRefused, failure.Kind);
    }

    [Fact]
    public void Https_proxy_scheme_names_an_https_proxy_uri_with_credentials()
    {
        var route = new ProxyRouteWebProxy(new ProxyRoute(ProxyProtocol.Https, "proxy.test", 8443) { User = "user", Password = "secret" });

        Assert.Equal("https://proxy.test:8443/", route.GetProxy(new Uri("http://site.test/")).AbsoluteUri);
        Assert.Equal("secret", route.Credentials!.GetCredential(new Uri("https://proxy.test:8443/"), "Basic")!.Password);
    }

    [Fact]
    public void Proxy_route_text_masks_the_password()
    {
        var text = new ProxyRoute(ProxyProtocol.Socks5, "proxy.test", 1080) { User = "user", Password = "top-secret", Bypass = ["a.test"] }
            .ToString();

        Assert.DoesNotContain("top-secret", text, StringComparison.Ordinal);
        Assert.Contains("Password = ***, Bypass = [a.test]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_disposed_transport_creates_no_proxy_client()
    {
        using var proxy = new HttpProxyServer(_target.EndPoint);
        var transport = new HttpClientTransport();
        transport.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            transport.SendAsync(Request("http://site.test/", Proxy(ProxyProtocol.Http, proxy)), Token));
        Assert.Empty(proxy.Log);
    }

    private static ProxyRoute Proxy(ProxyProtocol scheme, LoopbackServer server) => new(scheme, "127.0.0.1", server.Port);

    private static HttpRequest Request(string url, ProxyRoute? proxy) =>
        new(Url.TryParse(url, null, out var parsed) ? parsed! : throw new ArgumentException(url), "GET", new HeaderList())
        {
            Proxy = proxy,
            Timeout = TimeSpan.FromSeconds(10),
        };

    private async Task<string> GetAsync(string url, ProxyRoute? proxy)
    {
        await using var response = await _transport.SendAsync(Request(url, proxy), Token);
        using var reader = new StreamReader(response.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(Token);
    }
}
