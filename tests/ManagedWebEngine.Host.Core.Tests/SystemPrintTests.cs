using ManagedWebEngine.Host.Printing;
using Tmds.DBus.Protocol;
using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The system print dialog (#1304): the dialog results mapped to the print layout, the GDI page output against a fake device,
/// the portal's requests and the "not available" path, and the raster print of the web view core.
/// </summary>
public sealed class SystemPrintTests
{
    [Fact]
    public void A_windows_dialog_result_maps_paper_orientation_ranges_and_copies_to_the_print_layout()
    {
        // A4 portrait at 600 DPI, pages 1-2 and 5, three collated copies.
        var portrait = WindowsPrintJob.From(new WindowsPrintChoice(4960, 7016, 600, 600, 100, 100, [(1, 2), (5, 5)], 3, true), false, headersAndFooters: true);

        Assert.Equal(210, portrait.Layout.PaperSize.WidthMm, 0.1);
        Assert.Equal(297, portrait.Layout.PaperSize.HeightMm, 0.1);
        Assert.Equal(PdfOrientation.Portrait, portrait.Layout.Orientation);
        Assert.Equal("1-2, 5", portrait.Layout.PageRanges);
        Assert.False(portrait.Layout.PrintBackground);
        // Headers and footers (#1455) as SystemPrintOptions asks.
        Assert.True(portrait.Layout.HeadersAndFooters);
        // Margins and scale stay as for "print to PDF": the page's @page rules, else 1 cm; 100 %.
        Assert.Null(portrait.Layout.Margins);
        Assert.Equal(1, portrait.Layout.Scale);
        Assert.Equal(6.25f, portrait.RasterScale);
        Assert.Equal((3, 1), (portrait.Runs, portrait.PageRepeat));

        // Letter landscape at 300 DPI, all pages, two uncollated copies: each page twice in a row, the document once.
        var landscape = WindowsPrintJob.From(new WindowsPrintChoice(3300, 2550, 300, 300, 0, 0, [], 2, false), true, headersAndFooters: false);

        Assert.Equal(215.9, landscape.Layout.PaperSize.WidthMm, 0.1);
        Assert.Equal(279.4, landscape.Layout.PaperSize.HeightMm, 0.1);
        Assert.Equal(PdfOrientation.Landscape, landscape.Layout.Orientation);
        Assert.Equal(string.Empty, landscape.Layout.PageRanges);
        Assert.True(landscape.Layout.PrintBackground);
        Assert.False(landscape.Layout.HeadersAndFooters);
        Assert.Equal(3.125f, landscape.RasterScale);
        Assert.Equal((1, 2), (landscape.Runs, landscape.PageRepeat));
    }

    [Fact]
    public void The_gdi_output_starts_and_ends_each_page_with_its_bands_and_repeats_uncollated_copies()
    {
        var device = new FakeDevice();
        var writer = new PrintPageWriter(device, repeat: 2);

        // Page 1: 2 x 3 pixels in two bands; page 2: one band.
        writer.Write(Band(0, top: 0, rows: 2, height: 3));
        writer.Write(Band(0, top: 2, rows: 1, height: 3));
        writer.Write(Band(1, top: 0, rows: 3, height: 3));

        Assert.Equal(
        [
            "StartPage", "Rows 0+2", "Rows 2+1", "EndPage", "StartPage", "Rows 0+2", "Rows 2+1", "EndPage",
            "StartPage", "Rows 0+3", "EndPage", "StartPage", "Rows 0+3", "EndPage",
        ], device.Calls);
    }

    [Fact]
    public void Page_pixels_are_laid_on_white_paper_for_gdi()
    {
        // Transparent, opaque red, half-transparent black (premultiplied): white, red, grey; alpha is always opaque.
        byte[] pixels = [0, 0, 0, 0, 0, 0, 255, 255, 0, 0, 0, 128];

        Assert.Equal([255, 255, 255, 255, 0, 0, 255, 255, 127, 127, 127, 255], PrintPageWriter.OnWhite(pixels));
    }

    [Fact]
    public void A_portal_page_setup_maps_paper_and_orientation_to_the_print_layout()
    {
        var layout = PortalPrinter.LayoutOf(new Dictionary<string, VariantValue>
        {
            ["PPDName"] = VariantValue.String("Letter"),
            ["Width"] = VariantValue.Double(215.9),
            ["Height"] = VariantValue.Double(279.4),
            ["Orientation"] = VariantValue.String("landscape"),
        }, printBackground: false, headersAndFooters: true);

        Assert.Equal(PdfPaperSize.Letter, layout.PaperSize);
        Assert.Equal(PdfOrientation.Landscape, layout.Orientation);
        Assert.True(layout.HeadersAndFooters);
        Assert.Equal((string.Empty, (PdfMargins?)null, 1.0), (layout.PageRanges, layout.Margins, layout.Scale));

        // Without a page setup: A4 portrait, as "print to PDF".
        var empty = PortalPrinter.LayoutOf(new Dictionary<string, VariantValue>(), printBackground: true, headersAndFooters: false);
        Assert.Equal((PdfPaperSize.A4, PdfOrientation.Portrait, true, false), (empty.PaperSize, empty.Orientation, empty.PrintBackground, empty.HeadersAndFooters));
    }

    [Fact]
    public void The_portal_requests_carry_the_window_the_title_the_pdf_and_the_token()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, "%PDF-1.7"u8.ToArray());
            using var pdf = File.OpenHandle(path);
            var parent = PortalPrinter.ParentWindow(0x3a00007);

            var prepare = PortalPrinter.PreparePrintCall(parent, "Drafts", "mwe1");
            var print = PortalPrinter.PrintCall(parent, "Drafts", pdf, 42, "mwe2");

            Assert.Equal(("PreparePrint", "ssa{sv}a{sv}a{sv}", "x11:3a00007", "Drafts"), (prepare.Member, prepare.Signature, prepare.Parent, prepare.Title));
            Assert.Null(prepare.Pdf);
            Assert.Equal(("mwe1", true), (prepare.Options["handle_token"].GetString(), prepare.Options["modal"].GetBool()));
            Assert.False(prepare.Options.ContainsKey("token"));

            Assert.Equal(("Print", "ssha{sv}", "x11:3a00007", "Drafts"), (print.Member, print.Signature, print.Parent, print.Title));
            Assert.Same(pdf, print.Pdf);
            Assert.Equal((42u, "mwe2", true), (print.Options["token"].GetUInt32(), print.Options["handle_token"].GetString(), print.Options["modal"].GetBool()));
            // The descriptor is the PDF, read from its start.
            var head = new byte[5];
            RandomAccess.Read(print.Pdf!, head, 0);
            Assert.Equal("%PDF-"u8.ToArray(), head);

            Assert.Equal(string.Empty, PortalPrinter.ParentWindow(0));
            Assert.Equal("/org/freedesktop/portal/desktop/request/1_42/mwe1", PortalPrinter.RequestPath(":1.42", "mwe1"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Without_a_session_bus_or_portal_printing_is_not_available()
    {
        await using var harness = Start();

        Assert.Equal(SystemPrintResult.NotAvailable, await PortalPrinter.PrintAsync(harness.Core, new SystemPrintOptions(), null));
        var missing = Path.Combine(Path.GetTempPath(), $"mwe-no-bus-{Guid.NewGuid():N}");
        Assert.Equal(SystemPrintResult.NotAvailable, await PortalPrinter.PrintAsync(harness.Core, new SystemPrintOptions(), $"unix:path={missing}"));
        // Nothing went to the engine: no PDF was printed.
        Assert.Empty(harness.Engine.Sent.OfType<PrintToPdf>());
    }

    [Fact]
    public async Task A_page_that_does_not_exist_cannot_be_printed_through_the_dialog()
    {
        var core = new WebViewCore();

        await Assert.ThrowsAsync<InvalidOperationException>(() => core.PrintAsync());
    }

    [Fact]
    public async Task A_raster_print_asks_for_the_printers_resolution_and_hands_on_the_bands()
    {
        await using var harness = Start();
        var bands = new List<PrintBand>();

        var printing = harness.Core.PrintToRasterAsync(new PdfPrintOptions { PageRanges = "2" }, 6.25f, bands.Add);
        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        harness.Deliver(new PrintBand(Page, request.RequestId, 0, 2, 1, 0, new byte[8]));
        harness.Deliver(new PrintFinished(Page, request.RequestId, 1, null));
        harness.Pump(() => printing.IsCompleted);

        Assert.Equal(1, await printing);
        Assert.Equal((6.25f, "2"), (request.RasterScale, request.PageRanges));
        Assert.Single(bands);
    }

    private static PrintBand Band(int page, int top, int rows, int height) => new(Page, 1, page, 2, height, top, new byte[2 * rows * 4]);

    private sealed class FakeDevice : IPrintDevice
    {
        public List<string> Calls { get; } = [];

        public void StartDoc(string title) => Calls.Add($"StartDoc {title}");

        public void StartPage() => Calls.Add("StartPage");

        public void DrawRows(int top, int width, int rows, byte[] pixels)
        {
            Assert.Equal(width * rows * 4, pixels.Length);
            Calls.Add($"Rows {top}+{rows}");
        }

        public void EndPage() => Calls.Add("EndPage");

        public void EndDoc() => Calls.Add("EndDoc");

        public void AbortDoc() => Calls.Add("AbortDoc");
    }
}
