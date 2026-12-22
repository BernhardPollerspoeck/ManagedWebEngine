using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ManagedWebEngine.Compositor;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint.Skia;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// HTML from a string (LoadHtml, #1458) through the real stack in process: the document is about:blank with an opaque origin,
/// relative URLs resolve against the host's base URL (without one they load nothing), a reload shows the same HTML, and cid:
/// URLs of an img and a CSS url() are asked from the host (InlineResourceRequested), never from the network; a part the host
/// does not have leaves its image empty, without an error page. Images are "WxH" text the fake decoder reads.
/// </summary>
public sealed class LoadHtmlTests
{
    private static readonly PageId Page = new(1);

    private const string Mail = "<body style='margin:0'><img id=a src='cid:part1@mail'><img id=m src='cid:missing@mail'>"
        + "<div id=b style='width:10px;height:10px;background:url(cid:bg@mail)'></div><img id=r src='pic.png'>"
        + "<script>console.log('doc|'+location.href);"
        + "onload=()=>{const w=id=>document.getElementById(id).offsetWidth;console.log(['images',w('a'),w('r')].join('|'));};</script></body>";

    [Fact]
    public async Task Html_with_a_base_url_shows_as_about_blank_with_an_opaque_origin_and_cid_parts_come_from_the_host()
    {
        var site = new Site();
        await using var session = await Session.StartAsync(site);
        await session.SendAsync(new LoadHtml(Page, new NavigationId(1), Mail, "https://mail.test/base/"));

        var asked = new List<string>();
        while (asked.Count < 3)
        {
            var request = await session.ReadUntilAsync<InlineResourceRequested>();
            asked.Add(request.Url);
            await session.SendAsync(new InlineResourceAnswered(Page, request.RequestId, "image/png", request.Url switch
            {
                "cid:part1@mail" => Encoding.UTF8.GetBytes("20x10"),
                "cid:bg@mail" => Encoding.UTF8.GetBytes("4x4"),
                _ => null,
            }));
        }

        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
        await session.SyncAsync();

        Assert.Equal(["cid:bg@mail", "cid:missing@mail", "cid:part1@mail"], asked.Order(StringComparer.Ordinal));
        Assert.Equal("about:blank", session.Seen.OfType<NavigationCommitted>().Single().Url);
        Assert.Contains("doc|about:blank", session.Console);
        Assert.True(session.Engine.TopOrigin(Page)?.IsOpaque);
        // The host's part shows and the relative image loads against the base URL; the part the host does not have fails no load.
        Assert.Contains("images|20|7", session.Console);
        Assert.Equal(["/base/pic.png"], site.Requested);
        Assert.DoesNotContain(session.Seen, m => m is NavigationFailed);
    }

    [Fact]
    public async Task Html_without_a_base_url_resolves_against_about_blank_and_a_reload_shows_it_again()
    {
        var site = new Site();
        await using var session = await Session.StartAsync(site);
        await session.SendAsync(new LoadHtml(Page, new NavigationId(1), "<img id=r src='pic.png'><script>"
            + "console.log('doc|'+location.href);</script>"));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);
        await session.SendAsync(new Reload(Page, new NavigationId(2)));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.Navigation == new NavigationId(2) && m.State == LoadState.Complete);
        await session.SyncAsync();

        Assert.Equal(2, session.Console.Count(line => line == "doc|about:blank"));
        Assert.True(session.Engine.TopOrigin(Page)?.IsOpaque);
        Assert.Equal([new NavigationId(1), new NavigationId(2)],
            session.Seen.OfType<NavigationCommitted>().Where(m => m.Url == "about:blank").Select(m => m.Navigation));
        Assert.Empty(site.Requested);
    }

    [Fact]
    public async Task Only_the_hosts_html_asks_for_cid_parts_and_never_for_a_scripts_fetch()
    {
        var site = new Site();
        await using var session = await Session.StartAsync(site);
        await session.SendAsync(new LoadHtml(Page, new NavigationId(1),
            "<script>fetch('cid:part1@mail').then(()=>console.log('fetch|read'),e=>console.log('fetch|'+e.name));</script>"));
        await session.ReadUntilAsync<ConsoleMessage>(m => m.Text.StartsWith("fetch|", StringComparison.Ordinal));

        // A page navigated to from the host's HTML names the same parts: it gets none, and the host is never asked.
        await session.SendAsync(new Navigate(Page, new NavigationId(2), "https://other.test/page.html"));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.Navigation == new NavigationId(2) && m.State == LoadState.Complete);
        await session.SyncAsync();

        Assert.Contains("fetch|TypeError", session.Console);
        Assert.Contains("/page.html", site.Requested);
        Assert.DoesNotContain(session.Seen, m => m is InlineResourceRequested);
    }

    [Fact]
    public async Task A_frame_of_the_hosts_html_gets_no_part_and_a_download_from_it_keeps_the_html()
    {
        var site = new Site();
        await using var session = await Session.StartAsync(site);
        await session.SendAsync(new LoadHtml(Page, new NavigationId(1), "<iframe srcdoc=\"<img src='cid:frame@mail'>\"></iframe>"
            + "<script>console.log('doc|'+location.href);</script>", "https://mail.test/"));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.State == LoadState.Complete);

        // A link to an attachment: a download, the HTML stays shown; a reload shows it again, and its parts are still asked for.
        await session.SendAsync(new Navigate(Page, new NavigationId(2), "https://mail.test/attachment.pdf"));
        await session.ReadUntilAsync<NavigationFailed>(m => m.Error == NavigationError.Download);
        await session.SendAsync(new EvaluateScript(Page, 1, "document.body.appendChild(document.createElement('img')).src='cid:late@mail'", true, false, null));
        var late = await session.ReadUntilAsync<InlineResourceRequested>();
        await session.SendAsync(new InlineResourceAnswered(Page, late.RequestId, null, null));
        await session.SendAsync(new Reload(Page, new NavigationId(3)));
        await session.ReadUntilAsync<LoadStateChanged>(m => m.Navigation == new NavigationId(3) && m.State == LoadState.Complete);
        await session.SyncAsync();

        Assert.Equal("cid:late@mail", late.Url);
        Assert.Equal(2, session.Console.Count(line => line == "doc|about:blank"));
        Assert.Single(session.Seen, m => m is InlineResourceRequested);
    }

    /// <summary>
    /// The network: answers a .html path with a page that names cid: parts in an img and a CSS background, a .pdf path with an
    /// attachment (a download), every other path with the "WxH" image "7x7", and records it.
    /// </summary>
    private sealed class Site : IHttpTransport
    {
        public ConcurrentQueue<string> Requested { get; } = new();

        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            Requested.Enqueue(request.Url.Path);
            var html = request.Url.Path.EndsWith(".html", StringComparison.Ordinal);
            var pdf = request.Url.Path.EndsWith(".pdf", StringComparison.Ordinal);
            var headers = new HeaderList();
            headers.Add("Content-Type", html ? "text/html; charset=utf-8" : pdf ? "application/pdf" : "image/png");
            if (pdf)
            {
                headers.Add("Content-Disposition", "attachment; filename=attachment.pdf");
            }

            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(html
                    ? "<img src='cid:part1@mail'><div style='width:5px;height:5px;background:url(cid:bg@mail)'></div>"
                    : "7x7")),
            });
        }
    }

    /// <summary>Decodes "WxH" into an empty bitmap of that size.</summary>
    private sealed class SizeDecoder : IImageDecoder
    {
        public ImageInfo? Probe(ReadOnlySpan<byte> data) => null;

        public Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
        {
            var parts = Encoding.UTF8.GetString(data).Split('x');
            if (parts.Length != 2 || !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var width)
                || !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var height))
            {
                return null;
            }

            return new Bitmap(width, height, width * 4, new byte[width * height * 4]);
        }
    }

    private sealed class Session : IAsyncDisposable
    {
        private readonly IEngineConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;
        private int _nextMarker = 100;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public List<string> Console { get; } = [];

        public Engine Engine => ((InProcessConnection)_connection).Engine!;

        public List<EngineMessage> Seen { get; } = [];

        public static async Task<Session> StartAsync(Site site)
        {
            var services = Fakes.Services() with
            {
                Http = site,
                Images = new SizeDecoder(),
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
                Script = new JintScriptEngine(),
            };
            var session = new Session(InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, 300, 200, 1));
            await session.ReadUntilAsync<PageCreated>();
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task<T> ReadUntilAsync<T>(Func<T, bool>? filter = null)
            where T : EngineMessage
        {
            while (true)
            {
                if (await NextAsync() is T match && match.Page == Page && (filter is null || filter(match)))
                {
                    return match;
                }
            }
        }

        /// <summary>Waits until the engine handled every message sent so far (it answers in order).</summary>
        public async Task SyncAsync()
        {
            var marker = new PageId(_nextMarker++);
            await SendAsync(new CreatePage(marker, 1, 1, 1));
            while (await NextAsync() is not PageCreated created || created.Page != marker)
            {
            }
        }

        private async Task<EngineMessage> NextAsync()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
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
                Seen.Add(message);
            }

            switch (message)
            {
                case ConsoleMessage console when console.Page == Page:
                    Console.Add(console.Text);
                    break;
                case FrameReady frame when frame.Page == Page:
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                    break;
            }

            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
