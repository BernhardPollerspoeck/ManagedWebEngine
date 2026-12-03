using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.Cookies;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Mixed content and HSTS in the resource loader (#1193) with the real HTTP transport against a local https server (Kestrel,
/// a self-signed certificate the transport's TLS test hook trusts) and a local http server. The test hook connects every host
/// name to the loopback server of the URL's port, so "secure.test" and its subdomains reach the local servers and are not
/// loopback hosts, which would be potentially trustworthy.
/// </summary>
public sealed class MixedContentAndHstsTests : IAsyncDisposable
{
    private readonly X509Certificate2 _certificate = CreateCertificate();
    private readonly LocalHttpServer _http;
    private readonly ConcurrentQueue<string> _https = new();
    private readonly List<(ConsoleLevel Level, string Text)> _console = [];
    private readonly HstsStore _hsts = new();
    private WebApplication? _app;
    private int _httpsPort;
    private ResourceLoader _loader = null!;

    public MixedContentAndHstsTests()
    {
        _http = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", "insecure", ("Content-Type", "text/html")));
    }

    private async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(_certificate)));
        _app = builder.Build();
        _app.Run(async context =>
        {
            _https.Enqueue(context.Request.Host.Host + context.Request.Path);
            switch (context.Request.Path.Value)
            {
                case "/hsts":
                    context.Response.Headers["Strict-Transport-Security"] = "max-age=3600; includeSubDomains";
                    break;
                case "/hsts-host-only":
                    context.Response.Headers["Strict-Transport-Security"] = "max-age=3600";
                    break;
            }

            context.Response.ContentType = "text/html";
            await context.Response.WriteAsync("secure");
        });
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _httpsPort = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        var transport = new HttpClientTransport(handler =>
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate is not null && certificate.GetCertHashString() == _certificate.Thumbprint;
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            };
        });
        _loader = new ResourceLoader(transport, new InMemoryCookieStore(), hsts: _hsts,
            console: (level, text, _) => { lock (_console) { _console.Add((level, text)); } });
    }

    public async ValueTask DisposeAsync()
    {
        await _http.DisposeAsync();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _certificate.Dispose();
    }

    private static Origin SecurePage => Fakes.Url("https://secure.test/").Origin;

    private Task<LoadedResource> Load(string url, RequestDestination destination, Origin? client) =>
        _loader.LoadAsync(Fakes.Url(url), destination, CookieContext.Subresource(Fakes.Url("https://secure.test/")),
            TestContext.Current.CancellationToken, client: client);

    [Fact]
    public async Task An_insecure_image_of_an_https_page_is_upgraded_to_https_with_a_console_warning()
    {
        await StartAsync();

        var resource = await Load($"http://images.test:{_httpsPort}/logo.png", RequestDestination.Image, SecurePage);

        Assert.Equal($"https://images.test:{_httpsPort}/logo.png", resource.Url.Href);
        Assert.Equal("secure", System.Text.Encoding.UTF8.GetString(resource.Body));
        Assert.Equal(["images.test/logo.png"], _https);
        var (level, text) = Assert.Single(_console);
        Assert.Equal(ConsoleLevel.Warn, level);
        Assert.Contains("upgraded", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(RequestDestination.Other, "script")]
    [InlineData(RequestDestination.Style, "style sheet")]
    [InlineData(RequestDestination.Font, "font")]
    [InlineData(RequestDestination.Document, "frame")]
    public async Task Insecure_scripts_styles_fonts_and_iframes_of_an_https_page_are_blocked_with_a_console_error(
        RequestDestination destination, string what)
    {
        await StartAsync();
        var type = destination == RequestDestination.Other ? NetworkResourceType.Script : (NetworkResourceType?)null;

        var exception = await Assert.ThrowsAsync<NetException>(() => _loader.LoadAsync(
            Fakes.Url($"http://cdn.test:{_http.Port}/resource"), destination, CookieContext.Subresource(Fakes.Url("https://secure.test/")),
            TestContext.Current.CancellationToken, type: type, client: SecurePage));

        Assert.Empty(_http.Received);
        Assert.Contains("Mixed Content", exception.Message, StringComparison.Ordinal);
        var (level, text) = Assert.Single(_console);
        Assert.Equal(ConsoleLevel.Error, level);
        Assert.Contains($"insecure {what} http://cdn.test:{_http.Port}/resource", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_insecure_fetch_of_an_https_page_is_blocked_and_a_localhost_url_and_the_requests_of_an_http_page_are_allowed()
    {
        await StartAsync();
        var policy = new RequestPolicy(SecurePage, RequestMode.NoCors, RequestCredentials.Include);

        await Assert.ThrowsAsync<NetException>(() => _loader.LoadAsync(Fakes.Url($"http://cdn.test:{_http.Port}/data"),
            RequestDestination.Other, CookieContext.Subresource(Fakes.Url("https://secure.test/")), TestContext.Current.CancellationToken,
            new DocumentRequest("GET", [], null), policy));
        var local = await Load(_http.Url("/local.js"), RequestDestination.Other, SecurePage);
        var plain = await Load($"http://cdn.test:{_http.Port}/plain.js", RequestDestination.Other, Fakes.Url("http://plain.test/").Origin);

        Assert.Equal("insecure", System.Text.Encoding.UTF8.GetString(local.Body));
        Assert.Equal("insecure", System.Text.Encoding.UTF8.GetString(plain.Body));
        Assert.Equal(["/local.js", "/plain.js"], _http.Received.Select(request => request.Target));
    }

    [Fact]
    public async Task After_an_hsts_header_a_top_level_navigation_and_requests_to_the_host_and_its_subdomains_go_over_https()
    {
        await StartAsync();

        await Load($"https://secure.test:{_httpsPort}/hsts", RequestDestination.Document, null);
        var page = await Load($"http://secure.test:{_httpsPort}/page.html", RequestDestination.Document, null);
        var sub = await Load($"http://www.secure.test:{_httpsPort}/style.css", RequestDestination.Style, null);

        Assert.Equal($"https://secure.test:{_httpsPort}/page.html", page.Url.Href);
        Assert.Equal($"https://www.secure.test:{_httpsPort}/style.css", sub.Url.Href);
        Assert.Equal(["secure.test/hsts", "secure.test/page.html", "www.secure.test/style.css"], _https);
        Assert.Empty(_http.Received);
        Assert.Empty(_console);
    }

    [Fact]
    public async Task Without_include_subdomains_the_subdomains_of_the_host_stay_on_http()
    {
        await StartAsync();

        await Load($"https://only.test:{_httpsPort}/hsts-host-only", RequestDestination.Document, null);
        var sub = await Load($"http://www.only.test:{_http.Port}/", RequestDestination.Document, null);

        Assert.Equal("http", sub.Url.Scheme);
        Assert.True(_hsts.IsKnownHost("only.test"));
        Assert.False(_hsts.IsKnownHost("www.only.test"));
        Assert.Single(_http.Received);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=secure.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("secure.test");
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Through PKCS#12, so the private key is usable by the TLS stack on every platform.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }
}
