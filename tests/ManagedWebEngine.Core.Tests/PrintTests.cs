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
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;
using SkiaSharp;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Printing to PDF end to end through the engine (#1301): beforeprint and afterprint, matchMedia('print'), @media print,
/// @page, the page count, page ranges, and the first two pages of the print reference page as screenshots against their
/// committed references (<c>tests/reference-pages/print/article.print-page-N.png</c>).
/// </summary>
public sealed class PrintTests
{
    private static readonly PageId Page = new(1);

    // A4 in CSS px, as WebViewCore sends it by default.
    private static PrintToPdf Request(string ranges = "", bool landscape = false) =>
        new(Page, 7, 793.7f, 1122.5f, landscape, null, null, null, null, 1, false, ranges);

    [Fact]
    public async Task Beforeprint_sees_match_media_print_and_may_change_the_document_and_afterprint_follows()
    {
        await using var session = await Session.StartAsync("""
            <style>@page { size: 400px 300px; margin: 50px } div { height: 150px }</style>
            <div></div>
            <script>
              addEventListener('beforeprint', () => {
                console.log('beforeprint ' + matchMedia('print').matches);
                const added = document.createElement('div');
                added.style.breakBefore = 'page';
                document.body.appendChild(added);
              });
              addEventListener('afterprint', () => console.log('afterprint ' + matchMedia('print').matches));
            </script>
            """);

        var (finished, messages) = await session.PrintAsync(Request());

        Assert.Equal(["beforeprint true", "afterprint false"], Console(messages));
        Assert.Equal((2, (string?)null), (finished.PageCount, finished.Error));
    }

    [Fact]
    public async Task Print_rules_apply_and_screen_rules_do_not()
    {
        // On screen the page is 5000px tall; in print only a 100px block is left: one page.
        await using var session = await Session.StartAsync("""
            <style>
              @page { size: 400px 300px; margin: 0 }
              .tall { height: 5000px } .short { height: 100px }
              @media print { .tall { display: none } }
              @media screen { .short { height: 4000px } }
            </style>
            <div class="tall"></div><div class="short"></div>
            """);

        var (finished, _) = await session.PrintAsync(Request());

        Assert.Equal(1, finished.PageCount);
    }

    [Fact]
    public async Task A_long_article_fills_as_many_pages_as_its_height_needs_and_writes_a_pdf()
    {
        // @page: 400 x 300 with 50px margins leaves 200px of content: two 90px blocks per page, ten blocks on five pages.
        await using var session = await Session.StartAsync("""
            <style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } div { height: 90px }</style>
            """ + string.Concat(Enumerable.Repeat("<div></div>", 10)));

        var (finished, messages) = await session.PrintAsync(Request());
        var pdf = messages.OfType<PrintData>().SelectMany(data => data.Chunk).ToArray();

        Assert.Equal(5, finished.PageCount);
        var text = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.Contains("/Count 5", text, StringComparison.Ordinal);
        // 400 x 300 CSS px are 300 x 225 pt.
        Assert.Contains("/MediaBox [0 0 300 225]", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_raster_print_sends_the_same_pages_as_pixel_bands_at_the_printers_resolution()
    {
        // The system print dialog (#1304): two 400 x 300 pages at 300 DPI (3.125 device px per CSS px), a red block on page 1.
        await using var session = await Session.StartAsync("""
            <style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } div { height: 200px }</style>
            <div style="background:red"></div><div></div>
            """);

        var (finished, messages) = await session.PrintAsync(Request() with { RasterScale = 3.125f, Backgrounds = true });
        var bands = messages.OfType<PrintBand>().ToList();

        Assert.Equal((2, (string?)null), (finished.PageCount, finished.Error));
        Assert.Empty(messages.OfType<PrintData>());
        Assert.Equal([0, 1], bands.Select(band => band.PageIndex).Distinct());
        Assert.All(bands, band => Assert.Equal((1250, 938, 7L), (band.Width, band.Height, band.RequestId)));
        foreach (var page in bands.GroupBy(band => band.PageIndex))
        {
            // The bands of a page follow each other without a gap and end at its height.
            var top = 0;
            foreach (var band in page)
            {
                Assert.Equal(top, band.Top);
                top += band.Pixels.Length / (band.Width * 4);
            }

            Assert.Equal(938, top);
        }

        // The red block starts at the margin: 50 CSS px, so 156 device px from the top and left of page 1.
        var first = Pixels(bands.Where(band => band.PageIndex == 0));
        var red = (300 * 1250 + 300) * 4;
        Assert.Equal((0, 0, 255, 255), (first[red], first[red + 1], first[red + 2], first[red + 3]));
        var margin = (100 * 1250 + 100) * 4;
        Assert.NotEqual((0, 0, 255), (first[margin], first[margin + 1], first[margin + 2]));
    }

    private static byte[] Pixels(IEnumerable<PrintBand> bands) => bands.SelectMany(band => band.Pixels).ToArray();

    [Fact]
    public async Task Page_ranges_select_pages_and_invalid_ones_fail()
    {
        await using var session = await Session.StartAsync("""
            <style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } div { height: 200px }</style>
            """ + string.Concat(Enumerable.Repeat("<div></div>", 6)));

        var (selected, _) = await session.PrintAsync(Request("2-3, 5"));
        var (invalid, _) = await session.PrintAsync(Request("3-1"));

        Assert.Equal(3, selected.PageCount);
        Assert.Equal(0, invalid.PageCount);
        Assert.Contains("3-1", invalid.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_first_two_pages_of_the_print_reference_page_match_their_references()
    {
        var folder = Path.Combine(RepositoryRoot(), "tests", "reference-pages", "print");
        await using var session = await Session.StartAsync(File.ReadAllText(Path.Combine(folder, "article.html")));

        var pages = await session.Engine.RenderPrintedPagesAsync(Request());

        Assert.True(pages.Count >= 3, $"{pages.Count} pages");
        for (var i = 0; i < 2; i++)
        {
            var (pixels, width, height) = pages[i];
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = SKImage.FromPixelCopy(info, pixels, width * 4);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            var name = $"page-{i + 1}.png";
            var screenshots = Path.Combine(ScreenshotFolder(), "print");
            Directory.CreateDirectory(screenshots);
            File.WriteAllBytes(Path.Combine(screenshots, name), png.ToArray());

            var reference = Path.Combine(folder, $"article.print-page-{i + 1}.png");
            if (Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_UPDATE_REFERENCES") == "1")
            {
                File.WriteAllBytes(reference, png.ToArray());
                continue;
            }

            AssertSimilar(reference, pixels, width, height);
        }
    }

    // Same size, and at most 0.5 % of the pixels differ by more than 32 in a channel (font rasterisation may differ slightly).
    private static void AssertSimilar(string referencePath, byte[] pixels, int width, int height)
    {
        Assert.True(File.Exists(referencePath), $"The reference {referencePath} is missing (tests/update-references.sh writes it).");
        using var reference = SKBitmap.Decode(referencePath);
        Assert.Equal((width, height), (reference.Width, reference.Height));
        using var converted = reference.Copy(SKColorType.Bgra8888);
        var expected = converted.GetPixelSpan();
        var differing = 0;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            for (var c = 0; c < 4; c++)
            {
                if (Math.Abs(pixels[i + c] - expected[i + c]) > 32)
                {
                    differing++;
                    break;
                }
            }
        }

        Assert.True(differing <= width * height / 200, $"{differing} pixels differ from {Path.GetFileName(referencePath)}.");
    }

    private static List<string> Console(IEnumerable<EngineMessage> messages) =>
        messages.OfType<ConsoleMessage>().Select(m => m.Text).ToList();

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ManagedWebEngine.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("The repository root was not found.");
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

    private sealed class Session : IAsyncDisposable
    {
        private readonly InProcessConnection _connection;
        private readonly IAsyncEnumerator<EngineMessage> _messages;

        private Session(InProcessConnection connection)
        {
            _connection = connection;
            _messages = connection.ReadMessagesAsync(TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        }

        public Engine Engine => _connection.Engine!;

        public static async Task<Session> StartAsync(string html)
        {
            var paint = new SkiaPaintBackend();
            var services = Fakes.Services() with
            {
                Http = new Pages("<!DOCTYPE html>" + html),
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
            var session = new Session((InProcessConnection)InProcessEngine.Start(services));
            await session.SendAsync(new CreatePage(Page, 400, 300, 1));
            await session.SendAsync(new Navigate(Page, new NavigationId(1), "https://print.test/"));
            await session.UntilAsync(m => m is LoadStateChanged { State: LoadState.Complete });
            return session;
        }

        public ValueTask SendAsync(HostMessage message) => _connection.SendAsync(message, TestContext.Current.CancellationToken);

        public async Task<(PrintFinished Finished, List<EngineMessage> Messages)> PrintAsync(PrintToPdf request)
        {
            await SendAsync(request);
            var seen = await UntilAsync(m => m is PrintFinished);
            return ((PrintFinished)seen[^1], seen);
        }

        public async Task<List<EngineMessage>> UntilAsync(Func<EngineMessage, bool> match)
        {
            var seen = new List<EngineMessage>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            while (true)
            {
                if (!await _messages.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
                {
                    throw new InvalidOperationException("The engine ended.");
                }

                var message = _messages.Current;
                Assert.IsNotType<EngineFault>(message);
                if (message is FrameReady frame)
                {
                    await SendAsync(new FrameAck(Page, frame.FrameId));
                }

                seen.Add(message);
                if (match(message))
                {
                    return seen;
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _messages.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }

    private sealed class Pages(string html) : IHttpTransport
    {
        public Task<HttpResponse> SendAsync(HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            return Task.FromResult(new HttpResponse
            {
                Url = request.Url,
                Status = request.Url.Path == "/" ? 200 : 404,
                StatusText = "OK",
                Headers = headers,
                Protocol = HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(request.Url.Path == "/" ? html : string.Empty)),
            });
        }
    }
}
