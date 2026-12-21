using System.Globalization;
using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// Printing to PDF in the web view core (#1301): PrintToPdfAsync, its options and chunks, and PrintRequested; the print
/// preview (#1456).
/// </summary>
public sealed class PrintTests
{
    [Fact]
    public async Task Print_to_pdf_sends_a4_portrait_without_backgrounds_by_default_and_writes_the_chunks()
    {
        await using var harness = Start();
        var output = new MemoryStream();

        var printing = harness.Core.PrintToPdfAsync(output);
        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        harness.Deliver(new PrintData(Page, request.RequestId, [1, 2]));
        harness.Deliver(new PrintData(Page, request.RequestId, [3]));
        harness.Deliver(new PrintFinished(Page, request.RequestId, 2, null));
        harness.Pump(() => printing.IsCompleted);

        Assert.Equal(2, await printing);
        Assert.Equal([1, 2, 3], output.ToArray());
        Assert.Equal(793.7f, request.PaperWidth, 0.1f);
        Assert.Equal(1122.5f, request.PaperHeight, 0.1f);
        Assert.False(request.Landscape);
        Assert.False(request.Backgrounds);
        Assert.Null(request.MarginTop);
        Assert.Equal((1f, string.Empty), (request.Scale, request.PageRanges));
    }

    [Fact]
    public async Task Print_options_reach_the_engine_in_css_px()
    {
        await using var harness = Start();

        _ = harness.Core.PrintToPdfAsync(new MemoryStream(), new PdfPrintOptions
        {
            PaperSize = PdfPaperSize.Letter,
            Orientation = PdfOrientation.Landscape,
            Margins = new PdfMargins(25.4, 0, 12.7, 0),
            Scale = 0.5,
            PrintBackground = true,
            PageRanges = "1-2, 4",
        });

        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        Assert.Equal((816f, 1056f), (MathF.Round(request.PaperWidth), MathF.Round(request.PaperHeight)));
        Assert.True(request.Landscape);
        Assert.Equal(96f, request.MarginTop!.Value, 0.01f);
        Assert.Equal(48f, request.MarginBottom!.Value, 0.01f);
        Assert.Equal(0f, request.MarginLeft);
        Assert.Equal((0.5f, true, "1-2, 4"), (request.Scale, request.Backgrounds, request.PageRanges));
    }

    [Fact]
    public async Task Headers_and_footers_send_the_date_in_the_hosts_culture()
    {
        await using var harness = Start();
        harness.Core.Clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 9, 30, 0, TimeSpan.Zero));
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            _ = harness.Core.PrintToPdfAsync(new MemoryStream(), new PdfPrintOptions { HeadersAndFooters = true });
            _ = harness.Core.PrintToPdfAsync(new MemoryStream());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        var requests = harness.Engine.Sent.OfType<PrintToPdf>().ToList();
        Assert.Equal((true, "21.12.2026"), (requests[0].HeadersAndFooters, requests[0].HeaderDate));
        Assert.Equal((false, (string?)null), (requests[1].HeadersAndFooters, requests[1].HeaderDate));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task An_engine_error_fails_the_print()
    {
        await using var harness = Start();

        var printing = harness.Core.PrintToPdfAsync(new MemoryStream(), new PdfPrintOptions { PageRanges = "9-1" });
        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        harness.Deliver(new PrintFinished(Page, request.RequestId, 0, "The page ranges \"9-1\" are not valid."));
        harness.Pump(() => printing.IsCompleted);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => printing);
        Assert.Contains("9-1", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_crash_fails_a_running_print()
    {
        await using var harness = Start();

        var printing = harness.Core.PrintToPdfAsync(new MemoryStream());
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        harness.Pump(() => printing.IsCompleted);

        await Assert.ThrowsAsync<InvalidOperationException>(() => printing);
    }

    [Fact]
    public async Task Print_preview_assembles_the_bands_of_each_page_and_returns_the_documents_page_count()
    {
        // The print preview (#1456): the request carries the pages asked for and the scale; the bands become whole pages.
        await using var harness = Start();

        var previewing = harness.Core.RenderPrintPreviewAsync(new PdfPrintOptions { PageRanges = "2-" }, 2, "2-3");
        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        Assert.Equal(("2-3", 2f, "2-"), (request.PreviewPages, request.RasterScale, request.PageRanges));
        foreach (var band in Bands(request.RequestId))
        {
            harness.Deliver(band);
        }

        harness.Deliver(new PrintFinished(Page, request.RequestId, 2, null) { TotalPages = 5 });
        harness.Pump(() => previewing.IsCompleted);
        var preview = await previewing;

        Assert.Equal(5, preview.TotalPages);
        Assert.Equal([2, 3], preview.Pages.Select(page => page.Number));
        Assert.All(preview.Pages, page => Assert.Equal((2, 3, 210.0, 297.0), (page.PixelWidth, page.PixelHeight, Math.Round(page.WidthMm), Math.Round(page.HeightMm))));
        Assert.Equal(Enumerable.Range(0, 24).Select(i => (byte)i), preview.Pages[0].Pixels);
        Assert.Equal(Enumerable.Range(100, 24).Select(i => (byte)i), preview.Pages[1].Pixels);
    }

    [Fact]
    public async Task Preview_page_n_is_page_n_of_the_raster_print_from_the_same_bands()
    {
        await using var harness = Start();
        var printed = new List<PrintBand>();

        var printing = harness.Core.PrintToRasterAsync(new PdfPrintOptions(), 2, printed.Add);
        var previewing = harness.Core.RenderPrintPreviewAsync(new PdfPrintOptions(), 2);
        var requests = harness.Engine.Sent.OfType<PrintToPdf>().ToList();
        Assert.Equal((null, ""), (requests[0].PreviewPages, requests[1].PreviewPages));
        foreach (var request in requests)
        {
            foreach (var band in Bands(request.RequestId))
            {
                harness.Deliver(band);
            }

            harness.Deliver(new PrintFinished(Page, request.RequestId, 2, null) { TotalPages = 2 });
        }

        harness.Pump(() => printing.IsCompleted && previewing.IsCompleted);

        Assert.Equal(2, await printing);
        var preview = await previewing;
        foreach (var page in preview.Pages)
        {
            Assert.Equal(printed.Where(band => band.PageNumber == page.Number).SelectMany(band => band.Pixels), page.Pixels);
        }
    }

    [Fact]
    public async Task Ending_the_print_preview_tells_the_engine_and_a_crash_fails_a_running_preview()
    {
        await using var harness = Start();

        harness.Core.EndPrintPreview();
        var previewing = harness.Core.RenderPrintPreviewAsync();
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        harness.Pump(() => previewing.IsCompleted);

        Assert.Single(harness.Engine.Sent.OfType<EndPrintPreview>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => previewing);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => harness.Core.RenderPrintPreviewAsync(scale: 0));
    }

    // Pages 2 and 3 of A4 at 2 x 3 device pixels, in two bands each (rows 0-1 and row 2).
    private static IEnumerable<PrintBand> Bands(long requestId)
    {
        foreach (var (index, number, first) in new[] { (0, 2, 0), (1, 3, 100) })
        {
            var pixels = Enumerable.Range(first, 24).Select(i => (byte)i).ToArray();
            yield return new PrintBand(Page, requestId, index, 2, 3, 0, pixels[..16]) { PageNumber = number, PageWidth = 793.7f, PageHeight = 1122.5f };
            yield return new PrintBand(Page, requestId, index, 2, 3, 2, pixels[16..]) { PageNumber = number, PageWidth = 793.7f, PageHeight = 1122.5f };
        }
    }

    [Fact]
    public async Task Window_print_raises_print_requested()
    {
        await using var harness = Start();
        var requested = 0;
        harness.Core.PrintRequested += (_, _) => requested++;

        harness.Deliver(new PrintRequested(Page));
        harness.Pump(() => requested > 0);

        Assert.Equal(1, requested);
    }
}
