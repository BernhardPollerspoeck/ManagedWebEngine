using System.Diagnostics;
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
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.Unicode;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// &lt;meta http-equiv="refresh"&gt; and the Refresh header (#1293): the parsing of the content, and the real engine with the
/// test as the host: the NavigationRequested it sends (history handling "replace"), when, and what cancels it.
/// </summary>
public sealed class DeclarativeRefreshTests
{
    private const string Dir = "https://refresh.test/dir/";
    private static readonly Url Document = Fakes.Url(Dir + "page.html?q=1");
    private static readonly PageId Page = new(1);

    [Theory]
    [InlineData("5", 5, "https://refresh.test/dir/page.html?q=1")]
    [InlineData("  3  ", 3, "https://refresh.test/dir/page.html?q=1")]
    [InlineData("0;", 0, "https://refresh.test/dir/page.html?q=1")]
    [InlineData("2.9", 2, "https://refresh.test/dir/page.html?q=1")]
    [InlineData(".5; url=/next", 0, "https://refresh.test/next")]
    [InlineData("5; url=/next", 5, "https://refresh.test/next")]
    [InlineData("5;url=next.html", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5, next.html", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5 next.html", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5;next.html", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5; URL = next.html", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5; url='next.html'", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5; url=\"next.html\" trailing", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5; 'next.html'", 5, "https://refresh.test/dir/next.html")]
    [InlineData("5; users.html", 5, "https://refresh.test/dir/users.html")]
    [InlineData("5; url=https://other.test/a?b=c#d", 5, "https://other.test/a?b=c#d")]
    [InlineData("5; url=''", 5, "https://refresh.test/dir/page.html?q=1")]
    public void Valid_content_gives_the_delay_and_the_resolved_url(string content, double seconds, string expected)
    {
        Assert.True(DeclarativeRefresh.TryParse(content, Document, out var delay, out var target));
        Assert.Equal(TimeSpan.FromSeconds(seconds), delay);
        Assert.Equal(expected, target.Href);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("soon")]
    [InlineData("-1")]
    [InlineData("-1; url=/next")]
    [InlineData("5url=/next")]
    [InlineData("5x; url=/next")]
    [InlineData("; url=/next")]
    [InlineData("5; url=http://[")]
    public void Invalid_content_is_ignored(string content) =>
        Assert.False(DeclarativeRefresh.TryParse(content, Document, out _, out _));

    [Theory]
    [InlineData("https://a.test/", true)]
    [InlineData("about:blank", true)]
    [InlineData("data:text/html,x", true)]
    [InlineData("file:///x.html", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("mailto:a@b.test", false)]
    public void Only_the_fetch_schemes_are_followed(string url, bool followed) =>
        Assert.Equal(followed, DeclarativeRefresh.IsFetchScheme(Fakes.Url(url)));

    [Theory]
    [InlineData("""<meta http-equiv="refresh" content="0; url=next.html">""")]
    [InlineData("""<meta http-equiv="REFRESH" content="0;url='next.html'">""")]
    [InlineData("""<body><meta http-equiv="refresh" content="0, next.html">""")]
    // A first meta with invalid content does not count as the refresh.
    [InlineData("""<meta http-equiv="refresh" content="soon"><meta http-equiv="refresh" content="0; url=next.html">""")]
    // Inserted by a script of the document, and by a script after the load event.
    [InlineData("""<script>const m = document.createElement('meta'); m.setAttribute('http-equiv', 'refresh'); m.setAttribute('content', '0; url=next.html'); document.head.append(m);</script>""")]
    [InlineData("""<script>addEventListener('load', () => { const d = document.createElement('div'); d.innerHTML = '<meta http-equiv="refresh" content="0; url=next.html">'; document.body.append(d); });</script>""")]
    // A meta element that becomes a refresh meta later.
    [InlineData("""<meta id="m" content="0; url=next.html"><script>addEventListener('load', () => document.getElementById('m').setAttribute('http-equiv', 'refresh'));</script>""")]
    public async Task A_refresh_meta_asks_the_host_to_replace_the_page_with_the_url_resolved_against_the_document(string head)
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource> { ["/dir/page.html"] = new(head) });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, Dir + "next.html", true)], session.Requested);
    }

    [Fact]
    public async Task A_refresh_without_a_url_reloads_the_same_document()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="0">"""),
        });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, Dir + "page.html?q=1", true)], session.Requested);
    }

    [Fact]
    public async Task Only_the_first_refresh_counts_also_when_a_script_inserts_a_second_one()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""
                <meta http-equiv="refresh" content="0; url=first.html">
                <meta http-equiv="refresh" content="0; url=second.html">
                <script>const m = document.createElement('meta'); m.setAttribute('http-equiv', 'refresh'); m.setAttribute('content', '0; url=third.html'); document.head.append(m);</script>
                """),
        });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, Dir + "first.html", true)], session.Requested);
    }

    [Theory]
    [InlineData("""<meta http-equiv="refresh" content="soon">""")]
    [InlineData("""<meta http-equiv="refresh" content="0; url=javascript:alert(1)">""")]
    [InlineData("""<meta http-equiv="refresh" content="0; url=mailto:a@b.test">""")]
    [InlineData("""<meta http-equiv="refresh">""")]
    [InlineData("""<meta http-equiv="refresh" content="0; url=http://[">""")]
    [InlineData("""<meta name="refresh" content="0; url=next.html">""")]
    public async Task Invalid_content_and_urls_that_are_not_fetched_do_nothing(string head)
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource> { ["/dir/page.html"] = new(head) });
        await session.SettleAsync();

        Assert.Empty(session.Requested);
    }

    [Fact]
    public async Task The_refresh_header_works_like_the_meta_element_and_comes_first()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="0; url=meta.html">""", Refresh: "0; url=/header.html"),
        });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, "https://refresh.test/header.html", true)], session.Requested);
    }

    [Fact]
    public async Task An_invalid_refresh_header_leaves_the_meta_element_in_charge()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="0; url=meta.html">""", Refresh: "later"),
        });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, Dir + "meta.html", true)], session.Requested);
    }

    [Fact]
    public async Task The_timer_starts_when_the_document_has_completely_loaded_not_when_the_refresh_is_declared()
    {
        var release = new TaskCompletionSource();
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            // The parser-blocking script holds the load back; the meta comes before it and is declared at once.
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="1; url=next.html"><script src="slow.js"></script>"""),
            ["/dir/slow.js"] = new("", ContentType: "text/javascript", Gate: release.Task),
        }, waitForComplete: false);

        await Task.Delay(TimeSpan.FromMilliseconds(1200), TestContext.Current.CancellationToken);
        await session.SettleAsync();
        Assert.Empty(session.Requested);

        // The clock starts before the document can complete, not at the host's Complete: the engine sends that only with a
        // rendering update after the last frame's ack, which comes later than the load (and the timer) on a busy machine.
        var released = Stopwatch.StartNew();
        release.SetResult();
        await session.WaitForAsync(message => message is LoadStateChanged { State: LoadState.Complete });
        await session.WaitForAsync(message => message is NavigationRequested);

        // A second's timer started after the release; the margin is only for the coarser clock of the timer.
        Assert.True(released.Elapsed >= TimeSpan.FromMilliseconds(950), $"The refresh came {released.ElapsedMilliseconds} ms after the release.");
        Assert.Equal([new NavigationRequested(Page, Dir + "next.html", true)], session.Requested);
    }

    [Fact]
    public async Task Another_navigation_that_starts_first_cancels_the_refresh_before_its_document_arrives()
    {
        var release = new TaskCompletionSource();
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="1; url=next.html">"""),
            // The other navigation's document is held back past the refresh's delay: the refreshing document is still shown.
            ["/dir/other.html"] = new("<p>other</p>", Gate: release.Task),
        });

        await session.SendAsync(new Navigate(Page, new NavigationId(2), Dir + "other.html"));
        await Task.Delay(TimeSpan.FromMilliseconds(1200), TestContext.Current.CancellationToken);
        await session.SettleAsync();
        Assert.Empty(session.Requested);

        release.SetResult();
        await session.WaitForAsync(message => message is LoadStateChanged { State: LoadState.Complete } state && state.Navigation == new NavigationId(2));
        Assert.Empty(session.Requested);
    }

    [Fact]
    public async Task A_refresh_to_a_download_keeps_the_page_and_its_navigation_ends_complete()
    {
        // "Your download starts shortly": the refresh's target is a file to save, the refreshing page stays.
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<meta http-equiv="refresh" content="0; url=file.zip">"""),
            ["/dir/file.zip"] = new("PK", ContentType: "application/zip"),
        });
        Assert.Equal([new NavigationRequested(Page, Dir + "file.zip", true)], session.Requested);

        await session.SendAsync(new Navigate(Page, new NavigationId(2), Dir + "file.zip"));
        await session.WaitForAsync(message => message is NavigationFailed { Error: NavigationError.Download });
        await session.WaitForAsync(message => message is LoadStateChanged { State: LoadState.Complete } state && state.Navigation == new NavigationId(2));
        await session.SettleAsync();

        Assert.Single(session.Requested);
    }

    [Fact]
    public async Task The_refresh_header_of_a_cancelled_navigation_does_not_reach_the_url_warning_page_of_the_next_one()
    {
        var release = new TaskCompletionSource();
        var check = new ScriptedUrlCheck().Flag(Dir + "bad.html", UrlVerdict.Phishing);
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("<p>start</p>"),
            // The response with the Refresh header is cancelled while its style sheet loads.
            ["/dir/refreshing.html"] = new("""<link rel="stylesheet" href="slow.css">""", Refresh: "0; url=/away.html"),
            ["/dir/slow.css"] = new("", ContentType: "text/css", Gate: release.Task),
            ["/dir/bad.html"] = new("<p>bad</p>"),
        }, urlCheck: check);

        await session.SendAsync(new Navigate(Page, new NavigationId(2), Dir + "refreshing.html"));
        await session.WaitUntilAsync(() => session.Served.Contains("/dir/slow.css"));
        await session.SendAsync(new Navigate(Page, new NavigationId(3), Dir + "bad.html"));
        await session.WaitForAsync(message => message is NavigationFailed { Error: NavigationError.UnsafeUrl });
        await session.WaitForAsync(message => message is LoadStateChanged { State: LoadState.Complete } state && state.Navigation == new NavigationId(3));
        await session.SettleAsync();

        Assert.Empty(session.Requested);
    }

    [Fact]
    public async Task An_iframe_refreshes_itself_also_without_allow_scripts()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<iframe sandbox src="frame1.html"></iframe>"""),
            ["/dir/frame1.html"] = new("""<meta http-equiv="refresh" content="0; url=frame2.html">"""),
            ["/dir/frame2.html"] = new("<p>second</p>"),
        });

        await session.WaitUntilAsync(() => session.Served.Contains("/dir/frame2.html"));

        // The host's history is the top-level document's business: the iframe loads itself.
        Assert.Empty(session.Requested);
    }

    [Fact]
    public async Task A_refresh_inside_noscript_is_not_followed_in_a_document_with_scripts()
    {
        // #1400: with scripting enabled noscript content is raw text, so its meta is no element (Microsoft's and Google's sign-in).
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<noscript><p>JS off</p><meta http-equiv="refresh" content="0;url=/off"></noscript><p>on</p>"""),
        });
        await session.SettleAsync();

        Assert.Empty(session.Requested);
    }

    [Fact]
    public async Task A_refresh_inside_noscript_is_followed_when_scripts_are_switched_off()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<noscript><meta http-equiv="refresh" content="0;url=/off"></noscript>"""),
        }, scripts: false);
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, "https://refresh.test/off", true)], session.Requested);
    }

    [Fact]
    public async Task A_refresh_inside_noscript_is_followed_in_an_iframe_sandboxed_without_allow_scripts()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<iframe sandbox src="frame1.html"></iframe><iframe sandbox="allow-scripts" src="frame3.html"></iframe>"""),
            ["/dir/frame1.html"] = new("""<noscript><meta http-equiv="refresh" content="0; url=frame2.html"></noscript>"""),
            ["/dir/frame2.html"] = new("<p>second</p>"),
            ["/dir/frame3.html"] = new("""<noscript><meta http-equiv="refresh" content="0; url=frame4.html"></noscript>"""),
            ["/dir/frame4.html"] = new("<p>never</p>"),
        });

        await session.WaitUntilAsync(() => session.Served.Contains("/dir/frame2.html"));
        await session.SettleAsync();

        Assert.DoesNotContain("/dir/frame4.html", session.Served);
    }

    [Fact]
    public async Task A_refresh_inside_noscript_is_followed_under_a_csp_sandbox_without_allow_scripts()
    {
        await using var session = await Session.OpenAsync(new Dictionary<string, Resource>
        {
            ["/dir/page.html"] = new("""<noscript><meta http-equiv="refresh" content="0;url=/off"></noscript><script>console.log('ran')</script>""",
                Csp: "sandbox allow-forms"),
        });
        await session.SettleAsync();

        Assert.Equal([new NavigationRequested(Page, "https://refresh.test/off", true)], session.Requested);
        Assert.DoesNotContain(session.All, message => message is ConsoleMessage);
    }

    private sealed record Resource(string Html, string? Refresh = null, string ContentType = "text/html; charset=utf-8", Task? Gate = null,
        string? Csp = null);

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private readonly Pages _pages;
        private int _nextMarker = 100;

        private Session(IEngineConnection connection, Pages pages)
        {
            _connection = connection;
            _pages = pages;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        /// <summary>Every message of the page so far.</summary>
        public List<EngineMessage> All { get; } = [];

        public List<NavigationRequested> Requested => All.OfType<NavigationRequested>().ToList();

        public IReadOnlyCollection<string> Served => _pages.Served.ToArray();

        public static async Task<Session> OpenAsync(Dictionary<string, Resource> resources, bool waitForComplete = true,
            IUrlCheck? urlCheck = null, bool scripts = true)
        {
            var pages = new Pages(resources);
            var services = Fakes.Services() with
            {
                Http = pages,
                Html = new AngleSharpHtmlParser(),
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                BidiResolver = new UnicodeBidiResolver(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
                Paint = new SkiaPaintBackend(),
                Compositor = new LayerCompositor(new SkiaPaintBackend()),
                Script = scripts ? new JintScriptEngine() : null,
                UrlCheck = urlCheck,
            };
            var session = new Session(InProcessEngine.Start(services), pages);
            await session.SendAsync(new CreatePage(Page, 300, 200, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), Dir + "page.html?q=1"));
            if (waitForComplete)
            {
                await session.WaitForAsync(message => message is LoadStateChanged { State: LoadState.Complete });
            }

            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>Reads messages until one matches (at most 10 s).</summary>
        public async Task WaitForAsync(Func<EngineMessage, bool> match)
        {
            while (true)
            {
                if (match(await NextAsync()))
                {
                    return;
                }
            }
        }

        /// <summary>Handles the messages until the engine has handled every message sent so far (it answers in order).</summary>
        public async Task SettleAsync()
        {
            var marker = new PageId(_nextMarker++);
            await SendAsync(new CreatePage(marker, 1, 1, 1));
            while (await NextAsync() is not PageCreated created || created.Page != marker)
            {
            }
        }

        public async Task WaitUntilAsync(Func<bool> condition)
        {
            var deadline = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(deadline.Elapsed < TimeSpan.FromSeconds(10), "The condition did not hold within 10 s.");
                await SettleAsync();
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }
        }

        private async Task<EngineMessage> NextAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var next = _messages.MoveNextAsync().AsTask();
            await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
            if (!next.IsCompleted || !await next)
            {
                throw new TimeoutException("No message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            if (message.Page == Page)
            {
                All.Add(message);
            }

            if (message is FrameReady frame)
            {
                await SendAsync(new FrameAck(frame.Page, frame.FrameId));
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    /// <summary>Serves the resources of https://refresh.test/ by path; an unknown path is a 404.</summary>
    private sealed class Pages(Dictionary<string, Resource> resources) : IHttpTransport
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Served { get; } = [];

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Served.Enqueue(request.Url.Path);
            var headers = new HeaderList();
            if (!resources.TryGetValue(request.Url.Path, out var resource))
            {
                return new HttpResponse
                {
                    Url = request.Url,
                    Status = 404,
                    StatusText = "Not Found",
                    Headers = headers,
                    Protocol = HttpProtocol.Http11,
                    Body = new MemoryStream([]),
                };
            }

            if (resource.Gate is { } gate)
            {
                await gate.WaitAsync(cancellationToken);
            }

            headers.Add("Content-Type", resource.ContentType);
            if (resource.Refresh is { } refresh)
            {
                headers.Add("Refresh", refresh);
            }

            if (resource.Csp is { } csp)
            {
                headers.Add("Content-Security-Policy", csp);
            }

            return new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                    resource.ContentType.StartsWith("text/html", StringComparison.Ordinal)
                        ? "<!DOCTYPE html><html><head>" + resource.Html + "</head><body></body></html>"
                        : resource.Html)),
            };
        }
    }
}
