using System.Text;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Net;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using SkiaSharp;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The certificate error page (#1300), end to end through the engine's messages with the real HTTP and WebSocket transports
/// against local https and wss servers whose certificates the test makes (self-signed, expired, for another name), and the
/// real parser, style engine, layout, paint and scripts.
/// </summary>
public sealed class CertificateErrorTests : IAsyncDisposable
{
    private static readonly PageId Page = new(1);
    private static readonly NavigationId Navigation = new(1);

    private readonly List<LocalTlsServer> _servers = [];
    private readonly CertificateExceptionList _exceptions = new();
    private IEngineConnection? _connection;
    private IAsyncEnumerator<EngineMessage>? _messages;

    [Fact]
    public async Task An_invalid_certificate_shows_the_warning_page_and_back_goes_through_the_host()
    {
        var server = await StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/index.html"] = ("<body style=\"background:#00ff00\"><p>the router</p></body>", null);

        var messages = await OpenAsync(new Switch(Validating()), server.Url("/index.html"));

        var failed = Assert.Single(messages.OfType<NavigationFailed>());
        Assert.Equal(NavigationError.Certificate, failed.Error);
        Assert.Contains("not trusted", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(messages, m => m is NavigationCommitted);
        Assert.Contains(messages, m => m is TitleChanged { Title: "Your connection is not private" });
        Assert.DoesNotContain("/index.html", server.Received);

        // "Advanced" opens the certificate's details and the way on.
        var frame = await OpenAdvancedAsync();
        Assert.Equal((185, 28, 28), PixelOf(frame, 5, 5));
        SaveScreenshot(frame, "warning-page.png");
        await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
        var text = await PageTextAsync();
        Assert.Contains("localhost", text.Text, StringComparison.Ordinal);
        Assert.Contains("CN=localhost, O=Test Router", text.Text, StringComparison.Ordinal);
        Assert.Contains(string.Join(':', server.Fingerprint.Chunk(2).Select(pair => new string(pair))), text.Text, StringComparison.Ordinal);
        Assert.Contains(text.Links, l => l.Text == "Continue to localhost (unsafe)");

        // "Back to safety" asks the host to leave the page; the engine does not navigate.
        var back = await ClickLinkAsync("Back to safety", m => m is UnsafeUrlBackRequested);
        Assert.Equal(new UnsafeUrlBackRequested(Page, server.Url("/index.html")), back[^1]);
        Assert.DoesNotContain(back, m => m is CertificateErrorContinueRequested or UnsafeUrlContinueRequested);
    }

    [Fact]
    public async Task Continue_after_the_hosts_consent_loads_the_page_its_subresources_and_websockets_and_another_certificate_warns_again()
    {
        var server = await StartAsync(LocalTlsServer.SelfSigned());
        var other = await StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/index.html"] = ($$"""
            <body><p>the router</p><script src="/app.js"></script>
            <script>fetch('{{other.Url("/data.json")}}').catch(() => {});</script></body>
            """, null);
        server.Pages["/app.js"] = ($$"""
            var socket = new WebSocket('{{server.WebSocketUrl("/echo")}}');
            socket.onopen = () => socket.send('hi');
            socket.onmessage = e => console.log('echo ' + e.data);
            socket.onclose = e => console.log('closed ' + e.code);
            """, null);
        other.Pages["/index.html"] = ("<body><p>another certificate</p></body>", null);
        await OpenAsync(new Switch(Validating()), server.Url("/index.html"));
        var advanced = await OpenAdvancedAsync();
        await _connection!.SendAsync(new FrameAck(Page, advanced.FrameId), TestContext.Current.CancellationToken);

        var requested = (CertificateErrorContinueRequested)(await ClickLinkAsync("Continue to localhost (unsafe)",
            m => m is CertificateErrorContinueRequested))[^1];
        Assert.Equal(server.Url("/index.html"), requested.Url);
        Assert.Equal("localhost", requested.Host);
        Assert.Equal(CertificateErrorKind.Untrusted, requested.Reason);
        Assert.Equal(server.Fingerprint, requested.Sha256Fingerprint);
        Assert.Equal("CN=localhost, O=Test Router", requested.Subject);
        Assert.DoesNotContain("/index.html", server.Received);

        // The host agrees: the page, its script and its WebSocket of the same certificate load; the other server's certificate
        // on the same host does not, with a console error naming the reason.
        await _connection.SendAsync(new ContinueWithCertificateError(Page, requested.Url, requested.Host, requested.Sha256Fingerprint),
            TestContext.Current.CancellationToken);
        List<EngineMessage> loaded;
        try
        {
            loaded = await ReadUntilAsync(m => m is ConsoleMessage { Text: "echo hi" });
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(exception.Message + " / received: " + string.Join(",", server.Received));
        }
        var committed = Assert.Single(loaded.OfType<NavigationCommitted>());
        Assert.Equal(Navigation, committed.Navigation);
        Assert.True(committed.CertificateErrorAllowed);
        Assert.Contains("/app.js", server.Received);
        Assert.Contains("/echo", server.Received);
        if (!loaded.Any(IsCertificateConsoleError))
        {
            loaded.AddRange(await ReadUntilAsync(IsCertificateConsoleError));
        }

        Assert.Empty(other.Received);

        // A different certificate on the same host warns again.
        var again = await NavigateAsync(new NavigationId(2), other.Url("/index.html"));
        Assert.Equal(NavigationError.Certificate, Assert.Single(again.OfType<NavigationFailed>()).Error);
        Assert.Empty(other.Received);
    }

    [Fact]
    public async Task An_hsts_host_gets_no_continue()
    {
        var server = await StartAsync(LocalTlsServer.SelfSigned());
        server.Pages["/hsts.html"] = ("<body><p>strict</p></body>", "max-age=3600");
        server.Pages["/index.html"] = ("<body><p>the router</p></body>", null);
        // First over a connection that trusts the certificate, so the engine notes the host's HSTS header (it ignores the header
        // over a certificate it was only allowed through).
        var transport = new Switch(Trusting(server));
        await OpenAsync(transport, server.Url("/hsts.html"), until: m => m is NavigationCommitted);
        await ReadUntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
        transport.Current = Validating();

        var messages = await NavigateAsync(new NavigationId(2), server.Url("/index.html"));

        Assert.Equal(NavigationError.Certificate, Assert.Single(messages.OfType<NavigationFailed>()).Error);
        var advanced = await OpenAdvancedAsync();
        await _connection!.SendAsync(new FrameAck(Page, advanced.FrameId), TestContext.Current.CancellationToken);
        var text = await PageTextAsync();
        Assert.Contains("HSTS", text.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(text.Links, l => l.Text.StartsWith("Continue", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("expired", CertificateErrorReason.Expired)]
    [InlineData("not yet valid", CertificateErrorReason.NotYetValid)]
    [InlineData("other name", CertificateErrorReason.NameMismatch)]
    [InlineData("self-signed", CertificateErrorReason.Untrusted)]
    public async Task The_transports_name_the_reason_and_accept_exactly_an_allowed_certificate(string kind, CertificateErrorReason reason)
    {
        var now = DateTimeOffset.UtcNow;
        var certificate = kind switch
        {
            "expired" => LocalTlsServer.CreateCertificate("localhost", now.AddDays(-10), now.AddDays(-1)),
            "not yet valid" => LocalTlsServer.CreateCertificate("localhost", now.AddDays(1), now.AddDays(10)),
            "other name" => LocalTlsServer.CreateCertificate("router.example", now.AddDays(-1), now.AddDays(1)),
            _ => LocalTlsServer.SelfSigned(),
        };
        var server = await StartAsync(certificate);
        server.Pages["/"] = ("ok", null);
        using var http = new HttpClientTransport { CertificateExceptions = _exceptions };
        var webSockets = new ClientWebSocketTransport { CertificateExceptions = _exceptions };
        var token = TestContext.Current.CancellationToken;

        var refused = await Assert.ThrowsAsync<NetException>(() => http.SendAsync(Get(server.Url("/")), token));
        Assert.Equal(NetErrorKind.Tls, refused.Kind);
        Assert.Equal(new CertificateError("localhost", reason, server.Certificate.Issuer, server.Certificate.Subject,
            new DateTimeOffset(server.Certificate.NotBefore.ToUniversalTime()), new DateTimeOffset(server.Certificate.NotAfter.ToUniversalTime()),
            server.Fingerprint), refused.Certificate);
        var refusedSocket = await Assert.ThrowsAsync<NetException>(() => webSockets.ConnectAsync(new WebSocketRequest(Fakes.Url(server.WebSocketUrl("/echo"))), token));
        Assert.Equal(reason, refusedSocket.Certificate?.Reason);

        // Another host's exception and another fingerprint do not count; exactly this one does.
        _exceptions.Allow("127.0.0.1", server.Fingerprint);
        _exceptions.Allow("localhost", new string('A', 64));
        await Assert.ThrowsAsync<NetException>(() => http.SendAsync(Get(server.Url("/")), token));
        _exceptions.Allow("localhost", server.Fingerprint);
        await using var response = await http.SendAsync(Get(server.Url("/")), token);
        Assert.Equal(200, response.Status);
        Assert.True(response.CertificateErrorAllowed);
        await using var socket = await webSockets.ConnectAsync(new WebSocketRequest(Fakes.Url(server.WebSocketUrl("/echo"))), token);
        await socket.SendAsync(WebSocketMessageType.Text, Encoding.UTF8.GetBytes("hi"), token);
        Assert.Equal("hi", Encoding.UTF8.GetString((await socket.ReceiveAsync(token)).Data.Span));
    }

    public async ValueTask DisposeAsync()
    {
        if (_messages is not null)
        {
            await _messages.DisposeAsync();
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        foreach (var server in _servers)
        {
            await server.DisposeAsync();
        }
    }

    private static bool IsCertificateConsoleError(EngineMessage message) =>
        message is ConsoleMessage { Level: ConsoleLevel.Error } line && line.Text.Contains("(Untrusted)", StringComparison.Ordinal);

    private static HttpRequest Get(string url) => new(Fakes.Url(url), "GET", new HeaderList());

    private async Task<LocalTlsServer> StartAsync(System.Security.Cryptography.X509Certificates.X509Certificate2 certificate)
    {
        var server = await LocalTlsServer.StartAsync(certificate);
        _servers.Add(server);
        return server;
    }

    private HttpClientTransport Validating() => new() { CertificateExceptions = _exceptions };

    // The TLS test hook: trusts the server's own certificate, as if it were valid.
    private static HttpClientTransport Trusting(LocalTlsServer server) => new(handler =>
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
            certificate is not null && certificate.GetCertHashString() == server.Certificate.Thumbprint);

    private async Task<List<EngineMessage>> OpenAsync(Switch http, string url, Func<EngineMessage, bool>? until = null)
    {
        var paint = new SkiaPaintBackend();
        var services = Fakes.Services() with
        {
            Http = http,
            WebSockets = new ClientWebSocketTransport { CertificateExceptions = _exceptions },
            CertificateExceptions = _exceptions,
            Html = new AngleSharpHtmlParser(),
            CssParser = new AngleSharpCssParser(),
            StyleEngine = parser => new AngleSharpStyleEngine(parser),
            Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
            Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
            LineBreaker = new UnicodeLineBreaker(),
            Layout = layout => new LayoutEngine(layout),
            FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
            PaintPhase = new PaintPhase(),
            Paint = paint,
            Compositor = new LayerCompositor(paint),
            Script = new JintScriptEngine(),
        };
        _connection = InProcessEngine.Start(services);
        _messages = _connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await _connection.SendAsync(new CreatePage(Page, 800, 600, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(Page, Navigation, url), TestContext.Current.CancellationToken);
        return await ReadUntilAsync(until ?? (m => m is LoadStateChanged { State: LoadState.Complete }));
    }

    private async Task<List<EngineMessage>> NavigateAsync(NavigationId navigation, string url)
    {
        await _connection!.SendAsync(new Navigate(Page, navigation, url), TestContext.Current.CancellationToken);
        return await ReadUntilAsync(m => m is LoadStateChanged { State: LoadState.Complete } state && state.Navigation == navigation);
    }

    /// <summary>Clicks "Advanced" (its box from the accessibility tree) and returns the first frame with the details open.</summary>
    private async Task<FrameReady> OpenAdvancedAsync()
    {
        var tree = (AccessibilityTree)(await SendUntilAsync(new GetAccessibilityTree(Page, 7), m => m is AccessibilityTree))[^1];
        // The summary, or the run of text in it.
        var summary = tree.Nodes.Where(n => n.Name.Contains("Advanced", StringComparison.Ordinal) && n.Width > 0)
            .OrderBy(n => n.Role == "text" ? 1 : 0).FirstOrDefault();
        Assert.True(summary.Width > 0, string.Join(" | ", tree.Nodes.Select(n => $"{n.Role}:{n.Name}")));
        await ClickAsync(summary.X + summary.Width / 2, summary.Y + summary.Height / 2, m => m is FrameReady);
        // Wait for the frame that shows the opened details: the page text has the fingerprint then.
        while (true)
        {
            if ((await PageTextAsync()).Text.Contains("SHA-256 fingerprint", StringComparison.Ordinal))
            {
                await _connection!.SendAsync(new Resize(Page, 800, 601, 1), TestContext.Current.CancellationToken);
                await _connection.SendAsync(new Resize(Page, 800, 600, 1), TestContext.Current.CancellationToken);
                return (FrameReady)(await ReadUntilAsync(m => m is FrameReady { Width: 800, Height: 600 }, acknowledgeLast: false))[^1];
            }

            await ReadUntilAsync(m => m is FrameReady);
        }
    }

    private async Task<PageText> PageTextAsync() => (PageText)(await SendUntilAsync(new GetPageText(Page, 1), m => m is PageText))[^1];

    /// <summary>Clicks the middle of the page's link with <paramref name="text"/> (its box from the page text).</summary>
    private async Task<List<EngineMessage>> ClickLinkAsync(string text, Func<EngineMessage, bool> until)
    {
        var link = Assert.Single((await PageTextAsync()).Links, l => l.Text == text);
        return await ClickAsync(link.X + link.Width / 2, link.Y + link.Height / 2, until);
    }

    private async Task<List<EngineMessage>> ClickAsync(float x, float y, Func<EngineMessage, bool> until)
    {
        await _connection!.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0),
            TestContext.Current.CancellationToken);
        return await SendUntilAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 50), until);
    }

    private async Task<List<EngineMessage>> SendUntilAsync(HostMessage command, Func<EngineMessage, bool> until)
    {
        await _connection!.SendAsync(command, TestContext.Current.CancellationToken);
        return await ReadUntilAsync(until);
    }

    private (int R, int G, int B) PixelOf(FrameReady frame, int x, int y)
    {
        var pixels = _connection!.Frames.GetPixels(frame.Buffer);
        var i = y * frame.Buffer.Stride + x * 4;
        return (pixels[i + 2], pixels[i + 1], pixels[i]);
    }

    /// <summary>Writes the frame as PNG to <c>screenshots/certificate-error/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private void SaveScreenshot(FrameReady frame, string name)
    {
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "certificate-error");
        Directory.CreateDirectory(target);
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, _connection!.Frames.GetPixels(frame.Buffer), frame.Buffer.Stride);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(target, name), png.ToArray());
    }

    /// <summary>Reads messages, acknowledging frames, until one matches; the matching frame is left unacknowledged if asked.</summary>
    private async Task<List<EngineMessage>> ReadUntilAsync(Func<EngineMessage, bool> until, bool acknowledgeLast = true)
    {
        var messages = new List<EngineMessage>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var next = _messages!.MoveNextAsync().AsTask();
            if (await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token)) != next || !await next)
            {
                throw new TimeoutException("No matching message from the engine; got: "
                    + string.Join(", ", messages.Where(m => m is not FrameReady).Select(m => m is ConsoleMessage c ? "console: " + c.Text : m is TitleChanged t ? "title: " + t.Title : m.GetType().Name)));
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            messages.Add(message);
            var matched = until(message);
            if ((!matched || acknowledgeLast) && message is FrameReady frame)
            {
                await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
            }

            if (matched)
            {
                return messages;
            }
        }
    }

    /// <summary>The engine's HTTP transport, switched by the test (the HSTS test first trusts the certificate).</summary>
    private sealed class Switch(IHttpTransport current) : IHttpTransport
    {
        public IHttpTransport Current { get; set; } = current;

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken) => Current.SendAsync(request, cancellationToken);
    }
}
