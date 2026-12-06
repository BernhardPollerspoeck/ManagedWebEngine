using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// The contract of <see cref="IHttpTransport"/> (design section 4.1), against a local server on the loopback interface:
/// any status is a normal response, redirects are not followed, Content-Encoding is decoded, transport failures are
/// <see cref="NetException"/>s with their kind, cancellation is <see cref="OperationCanceledException"/>; a request with a
/// <see cref="HttpRequest.Proxy"/> goes through it unless its host is loopback or on the bypass list.
/// </summary>
public abstract class HttpTransportContract
{
    protected abstract IHttpTransport CreateTransport();

    /// <summary>The certificate exceptions the transports under test check (#1300), added as the engine adds them.</summary>
    protected abstract ICertificateExceptions CertificateExceptions { get; }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ok_response_carries_status_status_text_protocol_and_body()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "hello"));

        await using var response = await Get(server.Url("/page"));

        Assert.Equal(200, response.Status);
        Assert.Equal("OK", response.StatusText);
        Assert.Equal(HttpProtocol.Http11, response.Protocol);
        Assert.Equal(server.Url("/page"), response.Url.Href);
        Assert.Equal("hello", await ReadBody(response));
    }

    [Fact]
    public async Task Origin_and_referrer_of_the_request_go_out_as_its_origin_and_referer_headers_and_none_without_them()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "ok"));
        Url.TryParse(server.Url("/cors"), null, out var url);
        var transport = CreateTransport();

        await using (await transport.SendAsync(new HttpRequest(url!, "GET", new HeaderList())
        {
            Mode = RequestMode.Cors, Credentials = RequestCredentials.Omit, Origin = "http://a.test:8080",
            Referrer = "http://a.test:8080/page",
        }, Token))
        {
        }

        await using (await transport.SendAsync(new HttpRequest(url!, "GET", new HeaderList()), Token))
        {
        }

        Assert.Equal("http://a.test:8080", server.Received[0].Header("Origin"));
        Assert.Equal("http://a.test:8080/page", server.Received[0].Header("Referer"));
        Assert.Null(server.Received[1].Header("Origin"));
        Assert.Null(server.Received[1].Header("Referer"));
    }

    [Fact]
    public async Task Http10_response_reports_http10()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.0 200 OK", "old"));

        await using var response = await Get(server.Url("/"));

        Assert.Equal(HttpProtocol.Http10, response.Protocol);
    }

    [Theory]
    [InlineData(404, "Not Found")]
    [InlineData(500, "Internal Server Error")]
    public async Task Error_status_is_a_normal_response(int status, string text)
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response($"HTTP/1.1 {status} {text}", "error page"));

        await using var response = await Get(server.Url("/missing"));

        Assert.Equal(status, response.Status);
        Assert.Equal(text, response.StatusText);
        Assert.Equal("error page", await ReadBody(response));
    }

    [Fact]
    public async Task Response_headers_keep_duplicates_and_are_case_insensitive()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response(
            "HTTP/1.1 200 OK", "x", ("X-Test", "a"), ("x-test", "b"), ("Cache-Control", "no-store")));

        await using var response = await Get(server.Url("/"));

        Assert.Equal("a, b", response.Headers.Get("X-TEST"));
        Assert.Equal("no-store", response.Headers.Get("cache-control"));
        Assert.Equal("1", response.Headers.Get("Content-Length"));
        Assert.Null(response.Headers.Get("X-Absent"));
    }

    [Fact]
    public async Task Content_type_and_charset_are_passed_out_in_the_headers()
    {
        var latin1 = Encoding.Latin1.GetBytes("Grüße");
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response(
            "HTTP/1.1 200 OK", latin1, ("Content-Type", "text/html; charset=windows-1252")));

        await using var response = await Get(server.Url("/"));

        Assert.Equal("text/html; charset=windows-1252", response.Headers.Get("Content-Type"));
        using var bytes = new MemoryStream();
        await response.Body.CopyToAsync(bytes, Token);
        Assert.Equal(latin1, bytes.ToArray());
    }

    [Fact]
    public async Task Method_headers_and_body_reach_the_server()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 204 No Content", ""));
        var headers = new HeaderList();
        headers.Add("X-Custom", "one");
        headers.Add("Content-Type", "application/x-www-form-urlencoded");
        var request = new HttpRequest(Parse(server.Url("/submit?q=1")), "POST", headers) { Body = "a=1&b=2"u8.ToArray() };

        await using var response = await CreateTransport().SendAsync(request, Token);

        var received = Assert.Single(server.Received);
        Assert.Equal(204, response.Status);
        Assert.Equal("POST", received.Method);
        Assert.Equal("/submit?q=1", received.Target);
        Assert.Equal("one", received.Header("X-Custom"));
        Assert.Equal("application/x-www-form-urlencoded", received.Header("Content-Type"));
        Assert.Equal("a=1&b=2", Encoding.ASCII.GetString(received.Body));
    }

    [Fact]
    public async Task Redirect_is_returned_as_it_is_and_not_followed()
    {
        await using var server = LocalHttpServer.Respond(request => request.Target == "/old"
            ? LocalHttpServer.Response("HTTP/1.1 302 Found", "", ("Location", "/new"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", "new"));

        await using var response = await Get(server.Url("/old"));

        Assert.Equal(302, response.Status);
        Assert.Equal("/new", response.Headers.Get("Location"));
        Assert.Equal(server.Url("/old"), response.Url.Href);
        Assert.Equal("/old", Assert.Single(server.Received).Target);
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task Content_encoding_is_decoded(string encoding)
    {
        var compressed = Compress(encoding, "compressed body, compressed body, compressed body");
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response(
            "HTTP/1.1 200 OK", compressed, ("Content-Encoding", encoding), ("Content-Type", "text/plain; charset=utf-8")));

        await using var response = await Get(server.Url("/"));

        Assert.Equal("compressed body, compressed body, compressed body", await ReadBody(response));
        Assert.Contains(encoding, Assert.Single(server.Received).Header("Accept-Encoding"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_throws_operation_canceled()
    {
        await using var server = new LocalHttpServer((_, _) => Task.Delay(TimeSpan.FromSeconds(10)));
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        cancel.CancelAfter(TimeSpan.FromMilliseconds(200));
        var request = new HttpRequest(Parse(server.Url("/slow")), "GET", new HeaderList());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateTransport().SendAsync(request, cancel.Token));
    }

    [Fact]
    public async Task Timeout_throws_net_exception_of_kind_timeout()
    {
        await using var server = new LocalHttpServer((_, _) => Task.Delay(TimeSpan.FromSeconds(10)));
        var request = new HttpRequest(Parse(server.Url("/slow")), "GET", new HeaderList()) { Timeout = TimeSpan.FromMilliseconds(200) };

        var error = await Assert.ThrowsAsync<NetException>(() => CreateTransport().SendAsync(request, Token));

        Assert.Equal(NetErrorKind.Timeout, error.Kind);
    }

    [Fact]
    public async Task Refused_connection_throws_net_exception_of_kind_connection_refused()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var error = await Assert.ThrowsAsync<NetException>(() => Get($"http://127.0.0.1:{port}/"));

        Assert.Equal(NetErrorKind.ConnectionRefused, error.Kind);
        AssertNoSystemNetException(error);
    }

    [Fact]
    public async Task Connection_reset_throws_net_exception_of_kind_connection_reset()
    {
        await using var server = new LocalHttpServer((_, socket) =>
        {
            socket.LingerState = new LingerOption(true, 0);
            socket.Close();
            return Task.CompletedTask;
        });

        var error = await Assert.ThrowsAsync<NetException>(() => Get(server.Url("/")));

        Assert.Equal(NetErrorKind.ConnectionReset, error.Kind);
        AssertNoSystemNetException(error);
    }

    [Fact]
    public async Task Failed_tls_handshake_throws_net_exception_of_kind_tls()
    {
        // A plain server answers the TLS client hello with an HTTP response, which is no TLS record.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var serve = Task.Run(async () =>
        {
            using var socket = await listener.AcceptSocketAsync(Token);
            await socket.SendAsync(LocalHttpServer.Response("HTTP/1.1 400 Bad Request", "plain"), Token);
            socket.Shutdown(SocketShutdown.Both);
        }, Token);

        var request = new HttpRequest(Parse($"https://127.0.0.1:{port}/"), "GET", new HeaderList()) { Timeout = TimeSpan.FromSeconds(10) };
        var error = await Assert.ThrowsAsync<NetException>(() => CreateTransport().SendAsync(request, Token));
        await serve;

        Assert.Equal(NetErrorKind.Tls, error.Kind);
        AssertNoSystemNetException(error);
    }

    [Theory]
    [InlineData("file:///tmp/page.html")]
    [InlineData("data:text/plain,hello")]
    [InlineData("about:blank")]
    public async Task Schemes_other_than_http_and_https_throw_net_exception_of_kind_unsupported_scheme(string url)
    {
        var error = await Assert.ThrowsAsync<NetException>(() => Get(url));

        Assert.Equal(NetErrorKind.UnsupportedScheme, error.Kind);
    }

    [Fact]
    public async Task Request_with_a_proxy_reaches_the_target_only_through_the_proxy()
    {
        // The proxy answers itself; ".test" hosts are reachable only through it.
        await using var proxy = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "from proxy"));

        await using var response = await Send("http://site.test/page?q=1", HttpProxyAt(proxy));

        Assert.Equal("from proxy", await ReadBody(response));
        Assert.Equal("http://site.test/page?q=1", Assert.Single(proxy.Received).Target);
    }

    [Fact]
    public async Task Request_without_a_proxy_connects_directly()
    {
        await using var proxy = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "from proxy"));
        await using var origin = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "from origin"));
        await (await Send("http://site.test/", HttpProxyAt(proxy))).DisposeAsync();

        await using var response = await Send($"http://direct.localhost:{origin.Port}/page", proxy: null);

        Assert.Equal("from origin", await ReadBody(response));
        Assert.Equal("/page", Assert.Single(origin.Received).Target);
        Assert.Single(proxy.Received);
    }

    [Fact]
    public async Task Loopback_hosts_and_hosts_of_the_bypass_list_connect_directly()
    {
        await using var proxy = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "from proxy"));
        await using var origin = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "from origin"));
        var route = HttpProxyAt(proxy) with { Bypass = ["intranet.localhost"] };

        // "*.localhost" names resolve to loopback without DNS; only the bypass list sends them directly.
        await using var loopback = await Send(origin.Url("/loopback"), route);
        await using var bypassed = await Send($"http://wiki.intranet.localhost:{origin.Port}/bypassed", route);
        await using var proxied = await Send($"http://other.localhost:{origin.Port}/proxied", route);

        Assert.Equal(["from origin", "from origin", "from proxy"],
            [await ReadBody(loopback), await ReadBody(bypassed), await ReadBody(proxied)]);
        Assert.Equal(["/bypassed", "/loopback"], origin.Received.Select(r => r.Target).Order());
        Assert.Equal($"http://other.localhost:{origin.Port}/proxied", Assert.Single(proxy.Received).Target);
    }

    [Fact]
    public async Task Http_proxy_authentication_sends_user_and_password()
    {
        var expected = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("user:secret"));
        await using var proxy = LocalHttpServer.Respond(request => request.Header("Proxy-Authorization") == expected
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", "authenticated")
            : LocalHttpServer.Response("HTTP/1.1 407 Proxy Authentication Required", "", ("Proxy-Authenticate", "Basic realm=\"test\"")));

        await using var response = await Send("http://site.test/", HttpProxyAt(proxy) with { User = "user", Password = "secret" });

        Assert.Equal(200, response.Status);
        Assert.Equal("authenticated", await ReadBody(response));
    }

    [Theory]
    [InlineData(ProxyProtocol.Http)]
    [InlineData(ProxyProtocol.Socks5)]
    public async Task Unreachable_proxy_throws_net_exception_of_kind_connection_refused(ProxyProtocol protocol)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var error = await Assert.ThrowsAsync<NetException>(() => Send("http://site.test/", new ProxyRoute(protocol, "127.0.0.1", port)));

        Assert.Equal(NetErrorKind.ConnectionRefused, error.Kind);
        AssertNoSystemNetException(error);
    }

    private static ProxyRoute HttpProxyAt(LocalHttpServer proxy) => new(ProxyProtocol.Http, "127.0.0.1", proxy.Port);

    [Theory]
    [InlineData("expired", CertificateErrorReason.Expired)]
    [InlineData("not yet valid", CertificateErrorReason.NotYetValid)]
    [InlineData("other name", CertificateErrorReason.NameMismatch)]
    [InlineData("self-signed", CertificateErrorReason.Untrusted)]
    public async Task An_invalid_certificate_is_refused_with_its_reason_and_details_and_only_exactly_it_is_accepted_after_an_exception(
        string kind, CertificateErrorReason reason)
    {
        await using var server = await LocalTlsServer.StartAsync(TestCertificate(kind));
        server.Pages["/"] = ("ok", null);

        var refused = await Assert.ThrowsAsync<NetException>(() => Get(server.Url("/")));
        Assert.Equal(NetErrorKind.Tls, refused.Kind);
        Assert.Equal(new CertificateError("localhost", reason, server.Certificate.Issuer, server.Certificate.Subject,
            new DateTimeOffset(server.Certificate.NotBefore.ToUniversalTime()), new DateTimeOffset(server.Certificate.NotAfter.ToUniversalTime()),
            server.Fingerprint), refused.Certificate);

        // Another host's exception and another fingerprint do not count; exactly this one does, and the response says so.
        await TryAllow(CertificateExceptions, "127.0.0.1", server.Fingerprint);
        await TryAllow(CertificateExceptions, "localhost", new string('A', 64));
        Assert.NotNull((await Assert.ThrowsAsync<NetException>(() => Get(server.Url("/")))).Certificate);
        await CertificateExceptions.AllowAsync("localhost", server.Fingerprint, Token);
        await using var response = await Get(server.Url("/"));
        Assert.Equal(200, response.Status);
        Assert.Equal("ok", await ReadBody(response));
        Assert.True(response.CertificateErrorAllowed);
    }

    [Fact]
    public async Task A_response_without_an_accepted_certificate_error_is_not_marked()
    {
        await using var server = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "plain"));

        await using var response = await Get(server.Url("/"));

        Assert.False(response.CertificateErrorAllowed);
    }

    /// <summary>
    /// Adds an exception for a pair no connection met: a plain list keeps it (it matches nothing), the network process refuses it
    /// at once (#1300). Either way it lets no other certificate through.
    /// </summary>
    internal static async Task TryAllow(ICertificateExceptions exceptions, string host, string fingerprint)
    {
        try
        {
            await exceptions.AllowAsync(host, fingerprint, Token);
        }
        catch (IOException)
        {
        }
    }

    /// <summary>A self-signed test certificate: expired, not yet valid, for another name, or only self-signed (all for localhost otherwise).</summary>
    internal static System.Security.Cryptography.X509Certificates.X509Certificate2 TestCertificate(string kind)
    {
        var now = DateTimeOffset.UtcNow;
        return kind switch
        {
            "expired" => LocalTlsServer.CreateCertificate("localhost", now.AddDays(-10), now.AddDays(-1)),
            "not yet valid" => LocalTlsServer.CreateCertificate("localhost", now.AddDays(1), now.AddDays(10)),
            "other name" => LocalTlsServer.CreateCertificate("router.example", now.AddDays(-1), now.AddDays(1)),
            _ => LocalTlsServer.SelfSigned(),
        };
    }

    private async Task<HttpResponse> Send(string url, ProxyRoute? proxy) =>
        await CreateTransport().SendAsync(
            new HttpRequest(Parse(url), "GET", new HeaderList()) { Proxy = proxy, Timeout = TimeSpan.FromSeconds(10) }, Token);

    private async Task<HttpResponse> Get(string url) =>
        await CreateTransport().SendAsync(new HttpRequest(Parse(url), "GET", new HeaderList()), Token);

    private static Url Parse(string url) => Url.TryParse(url, null, out var parsed) ? parsed! : throw new ArgumentException(url);

    private static async Task<string> ReadBody(HttpResponse response)
    {
        using var reader = new StreamReader(response.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(Token);
    }

    private static byte[] Compress(string encoding, string text)
    {
        using var output = new MemoryStream();
        using (Stream compressor = encoding switch
        {
            "gzip" => new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true),
            "deflate" => new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true),
            _ => new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true),
        })
        {
            compressor.Write(Encoding.UTF8.GetBytes(text));
        }

        return output.ToArray();
    }

    private static void AssertNoSystemNetException(Exception error)
    {
        for (var inner = error.InnerException; inner is not null; inner = inner.InnerException)
        {
            Assert.False(inner.GetType().Namespace?.StartsWith("System.Net", StringComparison.Ordinal), inner.GetType().FullName);
        }
    }
}

public sealed class HttpClientTransportContract : HttpTransportContract
{
    private readonly CertificateExceptionList _exceptions = new();

    protected override IHttpTransport CreateTransport() => new ManagedWebEngine.Net.HttpClient.HttpClientTransport { CertificateExceptions = _exceptions };

    protected override ICertificateExceptions CertificateExceptions => _exceptions;
}
