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
/// The object element (#1483, Acid2's eyes) through the real stack in process: its data loaded and shown as an image or as a
/// nested document, else its fallback content; data and type reflected. Images are "WxH" text the fake decoder reads.
/// </summary>
public sealed class ObjectElementTests
{
    private static readonly PageId Page = new(1);

    // An unknown type and a 404 fall back to their content, an image is shown as the object, an HTML document in a frame.
    private const string Html = """
        <!DOCTYPE html><style>body{margin:0}</style>
        <object id="unknown" data="data:application/x-unknown,ERROR"><span id="a">fallback</span></object>
        <object id="missing" data="/404/" type="text/html"><span id="b">fallback</span></object>
        <object id="image" data="/40x20.png" type="text/html"><span id="c">fallback</span></object>
        <object id="document" data="/nested.html"><span id="d">fallback</span></object>
        """;

    [Fact]
    public async Task An_object_shows_its_image_or_document_and_falls_back_to_its_content_for_an_unknown_type_or_an_error_status()
    {
        await using var session = await Session.OpenAsync();

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const shown = id => document.getElementById(id).getClientRects().length;
            const image = document.getElementById('image');
            const nested = document.getElementById('document');
            console.log('objects', shown('a'), shown('b'), shown('c'), shown('d'), image.offsetWidth, image.offsetHeight, image.data,
              image.type, nested.offsetWidth, nested.offsetHeight);
            """, true, false, null));
        await session.SyncAsync();

        Assert.Contains("objects 1 1 0 0 40 20 https://objects.test/40x20.png text/html 300 150", session.Console());
        Assert.Contains("nested document loaded", session.Console());
    }

    /// <summary>The page, its nested document (which logs its load), an image "/WxH.png" as its size in text, "/404/" a 404 page.</summary>
    private sealed class Site : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Path;
            var (status, type, body) = path switch
            {
                "/page.html" => (200, "text/html", Html),
                "/nested.html" => (200, "text/html", "<!DOCTYPE html><p>nested</p><script>console.log('nested document loaded')</script>"),
                "/404/" => (404, "text/html", "<p>Not found</p>"),
                _ => (200, "image/png", path.TrimStart('/').Replace(".png", string.Empty)),
            };
            var headers = new HeaderList();
            headers.Add("Content-Type", type);
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = status,
                StatusText = status == 200 ? "OK" : "Not Found",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(body)),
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
        private readonly List<string> _console = [];
        private int _nextMarker = 100;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public List<string> Console() => [.. _console];

        public static async Task<Session> OpenAsync()
        {
            var services = Fakes.Services() with
            {
                Http = new Site(),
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
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "https://objects.test/page.html"));
            while (await session.NextAsync() is not LoadStateChanged { State: LoadState.Complete })
            {
            }

            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>The page's messages until the engine handled every message sent so far (it answers in order).</summary>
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
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var next = _messages.MoveNextAsync().AsTask();
            await Task.WhenAny(next, Task.Delay(Timeout.Infinite, timeout.Token).ContinueWith(_ => { }, TaskScheduler.Default));
            if (!next.IsCompleted || !await next)
            {
                throw new TimeoutException("No message from the engine.");
            }

            var message = _messages.Current;
            Assert.IsNotType<EngineFault>(message);
            switch (message)
            {
                case ConsoleMessage console when console.Page == Page:
                    _console.Add(console.Text);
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
