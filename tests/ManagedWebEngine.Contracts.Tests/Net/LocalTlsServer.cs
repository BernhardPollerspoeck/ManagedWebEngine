using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManagedWebEngine.Contracts.Tests.Net;

/// <summary>
/// A local https and wss server (Kestrel on the loopback address, reached as "localhost") with a certificate the test makes
/// (#1300): self-signed, expired or for another name, so every request meets a certificate error unless the transport's
/// exception list allows it. Pages are served from <see cref="Pages"/> (text/html, else 404), "/echo" is a WebSocket echo,
/// and every request's path is recorded in <see cref="Received"/>.
/// </summary>
internal sealed class LocalTlsServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private LocalTlsServer(WebApplication app, X509Certificate2 certificate)
    {
        _app = app;
        Certificate = certificate;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>The certificate's SHA-256 fingerprint, upper-case hex.</summary>
    public string Fingerprint => Certificate.GetCertHashString(HashAlgorithmName.SHA256);

    public int Port { get; private set; }

    public ConcurrentDictionary<string, (string Body, string? Hsts)> Pages { get; } = new();

    public ConcurrentQueue<string> Received { get; } = new();

    public string Url(string path) => $"https://localhost:{Port}{path}";

    public string WebSocketUrl(string path) => $"wss://localhost:{Port}{path}";

    /// <summary>A self-signed certificate for <paramref name="name"/>, valid from <paramref name="notBefore"/> to <paramref name="notAfter"/>.</summary>
    public static X509Certificate2 CreateCertificate(string name, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}, O=Test Router", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(notBefore, notAfter);
        // Through PKCS#12, so the private key is usable by the TLS stack on every platform.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), null);
    }

    /// <summary>A self-signed certificate for localhost, valid from yesterday to tomorrow: untrusted, nothing else.</summary>
    public static X509Certificate2 SelfSigned() => CreateCertificate("localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

    public static async Task<LocalTlsServer> StartAsync(X509Certificate2 certificate)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        var app = builder.Build();
        app.UseWebSockets();
        var server = new LocalTlsServer(app, certificate);
        app.Run(server.HandleAsync);
        await app.StartAsync();
        server.Port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        return server;
    }

    private async Task HandleAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? "/";
        Received.Enqueue(path);
        if (path == "/echo" && context.WebSockets.IsWebSocketRequest)
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[4096];
            while (true)
            {
                var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    return;
                }

                await socket.SendAsync(buffer.AsMemory(0, result.Count), result.MessageType, result.EndOfMessage, CancellationToken.None);
            }
        }

        if (!Pages.TryGetValue(path, out var page))
        {
            context.Response.StatusCode = 404;
            return;
        }

        if (page.Hsts is { } hsts)
        {
            context.Response.Headers["Strict-Transport-Security"] = hsts;
        }

        context.Response.ContentType = path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "text/html; charset=utf-8";
        await context.Response.WriteAsync(page.Body);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Certificate.Dispose();
    }

    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
