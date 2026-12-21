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

    // Three 400 x 300 pages with a red, a green and a blue block: each page looks different.
    private const string ThreePages = """
        <style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } div { height: 200px }</style>
        <div style="background:red"></div><div style="background:lime"></div><div style="background:blue"></div>
        """;

    [Fact]
    public async Task Preview_page_n_is_pixel_equal_to_page_n_of_the_raster_print_at_the_same_resolution()
    {
        // The print preview (#1456): the same layout, pagination and painting as the raster print of the print dialog.
        await using var session = await Session.StartAsync(ThreePages);
        var options = Request() with { Backgrounds = true, RasterScale = 1.5f };

        var (printed, printMessages) = await session.PrintAsync(options);
        var (previewed, previewMessages) = await session.PrintAsync(options with { PreviewPages = "2-3" });

        Assert.Equal((3, 3), (printed.PageCount, printed.TotalPages));
        Assert.Equal((2, 3, (string?)null), (previewed.PageCount, previewed.TotalPages, previewed.Error));
        var print = printMessages.OfType<PrintBand>().ToList();
        var preview = previewMessages.OfType<PrintBand>().ToList();
        Assert.Equal([1, 2, 3], print.Select(band => band.PageNumber).Distinct());
        Assert.Equal([2, 3], preview.Select(band => band.PageNumber).Distinct());
        Assert.All(preview, band => Assert.Equal((600, 450, 400f, 300f), (band.Width, band.Height, band.PageWidth, band.PageHeight)));
        foreach (var number in new[] { 2, 3 })
        {
            Assert.Equal(Pixels(print.Where(band => band.PageNumber == number)), Pixels(preview.Where(band => band.PageNumber == number)));
        }

        Assert.NotEqual(Pixels(preview.Where(band => band.PageNumber == 2)), Pixels(preview.Where(band => band.PageNumber == 3)));
    }

    [Fact]
    public async Task Preview_options_change_the_pages_and_the_total()
    {
        await using var session = await Session.StartAsync("""
            <style>body { margin: 0 } div { height: 500px; background: red }</style><div></div><div></div><div></div>
            """);

        var (portrait, portraitMessages) = await session.PrintAsync(Request() with { PreviewPages = "1" });
        var (landscape, landscapeMessages) = await session.PrintAsync(Request(landscape: true) with { PreviewPages = "1" });
        var (half, _) = await session.PrintAsync(Request() with { PreviewPages = "1", Scale = 0.5f });
        var (ranged, rangedMessages) = await session.PrintAsync(Request("2") with { PreviewPages = "" });
        var (outside, outsideMessages) = await session.PrintAsync(Request() with { PreviewPages = "9" });
        var (_, backgroundMessages) = await session.PrintAsync(Request() with { PreviewPages = "1", Backgrounds = true });
        var (_, marginMessages) = await session.PrintAsync(Request() with { PreviewPages = "1", Backgrounds = true, MarginTop = 0, MarginLeft = 0 });

        // 1500 px of content: 2 A4 pages in portrait (1046 px each), 3 in landscape (718 px), 1 at half the scale.
        Assert.Equal((2, 3, 1), (portrait.TotalPages, landscape.TotalPages, half.TotalPages));
        var page = portraitMessages.OfType<PrintBand>().First();
        Assert.Equal((794, 1123), (page.Width, page.Height));
        var turned = landscapeMessages.OfType<PrintBand>().First();
        Assert.Equal((1123, 794), (turned.Width, turned.Height));
        // The page ranges select page 2 only; a page the document does not have is no error, just none.
        Assert.Equal((1, 2), (ranged.PageCount, ranged.TotalPages));
        Assert.Equal([2], rangedMessages.OfType<PrintBand>().Select(band => band.PageNumber).Distinct());
        Assert.Equal((0, 2, (string?)null), (outside.PageCount, outside.TotalPages, outside.Error));
        Assert.Empty(outsideMessages.OfType<PrintBand>());
        // The red block at (40, 40) shows only with backgrounds; without margins it starts at (0, 0), else at 1 cm.
        var plain = Pixels(portraitMessages.OfType<PrintBand>());
        var colored = Pixels(backgroundMessages.OfType<PrintBand>());
        var noMargins = Pixels(marginMessages.OfType<PrintBand>());
        var inside = (40 * 794 + 40) * 4;
        var corner = (5 * 794 + 5) * 4;
        Assert.NotEqual((0, 0, 255), (plain[inside], plain[inside + 1], plain[inside + 2]));
        Assert.Equal((0, 0, 255), (colored[inside], colored[inside + 1], colored[inside + 2]));
        Assert.NotEqual((0, 0, 255), (colored[corner], colored[corner + 1], colored[corner + 2]));
        Assert.Equal((0, 0, 255), (noMargins[corner], noMargins[corner + 1], noMargins[corner + 2]));
    }

    [Fact]
    public async Task Beforeprint_fires_once_per_preview_session_and_afterprint_at_its_end()
    {
        await using var session = await Session.StartAsync(ThreePages + """
            <script>
              addEventListener('beforeprint', () => console.log('beforeprint ' + matchMedia('print').matches));
              addEventListener('afterprint', () => console.log('afterprint ' + matchMedia('print').matches));
            </script>
            """);

        var (_, first) = await session.PrintAsync(Request() with { PreviewPages = "1" });
        var (_, second) = await session.PrintAsync(Request(landscape: true) with { PreviewPages = "2" });
        // Printing from the open preview (its Print button) fires nothing either.
        var (_, printed) = await session.PrintAsync(Request());
        await session.SendAsync(new EndPrintPreview(Page));
        var (_, ended) = await session.PrintAsync(Request("1") with { PreviewPages = "1" });
        await session.SendAsync(new EndPrintPreview(Page));
        await session.SendAsync(new EndPrintPreview(Page));
        var (_, afterwards) = await session.PrintAsync(Request("1"));

        Assert.Equal(["beforeprint true"], Console(first));
        Assert.Empty(Console(second));
        Assert.Empty(Console(printed));
        // The end of the first session, the second session and its end (once), then a print of its own.
        Assert.Equal(["afterprint false", "beforeprint true", "afterprint false", "beforeprint true", "afterprint false"],
            Console(ended).Concat(Console(afterwards)));
    }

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
            MatchReference(pages[i], $"page-{i + 1}.png", Path.Combine(folder, $"article.print-page-{i + 1}.png"));
        }
    }

    [Fact]
    public async Task The_margin_boxes_of_the_margin_box_reference_page_print_with_their_counters()
    {
        // #1455: @page margin boxes with text, counter(page), counter(pages), fonts, colours and alignment, on both pages.
        var folder = Path.Combine(RepositoryRoot(), "tests", "reference-pages", "print");
        await using var session = await Session.StartAsync(File.ReadAllText(Path.Combine(folder, "margin-boxes.html")));

        var pages = await session.Engine.RenderPrintedPagesAsync(Request());

        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 2; i++)
        {
            // Something is drawn in the top margin (18mm = 68px) and in the bottom margin of every page.
            var (pixels, width, height) = pages[i];
            Assert.True(DarkPixels(pixels, width, new Rect(0, 0, width, 60)) > 20, $"page {i + 1}: top margin");
            Assert.True(DarkPixels(pixels, width, new Rect(0, height - 60, width, 60)) > 20, $"page {i + 1}: bottom margin");
            MatchReference(pages[i], $"margin-boxes-page-{i + 1}.png", Path.Combine(folder, $"margin-boxes.print-page-{i + 1}.png"));
        }
    }

    [Fact]
    public void Margin_box_content_counts_pages()
    {
        IReadOnlyList<Css.ContentItem> content =
        [
            new Css.ContentString("Page "), new Css.CounterContent("page", null, Css.ListStyleType.Decimal), new Css.ContentString(" of "),
            new Css.CounterContent("pages", null, Css.ListStyleType.Decimal), new Css.ContentString(" "),
            new Css.CounterContent("page", null, Css.ListStyleType.UpperRoman), new Css.ContentString(" "),
            new Css.CounterContent("page", null, Css.ListStyleType.LowerAlpha), new Css.ContentString(" "),
            new Css.CounterContent("chapter", null, Css.ListStyleType.Decimal),
        ];

        Assert.Equal("Page 14 of 30 XIV n 0", Core.Page.MarginBoxText(content, 14, 30));
    }

    [Fact]
    public async Task Headers_and_footers_print_when_asked_unless_the_margin_is_too_small_or_the_page_has_margin_boxes_there()
    {
        // #1455: date and title at the top, URL and page/pages at the bottom, as in Chrome.
        var folder = Path.Combine(RepositoryRoot(), "tests", "reference-pages", "print");
        await using var session = await Session.StartAsync(File.ReadAllText(Path.Combine(folder, "article.html")));
        var headers = Request() with { HeadersAndFooters = true, HeaderDate = "21.12.2026" };

        var plain = await session.Engine.RenderPrintedPagesAsync(Request());
        var withHeaders = await session.Engine.RenderPrintedPagesAsync(headers);
        // 6px margins leave no room for them.
        var small = await session.Engine.RenderPrintedPagesAsync(headers with { MarginTop = 6, MarginBottom = 6 });

        var (pixels, width, height) = withHeaders[1];
        // Page 2's margins are 12mm (45px): the header sits above the fixed header of the page (from 45px on).
        var top = new Rect(0, 0, width, 40);
        var bottom = new Rect(0, height - 40, width, 40);
        Assert.Equal(0, DarkPixels(plain[1].Pixels, width, top));
        Assert.Equal(0, DarkPixels(plain[1].Pixels, width, bottom));
        Assert.True(DarkPixels(pixels, width, top) > 20);
        Assert.True(DarkPixels(pixels, width, bottom) > 20);
        Assert.Equal(0, DarkPixels(small[1].Pixels, width, new Rect(0, 0, width, 6)));
        Assert.Equal(0, DarkPixels(small[1].Pixels, width, new Rect(0, height - 6, width, 6)));
        SaveScreenshot(withHeaders[0], "headers-and-footers-page-1.png");

        // A page with its own top margin box keeps it, and the header gives way; the footer stays.
        await using var boxed = await Session.StartAsync("""
            <title>Boxed</title>
            <style>@page { size: 400px 300px; margin: 50px; @top-right { content: "" } } body { margin: 0 }</style><p>Text</p>
            """);
        var (boxedPixels, boxedWidth, boxedHeight) = (await boxed.Engine.RenderPrintedPagesAsync(headers))[0];
        Assert.Equal(0, DarkPixels(boxedPixels, boxedWidth, new Rect(0, 0, boxedWidth, 50)));
        Assert.True(DarkPixels(boxedPixels, boxedWidth, new Rect(0, boxedHeight - 50, boxedWidth, 50)) > 20);
    }

    [Fact]
    public async Task Long_titles_and_urls_are_cut_and_leave_the_date_and_the_page_number_alone()
    {
        // #1455: 400 x 300 pages with 50px margins. The long title stays between the date and the right edge of the content
        // (centred in the room the date leaves on both sides), the long URL ends before "1/1".
        const string Style = "<style>@page { size: 400px 300px; margin: 50px } body { margin: 0 }</style><p>Text</p>";
        var request = Request() with { HeadersAndFooters = true, HeaderDate = "21.12.2026" };
        await using var shortSession = await Session.StartAsync("<title>Short</title>" + Style);
        await using var longSession = await Session.StartAsync("<title>" + string.Concat(Enumerable.Repeat("A very long title ", 30)) + "</title>" + Style,
            "https://print.test/?" + string.Concat(Enumerable.Repeat("long-query-part&", 40)));

        var (shortPixels, width, height) = (await shortSession.Engine.RenderPrintedPagesAsync(request))[0];
        var longPixels = (await longSession.Engine.RenderPrintedPagesAsync(request))[0].Pixels;

        // The date (about 54px wide from x 50) and the right of the header look the same with either title.
        Assert.Equal(Region(shortPixels, width, new Rect(0, 0, 100, 50)), Region(longPixels, width, new Rect(0, 0, 100, 50)));
        Assert.Equal(Region(shortPixels, width, new Rect(300, 0, 100, 50)), Region(longPixels, width, new Rect(300, 0, 100, 50)));
        Assert.True(DarkPixels(longPixels, width, new Rect(120, 0, 160, 50)) > DarkPixels(shortPixels, width, new Rect(120, 0, 160, 50)));
        // "1/1" at the right of the footer looks the same with either URL; the long URL fills the footer up to it.
        var number = new Rect(326, height - 50, 74, 50);
        Assert.Equal(Region(shortPixels, width, number), Region(longPixels, width, number));
        Assert.True(DarkPixels(longPixels, width, new Rect(250, height - 50, 60, 50)) > 20);
        Assert.Equal(0, DarkPixels(shortPixels, width, new Rect(250, height - 50, 60, 50)));
    }

    private static byte[] Region(byte[] pixels, int width, Rect area)
    {
        var result = new List<byte>();
        for (var y = (int)area.Y; y < (int)(area.Y + area.Height); y++)
        {
            result.AddRange(pixels.AsSpan((y * width + (int)area.X) * 4, (int)area.Width * 4).ToArray());
        }

        return [.. result];
    }

    [Fact]
    public async Task Margin_boxes_and_headers_are_the_same_in_the_raster_bands_and_the_pdf_has_the_title()
    {
        await using var session = await Session.StartAsync("""
            <title>Two pages</title>
            <style>@page { size: 400px 300px; margin: 50px; @bottom-center { content: counter(page) "/" counter(pages); color: blue } }
              body { margin: 0 } div { height: 200px }</style>
            <div></div><div></div>
            """);
        var request = Request() with { HeadersAndFooters = true, HeaderDate = "2026-12-21" };

        var pages = await session.Engine.RenderPrintedPagesAsync(request);
        var (finished, messages) = await session.PrintAsync(request with { RasterScale = 1 });
        var (_, pdfMessages) = await session.PrintAsync(request);

        Assert.Equal(2, finished.PageCount);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(pages[i].Pixels, Pixels(messages.OfType<PrintBand>().Where(band => band.PageIndex == i)));
        }

        var pdf = Encoding.Latin1.GetString(pdfMessages.OfType<PrintData>().SelectMany(data => data.Chunk).ToArray());
        Assert.Contains("/Title (Two pages)", pdf, StringComparison.Ordinal);
    }

    // The opaque pixels in the area whose colour is far from white (text and lines; BGRA, the page is transparent where
    // nothing is painted).
    private static int DarkPixels(byte[] pixels, int width, Rect area)
    {
        var count = 0;
        for (var y = (int)area.Y; y < (int)(area.Y + area.Height); y++)
        {
            for (var x = (int)area.X; x < (int)(area.X + area.Width); x++)
            {
                var i = (y * width + x) * 4;
                if (pixels[i + 3] > 128 && pixels[i] + pixels[i + 1] + pixels[i + 2] < 3 * 160)
                {
                    count++;
                }
            }
        }

        return count;
    }

    private static byte[] SaveScreenshot((byte[] Pixels, int Width, int Height) page, string name)
    {
        var info = new SKImageInfo(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var image = SKImage.FromPixelCopy(info, page.Pixels, page.Width * 4);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var screenshots = Path.Combine(ScreenshotFolder(), "print");
        Directory.CreateDirectory(screenshots);
        File.WriteAllBytes(Path.Combine(screenshots, name), png.ToArray());
        return png.ToArray();
    }

    // Saves the page as a screenshot and compares it with its committed reference (or writes the reference).
    private static void MatchReference((byte[] Pixels, int Width, int Height) page, string screenshot, string reference)
    {
        var png = SaveScreenshot(page, screenshot);
        if (Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_UPDATE_REFERENCES") == "1")
        {
            File.WriteAllBytes(reference, png);
            return;
        }

        AssertSimilar(reference, page.Pixels, page.Width, page.Height);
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

        public static async Task<Session> StartAsync(string html, string url = "https://print.test/")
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
            await session.SendAsync(new Navigate(Page, new NavigationId(1), url));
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
