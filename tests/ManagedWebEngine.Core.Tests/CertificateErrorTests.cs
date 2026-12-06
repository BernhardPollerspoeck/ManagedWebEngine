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

        // "Advanced" opens the certificate's details and the way on; the taller frame shows all of it, down to the continue link.
        var frame = await OpenAdvancedAsync(height: 900);
        Assert.Equal((185, 28, 28), PixelOf(frame, 5, 5));
        SaveScreenshot(frame, "warning-page.png");
        await _connection!.SendAsync(new FrameAck(Page, frame.FrameId), TestContext.Current.CancellationToken);
        var text = await PageTextAsync();
        Assert.Contains("localhost", text.Text, StringComparison.Ordinal);
        Assert.Contains("CN=localhost, O=Test Router", text.Text, StringComparison.Ordinal);
        Assert.Contains(string.Join(':', server.Fingerprint[..16].Chunk(2).Select(pair => new string(pair))), text.Text, StringComparison.Ordinal);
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
        var loaded = await ReadUntilAsync(m => m is ConsoleMessage { Text: "echo hi" });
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
        var advanced = await OpenAdvancedAsync(height: 900);
        SaveScreenshot(advanced, "warning-page-hsts.png");
        await _connection!.SendAsync(new FrameAck(Page, advanced.FrameId), TestContext.Current.CancellationToken);
        var text = await PageTextAsync();
        Assert.Contains("HSTS", text.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(text.Links, l => l.Text.StartsWith("Continue", StringComparison.Ordinal));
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

    /// <summary>
    /// Clicks "Advanced" (its box from the accessibility tree) and returns the first frame with the details open, with the
    /// viewport <paramref name="height"/> px tall (a screenshot shows the whole page then).
    /// </summary>
    private async Task<FrameReady> OpenAdvancedAsync(int height = 600)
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
                await _connection!.SendAsync(new Resize(Page, 800, height + 1, 1), TestContext.Current.CancellationToken);
                await _connection.SendAsync(new Resize(Page, 800, height, 1), TestContext.Current.CancellationToken);
                return (FrameReady)(await ReadUntilAsync(m => m is FrameReady { Width: 800 } frame && frame.Height == height, acknowledgeLast: false))[^1];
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
