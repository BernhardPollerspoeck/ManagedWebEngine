using System.Diagnostics;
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
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using ManagedWebEngine.UrlCheck;
using SkiaSharp;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The host's URL check (#1194), end to end through the engine's messages with the real parser, style engine, layout and
/// paint: a flagged URL commits the warning page instead of the document, its buttons go through the host, a check that
/// does not answer fails open after two seconds, and without a check nothing waits.
/// </summary>
public sealed class UrlCheckTests : IAsyncDisposable
{
    private const string Origin = "https://url-check.test/";
    private static readonly PageId Page = new(1);
    private static readonly NavigationId Navigation = new(1);

    private readonly Site _site = new();
    private IEngineConnection? _connection;
    private IAsyncEnumerator<EngineMessage>? _messages;

    [Fact]
    public async Task A_flagged_url_shows_the_warning_page_instead_of_the_document()
    {
        _site["index.html"] = "<body style=\"background:#00ff00\"><p>the real page</p></body>";
        var check = new ScriptedUrlCheck().Flag(Origin + "index.html", UrlVerdict.Phishing);

        var messages = await OpenAsync(check, until: m => m is LoadStateChanged { State: LoadState.Complete });
        var frame = (FrameReady)(await ReadUntilAsync(m => m is FrameReady, acknowledgeLast: false))[^1];

        var failed = Assert.Single(messages.OfType<NavigationFailed>());
        Assert.Equal(NavigationError.UnsafeUrl, failed.Error);
        Assert.Equal(Navigation, failed.Navigation);
        Assert.DoesNotContain(messages, m => m is NavigationCommitted);
        Assert.Contains(messages, m => m is TitleChanged { Title: "Deceptive site ahead" });
        Assert.Empty(_site.Served);
        Assert.Empty(_site.IconRequests);
        Assert.Equal([Origin + "index.html"], check.Checked);
        // The warning page's red background, not the document's green.
        Assert.Equal((185, 28, 28), PixelOf(frame, 5, 5));
        SaveScreenshot(frame, "warning-page.png");
    }

    [Fact]
    public async Task Back_to_safety_and_continue_anyway_go_through_the_host()
    {
        _site["index.html"] = "<body><p>the real page</p></body>";
        var check = new ScriptedUrlCheck().Flag(Origin + "index.html", UrlVerdict.Malware);
        await OpenAsync(check, until: m => m is LoadStateChanged { State: LoadState.Complete });

        // "Back to safety" asks the host to leave the page (only it knows its history); the engine does not navigate.
        var back = await ClickLinkAsync("Back to safety", m => m is UnsafeUrlBackRequested);
        Assert.Equal(new UnsafeUrlBackRequested(Page, Origin + "index.html"), back[^1]);

        var proceed = await ClickLinkAsync("Continue anyway", m => m is UnsafeUrlContinueRequested);
        Assert.Equal(new UnsafeUrlContinueRequested(Page, Origin + "index.html", UrlThreat.Malware), proceed[^1]);
        Assert.Empty(_site.Served);

        // The host decides: it lets the person go on, and the real document loads under the blocked navigation, unchecked.
        var loaded = await SendUntilAsync(new ContinueToUnsafeUrl(Page, Origin + "index.html"), m => m is NavigationCommitted);
        Assert.Equal(new NavigationCommitted(Page, Navigation, Origin + "index.html", 200), loaded[^1]);
        Assert.Equal(["index.html"], _site.Served);
        Assert.Single(check.Checked);
    }

    [Fact]
    public async Task A_redirect_to_a_flagged_url_shows_the_warning_page_without_requesting_the_target()
    {
        // An unflagged short link that redirects to a flagged page.
        _site["index.html"] = "redirect:" + Origin + "bad.html";
        _site["bad.html"] = "<body><p>the phishing page</p></body>";
        var check = new ScriptedUrlCheck().Flag(Origin + "bad.html", UrlVerdict.Phishing);

        var messages = await OpenAsync(check, until: m => m is LoadStateChanged { State: LoadState.Complete });

        var failed = Assert.Single(messages.OfType<NavigationFailed>());
        Assert.Equal((NavigationError.UnsafeUrl, Origin + "bad.html"), (failed.Error, failed.Url));
        Assert.DoesNotContain(messages, m => m is NavigationCommitted);
        Assert.Equal(["index.html"], _site.Served);
        Assert.Empty(_site.IconRequests);
        Assert.Equal([Origin + "index.html", Origin + "bad.html"], check.Checked);

        // Continue anyway goes on to the flagged target itself.
        var proceed = await ClickLinkAsync("Continue anyway", m => m is UnsafeUrlContinueRequested);
        Assert.Equal(new UnsafeUrlContinueRequested(Page, Origin + "bad.html", UrlThreat.Phishing), proceed[^1]);
        var loaded = await SendUntilAsync(new ContinueToUnsafeUrl(Page, Origin + "bad.html"), m => m is NavigationCommitted);
        Assert.Equal(new NavigationCommitted(Page, Navigation, Origin + "bad.html", 200), loaded[^1]);
        Assert.Equal(["index.html", "bad.html"], _site.Served);
    }

    [Fact]
    public async Task A_check_that_does_not_answer_fails_open_after_two_seconds()
    {
        _site["index.html"] = "<body><p>the real page</p></body>";
        var check = new ScriptedUrlCheck { Hang = true };
        var started = Stopwatch.GetTimestamp();

        var messages = await OpenAsync(check, until: m => m is NavigationCommitted);

        Assert.True(Stopwatch.GetElapsedTime(started) >= BrowsingContext.UrlCheckTimeout - TimeSpan.FromMilliseconds(100));
        Assert.Equal(["index.html"], _site.Served);
        Assert.Contains(messages, m => m is ConsoleMessage { Level: ConsoleLevel.Warn } line && line.Text.Contains("did not answer"));
        Assert.DoesNotContain(messages, m => m is NavigationFailed);
    }

    [Fact]
    public async Task Without_a_check_the_document_loads_without_waiting_and_a_safe_verdict_loads_it_too()
    {
        _site["index.html"] = "<body><p>the real page</p></body>";
        var started = Stopwatch.GetTimestamp();

        await OpenAsync(check: null, until: m => m is NavigationCommitted);

        Assert.True(Stopwatch.GetElapsedTime(started) < BrowsingContext.UrlCheckTimeout);
        Assert.Equal(["index.html"], _site.Served);
        await _connection!.DisposeAsync();

        var check = new ScriptedUrlCheck().Flag(Origin + "index.html", UrlVerdict.Safe);
        await OpenAsync(check, until: m => m is NavigationCommitted);
        Assert.Equal([Origin + "index.html"], check.Checked);
    }

    [Fact]
    public async Task A_flagged_iframe_shows_the_warning_page_in_its_frame_and_the_page_around_it_loads()
    {
        _site["index.html"] = "<body style=\"margin:0\"><iframe src=\"frame.html\" style=\"display:block;border:0;width:300px;height:150px\"></iframe></body>";
        _site["frame.html"] = "<body><p>framed</p></body>";
        var check = new ScriptedUrlCheck().Flag(Origin + "frame.html", UrlVerdict.UnwantedSoftware);

        var messages = await OpenAsync(check, until: m => m is LoadStateChanged { State: LoadState.Complete });
        var frame = (FrameReady)(await ReadUntilAsync(m => m is FrameReady, acknowledgeLast: false))[^1];

        Assert.Contains(messages, m => m is NavigationCommitted);
        Assert.DoesNotContain(messages, m => m is NavigationFailed);
        Assert.Equal(["index.html"], _site.Served);
        Assert.Equal([Origin + "index.html", Origin + "frame.html"], check.Checked);
        Assert.Equal((185, 28, 28), PixelOf(frame, 5, 5));
    }

    [Fact]
    public async Task A_script_click_on_the_continue_link_of_a_framed_warning_page_does_not_reach_the_host()
    {
        // #1614: the page around a flagged frame of its own origin reaches the warning page's links through contentDocument;
        // their click() fires the event but the engine's actions stay the user's.
        _site["index.html"] = "<body><iframe src=\"frame.html\"></iframe></body>";
        _site["frame.html"] = "<body><p>framed</p></body>";
        var check = new ScriptedUrlCheck().Flag(Origin + "frame.html", UrlVerdict.Malware);
        await OpenAsync(check, until: m => m is LoadStateChanged { State: LoadState.Complete }, script: new Script.Jint.JintScriptEngine());

        var evaluated = await SendUntilAsync(new EvaluateScript(Page, 7, """
            (() => {
              const link = document.querySelector('iframe').contentDocument.querySelector('a.continue');
              let clicks = 0;
              link.addEventListener('click', () => clicks++);
              link.click();
              return link.textContent + ' ' + clicks;
            })()
            """, true, false, null), m => m is ScriptEvaluated { RequestId: 7 });
        var after = await SendUntilAsync(new GetPageText(Page, 8), m => m is PageText);

        Assert.Equal("\"Continue anyway 1\"", ((ScriptEvaluated)evaluated[^1]).Result?.Json);
        Assert.DoesNotContain(evaluated.Concat(after), m => m is UnsafeUrlContinueRequested);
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
    }

    private async Task<List<EngineMessage>> OpenAsync(IUrlCheck? check, Func<EngineMessage, bool> until,
        Script.IScriptEngine? script = null)
    {
        _site.ResetServed();
        var paint = new SkiaPaintBackend();
        var services = Fakes.Services() with
        {
            Http = _site,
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
            UrlCheck = check,
        };
        if (script is not null)
        {
            services = services with { Script = script };
        }

        _connection = InProcessEngine.Start(services);
        _messages = _connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await _connection.SendAsync(new CreatePage(Page, 800, 600, 1), TestContext.Current.CancellationToken);
        await _connection.SendAsync(new Navigate(Page, Navigation, Origin + "index.html"), TestContext.Current.CancellationToken);
        return await ReadUntilAsync(until);
    }

    /// <summary>Clicks the middle of the page's link with <paramref name="text"/> (its box from the page text).</summary>
    private async Task<List<EngineMessage>> ClickLinkAsync(string text, Func<EngineMessage, bool> until)
    {
        var page = (PageText)(await SendUntilAsync(new GetPageText(Page, 1), m => m is PageText))[^1];
        var link = Assert.Single(page.Links, l => l.Text == text);
        float x = link.X + link.Width / 2, y = link.Y + link.Height / 2;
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

    /// <summary>Writes the frame as PNG to <c>screenshots/url-check/</c> (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).</summary>
    private void SaveScreenshot(FrameReady frame, string name)
    {
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "url-check");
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
                throw new TimeoutException("No matching message from the engine.");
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

    /// <summary>
    /// Serves HTML below <see cref="Origin"/> (anything else is a 404) and records what it served, the icon requests apart.
    /// </summary>
    private sealed class Site : Dictionary<string, string>, IHttpTransport
    {
        private readonly List<string> _served = [];
        private readonly List<string> _icons = [];
        private readonly Lock _lock = new();

        public IReadOnlyList<string> Served
        {
            get
            {
                lock (_lock)
                {
                    return [.. _served];
                }
            }
        }

        /// <summary>The icon requests (#1298): a shown page asks for /favicon.ico, the warning page never does.</summary>
        public IReadOnlyList<string> IconRequests
        {
            get
            {
                lock (_lock)
                {
                    return [.. _icons];
                }
            }
        }

        public void ResetServed()
        {
            lock (_lock)
            {
                _served.Clear();
            }
        }

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Href[Origin.Length..];
            var found = TryGetValue(path, out var body);
            lock (_lock)
            {
                (path == "favicon.ico" ? _icons : _served).Add(path);
            }

            var headers = new HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            // "redirect:<url>" answers 302 with that Location.
            var redirect = found && body!.StartsWith("redirect:", StringComparison.Ordinal);
            if (redirect)
            {
                headers.Add("Location", body!["redirect:".Length..]);
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = redirect ? 302 : found ? 200 : 404,
                StatusText = redirect ? "Found" : found ? "OK" : "Not Found",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(found && !redirect ? "<!DOCTYPE html><html>" + body + "</html>" : "")),
            });
        }
    }
}
