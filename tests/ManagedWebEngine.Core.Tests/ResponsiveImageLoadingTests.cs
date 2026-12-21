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
/// Responsive images (#1290) through the real stack in process: img.currentSrc and the laid-out size after the load, a new
/// choice when the device scale changes (the shown image stays until the better one has loaded), a script's change to a
/// picture's source element, and currentSrc of an img a script creates. Images are "WxH" text the fake decoder reads.
/// </summary>
public sealed class ResponsiveImageLoadingTests
{
    private const int Width = 300;
    private const int Height = 200;
    private static readonly PageId Page = new(1);

    private const string Html = """
        <!DOCTYPE html><style>body{margin:0} img{display:block}</style>
        <img id="w" srcset="/40x20.png 40w, /80x40.png 80w" sizes="40px">
        <picture><source id="s" srcset="/30x30.png" media="(min-width: 400px)"><img id="p" src="/10x10.png"></picture>
        """;

    // Acid2's eyes (#1483): an unknown type and a 404 fall back to their content, an image is shown as the object.
    private const string ObjectsHtml = """
        <!DOCTYPE html><style>body{margin:0}</style>
        <object id="unknown" data="data:application/x-unknown,ERROR"><span id="a">fallback</span></object>
        <object id="missing" data="/404/" type="text/html"><span id="b">fallback</span></object>
        <object id="image" data="/40x20.png" type="text/html"><span id="c">fallback</span></object>
        """;

    [Fact]
    public async Task An_object_shows_its_image_and_falls_back_to_its_content_for_an_unknown_type_or_an_error_status()
    {
        await using var session = await Session.OpenAsync(new Site(), "objects.html");

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const shown = id => document.getElementById(id).getClientRects().length;
            const image = document.getElementById('image');
            console.log('objects', shown('a'), shown('b'), shown('c'), image.offsetWidth, image.offsetHeight, image.data, image.type);
            """, true, false, null));
        await session.SyncAsync();

        Assert.Contains("objects 1 1 0 40 20 https://images.test/40x20.png text/html", session.Console());
    }

    [Fact]
    public async Task CurrentSrc_and_the_natural_size_follow_the_device_scale_and_the_better_image_replaces_the_old_once_loaded()
    {
        var site = new Site();
        await using var session = await Session.OpenAsync(site);

        Assert.Equal("w /40x20.png 40", await session.ImageAsync("w"));
        Assert.Equal("p /10x10.png 10", await session.ImageAsync("p"));

        // Scale 2: the 80w candidate is chosen, but its response waits; the 40w image stays shown meanwhile.
        var gate = site.Hold("/80x40.png");
        await session.SendAsync(new Resize(Page, Width * 2, Height * 2, 2));
        await session.SyncAsync();
        Assert.Contains("/80x40.png", site.Requested);
        Assert.Equal("w /40x20.png 40", await session.ImageAsync("w"));

        // Once it has loaded it replaces the old one, laid out at 80 px / density 2 = 40 CSS px.
        gate.SetResult();
        Assert.Equal("w /80x40.png 40", await session.WaitForImageAsync("w", "/80x40.png"));
    }

    [Fact]
    public async Task A_script_change_to_a_source_element_makes_the_picture_choose_again()
    {
        await using var session = await Session.OpenAsync(new Site());

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const p = document.getElementById('p');
            p.addEventListener('load', () => console.log('loaded', new URL(p.currentSrc).pathname));
            document.getElementById('s').media = '(min-width: 100px)';
            """, true, false, null));

        Assert.Equal("p /30x30.png 30", await session.WaitForImageAsync("p", "/30x30.png"));
        Assert.Contains("loaded /30x30.png", session.Console());
    }

    [Fact]
    public async Task An_img_a_script_creates_names_its_source_in_currentSrc_at_once()
    {
        var site = new Site();
        var gate = site.Hold("/20x20.png");
        await using var session = await Session.OpenAsync(site);

        await session.SendAsync(new EvaluateScript(Page, 1, """
            const img = document.createElement('img');
            img.srcset = '/20x20.png 2x, /broken.png 3x';
            console.log('created', new URL(img.currentSrc).pathname);
            """, true, false, null));
        await session.SyncAsync();

        Assert.Contains("created /20x20.png", session.Console());
        gate.SetResult();
    }

    /// <summary>
    /// The page at every .html URL (objects.html its own), an image "/WxH.png" as its size in text, "/404/" a 404 page;
    /// responses can be held back.
    /// </summary>
    private sealed class Site : IHttpTransport
    {
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _held = new();

        public ConcurrentQueue<string> Requested { get; } = new();

        public TaskCompletionSource Hold(string path) =>
            _held.GetOrAdd(path, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public async Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var path = request.Url.Path;
            Requested.Enqueue(path);
            if (_held.TryGetValue(path, out var held))
            {
                await held.Task.WaitAsync(cancellationToken);
            }

            var html = path.EndsWith(".html", StringComparison.Ordinal) || path == "/404/";
            var headers = new HeaderList();
            headers.Add("Content-Type", html ? "text/html; charset=utf-8" : "image/png");
            return new HttpResponse
            {
                Url = request.Url,
                Status = path == "/404/" ? 404 : 200,
                StatusText = path == "/404/" ? "Not Found" : "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(path switch
                {
                    "/objects.html" => ObjectsHtml,
                    "/404/" => "<p>Not found</p>",
                    _ when html => Html,
                    _ => path.TrimStart('/').Replace(".png", string.Empty),
                })),
            };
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
        private long _nextRequest = 10;

        private Session(IEngineConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public List<string> Console() => [.. _console];

        public static async Task<Session> OpenAsync(Site site, string page = "page.html")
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
            await session.SendAsync(new CreatePage(Page, Width, Height, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "https://images.test/" + page));
            while (await session.NextAsync() is not LoadStateChanged { State: LoadState.Complete })
            {
            }

            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        /// <summary>"id path offsetWidth" of an img: the path of its currentSrc and its laid-out width.</summary>
        public async Task<string> ImageAsync(string id)
        {
            var marker = "image " + _nextRequest;
            await SendAsync(new EvaluateScript(Page, _nextRequest++, $$"""
                {
                  const i = document.getElementById('{{id}}');
                  console.log('{{marker}} ' + i.id + ' ' + (i.currentSrc ? new URL(i.currentSrc).pathname : '-') + ' ' + i.offsetWidth);
                }
                """, true, false, null));
            await SyncAsync();
            return _console.Last(line => line.StartsWith(marker, StringComparison.Ordinal))[(marker.Length + 1)..];
        }

        /// <summary>Asks again until the img's currentSrc is <paramref name="path"/> (the swap happens after the load).</summary>
        public async Task<string> WaitForImageAsync(string id, string path)
        {
            for (var attempt = 0; attempt < 100; attempt++)
            {
                var image = await ImageAsync(id);
                if (image.StartsWith($"{id} {path} ", StringComparison.Ordinal))
                {
                    return image;
                }
            }

            return await ImageAsync(id);
        }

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
