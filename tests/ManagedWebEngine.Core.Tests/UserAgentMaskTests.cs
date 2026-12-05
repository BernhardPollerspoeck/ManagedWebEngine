using System.Globalization;
using System.Text;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using SkiaSharp;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The browser identity of #1274, end to end through the engine's messages: the own identity on every request and in
/// <c>navigator</c>, the masked (Firefox) one only for a site of the host's mask list and on the test page, the mask events,
/// and the mask warning page with its buttons.
/// </summary>
public sealed class UserAgentMaskTests : IAsyncDisposable
{
    private static readonly PageId Page = new(1);
    private static readonly PageId OtherPage = new(2);
    private static readonly NavigationId Navigation = new(1);

    private static readonly UserAgentOptions Options = new() { FirefoxVersion = 150 };
    private static readonly string Own = UserAgents.Own(Options).UserAgent;
    private static readonly string Masked = UserAgents.Masked(Options).UserAgent;

    // A page with a third-party style sheet, a cross-site iframe (with an image of its own), a fetch, a WebSocket and a worker that
    // fetches; its title shows navigator.userAgent.
    private const string RichPage = """
        <!DOCTYPE html><title>loading</title>
        <link rel="stylesheet" href="https://cdn.other.test/a.css">
        <iframe src="https://frame.other.test/frame.html"></iframe>
        <script>
          fetch('https://a.test/report?' + encodeURIComponent(navigator.userAgent)).catch(() => {});
          fetch('https://api.other.test/data').catch(() => {});
          new WebSocket('wss://ws.other.test/socket');
          new Worker('worker.js');
        </script>
        """;

    private readonly Network _network = new()
    {
        ["https://a.test/index.html"] = RichPage,
        ["https://a.test/plain.html"] = "<!DOCTYPE html><title>plain</title><p>plain page</p>",
        ["https://a.test/worker.js"] = "fetch('https://api.other.test/from-worker').catch(() => {});",
        ["https://frame.other.test/frame.html"] = "<!DOCTYPE html><link rel=\"stylesheet\" href=\"https://cdn.other.test/frame.css\">",
        ["https://b.test/index.html"] = "<!DOCTYPE html><title>b</title><link rel=\"stylesheet\" href=\"https://cdn.other.test/b.css\">",
    };

    private IEngineConnection? _connection;
    private (FrameReady Frame, byte[] Pixels)? _lastFrame;
    private IAsyncEnumerator<EngineMessage>? _messages;

    private static readonly string[] RichRequests =
    [
        "https://a.test/index.html", "https://cdn.other.test/a.css", "https://frame.other.test/frame.html",
        "https://cdn.other.test/frame.css", "https://api.other.test/data", "wss://ws.other.test/socket", "https://a.test/worker.js",
        "https://api.other.test/from-worker",
    ];

    // The request the page's script made with navigator.userAgent as its query: its User-Agent header.
    private List<string> ReportedWith(string userAgent) =>
        [.. _network.All.Where(r => r.Url.StartsWith("https://a.test/report?", StringComparison.Ordinal)
            && Uri.UnescapeDataString(r.Url["https://a.test/report?".Length..]) == userAgent).Select(r => r.UserAgent)];

    [Fact]
    public async Task Without_the_site_on_the_mask_list_every_request_and_navigator_carry_the_own_identity()
    {
        await StartAsync();

        var messages = await NavigateAsync(Page, "https://a.test/index.html");
        await _network.WaitForAsync(RichRequests);

        Assert.All(RichRequests, url => Assert.Equal([Own], _network.UserAgentsOf(url)));
        Assert.DoesNotContain(_network.All, request => request.UserAgent.Contains("Mozilla", StringComparison.Ordinal));
        Assert.DoesNotContain(_network.All, request => request.HasClientHints);
        // navigator.userAgent is the header.
        Assert.Equal([Own], ReportedWith(Own));
        Assert.DoesNotContain(messages, m => m is UserAgentMaskActive or UserAgentMaskEnded);
    }

    [Fact]
    public async Task A_listed_site_is_masked_for_all_requests_until_the_page_leaves_it_and_other_pages_stay_own()
    {
        await StartAsync();
        await SendAsync(new SetUserAgentMasks(Page, [new("a.test")]));

        var messages = await NavigateAsync(Page, "https://a.test/index.html");
        await _network.WaitForAsync(RichRequests);

        // Third-party hosts, the cross-site iframe, fetch, the WebSocket handshake and the worker: all masked.
        Assert.All(RichRequests, url => Assert.Equal([Masked], _network.UserAgentsOf(url)));
        Assert.Equal([Masked], ReportedWith(Masked));
        Assert.Contains(new UserAgentMaskActive(Page, "a.test", Masked), messages);

        // Another site: its document request (by the target's site) and everything after it carry the own identity again.
        var left = await NavigateAsync(Page, "https://b.test/index.html", until: m => m is UserAgentMaskEnded);
        Assert.Equal(new UserAgentMaskEnded(Page, "a.test"), left[^1]);
        await _network.WaitForAsync(["https://cdn.other.test/b.css"]);
        Assert.Equal([Own], _network.UserAgentsOf("https://b.test/index.html"));
        Assert.Equal([Own], _network.UserAgentsOf("https://cdn.other.test/b.css"));

        // Another page of the engine on another site, with the same list: own.
        await SendAsync(new CreatePage(OtherPage, 400, 300, 1));
        await SendAsync(new SetUserAgentMasks(OtherPage, [new("a.test")]));
        _network.ClearRequests();
        await SendAsync(new Navigate(OtherPage, Navigation, "https://b.test/index.html"));
        await _network.WaitForAsync(["https://cdn.other.test/b.css"]);
        Assert.All(_network.All, request => Assert.Equal(Own, request.UserAgent));
    }

    [Fact]
    public async Task The_test_page_is_masked_for_all_its_requests_without_events()
    {
        await StartAsync();
        await SendAsync(new SetUserAgentMaskTest(Page, true));

        var messages = await NavigateAsync(Page, "https://a.test/index.html");
        await _network.WaitForAsync(RichRequests);

        Assert.All(RichRequests, url => Assert.Equal([Masked], _network.UserAgentsOf(url)));
        Assert.Equal([Masked], ReportedWith(Masked));
        var later = await NavigateAsync(Page, "https://b.test/index.html");
        Assert.Equal([Masked], _network.UserAgentsOf("https://b.test/index.html"));
        Assert.DoesNotContain(messages.Concat(later), m => m is UserAgentMaskActive or UserAgentMaskEnded or UserAgentMaskRequested);
    }

    [Fact]
    public async Task Navigator_shows_the_values_of_each_identity()
    {
        _network["https://a.test/navigator.html"] = """
            <!DOCTYPE html><title>loading</title><script>
              const n = navigator;
              fetch('/report?' + encodeURIComponent([n.userAgent, n.appName, n.appCodeName, n.product, n.appVersion, n.platform, JSON.stringify(n.vendor),
                n.productSub, String(n.oscpu), 'oscpu' in n, typeof n.userAgentData].join('|'))).catch(() => {});
            </script>
            """;
        await StartAsync();
        var own = UserAgents.Own(Options);
        var masked = UserAgents.Masked(Options);

        var ownTitle = await TitleOfAsync(Page, "https://a.test/navigator.html");
        Assert.Equal($"{own.UserAgent}|Netscape|Mozilla|Gecko|{own.AppVersion}|{own.Platform}|\"\"|20100101|undefined|false|undefined", ownTitle);

        await SendAsync(new SetUserAgentMasks(Page, [new("a.test")]));
        var maskedTitle = await TitleOfAsync(Page, "https://a.test/navigator.html");
        Assert.Equal($"{masked.UserAgent}|Netscape|Mozilla|Gecko|{masked.AppVersion}|{masked.Platform}|\"\"|20100101|{masked.Oscpu}|true|undefined",
            maskedTitle);
        Assert.Equal([Masked], _network.UserAgentsOf("https://a.test/navigator.html"));
    }

    [Fact]
    public async Task The_warning_page_shows_in_place_and_continue_goes_through_the_host()
    {
        await StartAsync();
        await NavigateAsync(Page, "https://a.test/plain.html");

        var shown = await SendUntilAsync(new ShowUserAgentMaskWarning(Page), m => m is LoadStateChanged { State: LoadState.Complete });
        Assert.DoesNotContain(shown, m => m is NavigationStarted or NavigationCommitted or NavigationFailed);
        var html = ((DocumentSerialized)(await SendUntilAsync(new SerializeDocument(Page, 1), m => m is DocumentSerialized))[^1]).Html;
        Assert.Contains("data-slot=\"site\">a.test<", html, StringComparison.Ordinal);
        Assert.Contains("data-slot=\"own-name\">ManagedWebEngine<", html, StringComparison.Ordinal);
        Assert.Contains("data-slot=\"mask-name\">Firefox<", html, StringComparison.Ordinal);
        Assert.Contains($"data-slot=\"own-ua\">{Own}<", html, StringComparison.Ordinal);
        Assert.Contains($"data-slot=\"mask-ua\">{Masked}<", html, StringComparison.Ordinal);
        SaveScreenshot("warning-page.png");

        // "Continue as Firefox" by mouse: the engine asks the host and does not mask on its own.
        var accept = await ButtonsAsync();
        var requested = await ClickAsync(accept[0], m => m is UserAgentMaskRequested);
        Assert.Equal(new UserAgentMaskRequested(Page, "a.test", Own, Masked), requested[^1]);
        Assert.Equal([Own], _network.UserAgentsOf("https://a.test/plain.html"));

        // The host adds the site: the warning page's URL loads masked, in place, and the mask is active.
        var loaded = await SendUntilAsync(new SetUserAgentMasks(Page, [new("a.test")]), m => m is UserAgentMaskActive);
        Assert.Contains(new NavigationCommitted(Page, Navigation, "https://a.test/plain.html", 200), loaded);
        Assert.Equal(new UserAgentMaskActive(Page, "a.test", Masked), loaded[^1]);
        Assert.Equal([Own, Masked], _network.UserAgentsOf("https://a.test/plain.html"));
    }

    [Fact]
    public async Task Cancel_by_keyboard_loads_the_url_again_with_the_own_identity()
    {
        await StartAsync();
        await NavigateAsync(Page, "https://a.test/plain.html");
        await SendUntilAsync(new ShowUserAgentMaskWarning(Page), m => m is LoadStateChanged { State: LoadState.Complete });

        // Tab to "Continue", Tab to "Cancel", Enter.
        await KeyAsync("Tab");
        await KeyAsync("Tab");
        await SendAsync(new KeyInput(Page, KeyAction.Down, "Enter", "Enter", Modifiers.None, false, 0));
        var reloaded = await ReadUntilAsync(m => m is NavigationCommitted);

        Assert.Equal(new NavigationCommitted(Page, Navigation, "https://a.test/plain.html", 200), reloaded[^1]);
        Assert.DoesNotContain(reloaded, m => m is UserAgentMaskRequested or UserAgentMaskActive);
        Assert.Equal([Own, Own], _network.UserAgentsOf("https://a.test/plain.html"));
    }

    [Theory]
    [InlineData("de-DE", "Als <span data-slot=\"mask-name\">Firefox</span> fortfahren", "lang=\"de\"")]
    [InlineData("de-AT", "Abbrechen", "Browser-Kennung")]
    [InlineData("en-US", "Continue as <span data-slot=\"mask-name\">Firefox</span>", "lang=\"en\"")]
    [InlineData("fr-FR", "Cancel", "Browser identity")]
    public void The_warning_page_is_german_under_a_german_ui_culture_and_english_otherwise(string culture, string text, string marker)
    {
        var html = Encoding.UTF8.GetString(UserAgentMaskWarningPage.Build(new CultureInfo(culture), "a<b.test", "Vandle", "own & ua", "mask ua"));

        Assert.Contains(text, html, StringComparison.Ordinal);
        Assert.Contains(marker, html, StringComparison.Ordinal);
        Assert.Contains("id=\"ua-mask-accept\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"ua-mask-cancel\"", html, StringComparison.Ordinal);
        // Every slot filled, HTML-encoded.
        Assert.Contains("data-slot=\"site\">a&lt;b.test<", html, StringComparison.Ordinal);
        Assert.Contains("data-slot=\"own-name\">Vandle<", html, StringComparison.Ordinal);
        Assert.Contains("data-slot=\"own-ua\">own &amp; ua<", html, StringComparison.Ordinal);
        Assert.Contains("data-slot=\"mask-ua\">mask ua<", html, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", html, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }

    private async Task StartAsync()
    {
        var paint = new SkiaPaintBackend();
        var services = Fakes.Services() with
        {
            Http = _network,
            WebSockets = _network,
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
            UserAgent = Options,
        };
        _connection = InProcessEngine.Start(services);
        _messages = _connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await SendUntilAsync(new CreatePage(Page, 800, 600, 1), m => m is PageCreated);
    }

    private Task<List<EngineMessage>> NavigateAsync(PageId page, string url, Func<EngineMessage, bool>? until = null) =>
        SendUntilAsync(new Navigate(page, Navigation, url), until ?? (m => m is LoadStateChanged { State: LoadState.Complete } && m.Page == page));

    // What the page's script reports: the query of its request to /report.
    private async Task<string> TitleOfAsync(PageId page, string url)
    {
        _network.ClearRequests();
        await NavigateAsync(page, url);
        await _network.WaitForReportAsync();
        return Uri.UnescapeDataString(_network.All.Single(r => r.Url.StartsWith("https://a.test/report?", StringComparison.Ordinal)).Url
            ["https://a.test/report?".Length..]);
    }

    private async Task<AccessibilityNode[]> ButtonsAsync()
    {
        var tree = (AccessibilityTree)(await SendUntilAsync(new GetAccessibilityTree(Page, 7), m => m is AccessibilityTree))[^1];
        return [.. tree.Nodes.Where(node => node.Role == "button")];
    }

    private async Task<List<EngineMessage>> ClickAsync(AccessibilityNode node, Func<EngineMessage, bool> until)
    {
        float x = node.X + node.Width / 2, y = node.Y + node.Height / 2;
        await SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
        return await SendUntilAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 50), until);
    }

    private async Task KeyAsync(string key)
    {
        await SendAsync(new KeyInput(Page, KeyAction.Down, key, key, Modifiers.None, false, 0));
        await SendAsync(new KeyInput(Page, KeyAction.Up, key, key, Modifiers.None, false, 0));
    }

    /// <summary>Writes the last frame as PNG to <c>screenshots/user-agent-mask/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private void SaveScreenshot(string name)
    {
        var (frame, pixels) = _lastFrame ?? throw new InvalidOperationException("No frame yet.");
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "user-agent-mask");
        Directory.CreateDirectory(target);
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, pixels, frame.Buffer.Stride);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(Path.Combine(target, name), png.ToArray());
    }

    private async Task SendAsync(HostMessage message) => await _connection!.SendAsync(message, TestContext.Current.CancellationToken);

    private async Task<List<EngineMessage>> SendUntilAsync(HostMessage command, Func<EngineMessage, bool> until)
    {
        await SendAsync(command);
        return await ReadUntilAsync(until);
    }

    /// <summary>Reads messages, acknowledging frames, until one matches.</summary>
    private async Task<List<EngineMessage>> ReadUntilAsync(Func<EngineMessage, bool> until)
    {
        var messages = new List<EngineMessage>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            var next = _messages!.MoveNextAsync().AsTask();
            if (await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token)) != next || !await next)
            {
                throw new TimeoutException("No matching message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            messages.Add(message);
            if (message is FrameReady frame)
            {
                _lastFrame = (frame, _connection!.Frames.GetPixels(frame.Buffer).ToArray());
                await _connection!.SendAsync(new FrameAck(message.Page, frame.FrameId), TestContext.Current.CancellationToken);
            }

            if (until(message))
            {
                return messages;
            }
        }
    }

    private sealed record Request(string Url, string UserAgent, bool HasClientHints);

    /// <summary>Serves pages by URL (anything else is a 404), refuses every WebSocket, and records each request's User-Agent.</summary>
    private sealed class Network : Dictionary<string, string>, IHttpTransport, IWebSocketTransport
    {
        private readonly List<Request> _requests = [];
        private readonly Lock _lock = new();

        public IReadOnlyList<Request> All
        {
            get
            {
                lock (_lock)
                {
                    return [.. _requests];
                }
            }
        }

        public void ClearRequests()
        {
            lock (_lock)
            {
                _requests.Clear();
            }
        }

        public List<string> UserAgentsOf(string url) => [.. All.Where(r => r.Url == url).Select(r => r.UserAgent)];

        public async Task WaitForReportAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!All.Any(r => r.Url.StartsWith("https://a.test/report?", StringComparison.Ordinal)))
            {
                await Task.Delay(20, timeout.Token);
            }
        }

        /// <summary>Waits until every URL was requested (a request a page makes after its load, e.g. by its worker).</summary>
        public async Task WaitForAsync(IEnumerable<string> urls)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var missing = urls.ToList();
            while (missing.Any(url => UserAgentsOf(url).Count == 0))
            {
                await Task.Delay(20, timeout.Token);
            }
        }

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Record(request.Url, request.Headers);
            var found = TryGetValue(request.Url.Href, out var body);
            var headers = new HeaderList();
            headers.Add("Content-Type", request.Url.Path.EndsWith(".js", StringComparison.Ordinal) ? "text/javascript"
                : request.Url.Path.EndsWith(".css", StringComparison.Ordinal) ? "text/css" : "text/html; charset=utf-8");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Protocol = HttpProtocol.Http11,
                Status = found ? 200 : 404,
                StatusText = found ? "OK" : "Not Found",
                Headers = headers,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(body ?? string.Empty)),
            });
        }

        public Task<IWebSocketConnection> ConnectAsync(WebSocketRequest request, CancellationToken cancellationToken)
        {
            Record(request.Url, request.Headers);
            throw new NetException(NetErrorKind.Other, "No WebSocket server in this test.");
        }

        private void Record(Url url, HeaderList headers)
        {
            lock (_lock)
            {
                _requests.Add(new Request(url.Href, headers.Get("User-Agent") ?? string.Empty,
                    headers.All.Any(h => h.Key.StartsWith("Sec-CH-UA", StringComparison.OrdinalIgnoreCase))));
            }
        }
    }
}
