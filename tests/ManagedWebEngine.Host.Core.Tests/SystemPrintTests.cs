using System.Runtime.InteropServices;
using ManagedWebEngine.Host.Printing;
using Tmds.DBus.Protocol;
using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The system print dialog (#1304): the dialog results mapped to the print layout, the GDI page output against a fake device,
/// the portal's requests and the "not available" path, and the raster print of the web view core; the preview's options
/// preset in the dialogs and the dialogs' answers read back (#1484).
/// </summary>
public sealed class SystemPrintTests
{
    [Fact]
    public void A_windows_dialog_result_maps_paper_orientation_ranges_and_copies_to_the_print_layout()
    {
        // A4 portrait at 600 DPI, pages 1-2 and 5, three collated copies.
        var portrait = WindowsPrintJob.From(new WindowsPrintChoice(4960, 7016, 600, 600, 100, 100, [(1, 2), (5, 5)], 3, true),
            new SystemPrintOptions { HeadersAndFooters = true });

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
        var landscape = WindowsPrintJob.From(new WindowsPrintChoice(3300, 2550, 300, 300, 0, 0, [], 2, false), new SystemPrintOptions { PrintBackground = true });

        Assert.Equal(215.9, landscape.Layout.PaperSize.WidthMm, 0.1);
        Assert.Equal(279.4, landscape.Layout.PaperSize.HeightMm, 0.1);
        Assert.Equal(PdfOrientation.Landscape, landscape.Layout.Orientation);
        Assert.Equal(string.Empty, landscape.Layout.PageRanges);
        Assert.True(landscape.Layout.PrintBackground);
        Assert.False(landscape.Layout.HeadersAndFooters);
        Assert.Equal(3.125f, landscape.RasterScale);
        Assert.Equal((1, 2), (landscape.Runs, landscape.PageRepeat));
        Assert.Equal((0, false), (landscape.DeviceCopies, landscape.Grayscale));
    }

    [Fact]
    public void A_windows_dialog_result_keeps_the_previews_margins_and_scale_and_reads_copies_duplex_and_colour_of_the_devmode()
    {
        var preview = new SystemPrintOptions
        {
            PaperSize = PdfPaperSize.A4, Orientation = PdfOrientation.Portrait, Margins = new PdfMargins(5, 6, 7, 8), Scale = 0.8, PageRanges = "2-3",
        };
        // The person turned it to Letter landscape in the dialog: the dialog's paper wins, margins and scale stay the preview's.
        var letter = new WindowsPrintChoice(3300, 2550, 300, 300, 0, 0, [(2, 3)], 1, false);

        var job = WindowsPrintJob.From(letter, preview);

        Assert.Equal(215.9, job.Layout.PaperSize.WidthMm, 0.1);
        Assert.Equal(PdfOrientation.Landscape, job.Layout.Orientation);
        Assert.Equal((new PdfMargins(5, 6, 7, 8), 0.8, "2-3"), (job.Layout.Margins, job.Layout.Scale, job.Layout.PageRanges));
        Assert.Equal((1, 1, 0), (job.Runs, job.PageRepeat, job.DeviceCopies));

        // The driver makes the copies (dmCopies 3): the document goes once.
        var driver = WindowsPrintJob.From(letter with { Copies = 1, DeviceCopies = 3 }, preview);
        Assert.Equal((1, 1, 0), (driver.Runs, driver.PageRepeat, driver.DeviceCopies));

        // Duplex with copies the app would make: they go to the driver, so no copy starts on the back of another.
        var duplex = WindowsPrintJob.From(letter with { Copies = 2, Collate = true, Duplex = true }, preview);
        Assert.Equal((1, 1, 2, true), (duplex.Runs, duplex.PageRepeat, duplex.DeviceCopies, duplex.DeviceCollate));

        // Black and white: the pages go to the printer in grey.
        Assert.True(WindowsPrintJob.From(letter with { Monochrome = true }, preview).Grayscale);
        Assert.False(job.Grayscale);
    }

    [Fact]
    public void The_windows_dialog_opens_with_the_previews_paper_and_orientation_and_pages()
    {
        // The printer's DEVMODE (here: a driver's, with its own custom paper fields set) gets the preview's paper and orientation.
        var devMode = new DEVMODEW { dmFields = 0x100 | 0x4 | 0x8, dmPaperLength = 1000, dmPaperWidth = 500, dmCopies = 1 };
        WindowsDevMode.Preset(ref devMode, PdfPaperSize.A4, PdfOrientation.Portrait);
        Assert.Equal((0x100u | 0x1 | 0x2, (short)1, (short)9), (devMode.dmFields, devMode.dmOrientation, devMode.dmPaperSize));
        WindowsDevMode.Preset(ref devMode, PdfPaperSize.Letter, PdfOrientation.Landscape);
        Assert.Equal((0x103u, (short)2, (short)1), (devMode.dmFields, devMode.dmOrientation, devMode.dmPaperSize));
        // Another size: DMPAPER 0 with length and width of the portrait paper in 0.1 mm.
        WindowsDevMode.Preset(ref devMode, new PdfPaperSize(148, 210), PdfOrientation.Landscape);
        Assert.Equal((0x10Fu, (short)2, (short)0, (short)2100, (short)1480),
            (devMode.dmFields, devMode.dmOrientation, devMode.dmPaperSize, devMode.dmPaperLength, devMode.dmPaperWidth));
        // The structure has the size of wingdi.h's DEVMODEW.
        Assert.Equal(220, Marshal.SizeOf<DEVMODEW>());

        // The pages: 1-based, an open end up to the dialog's last page; invalid text fails as in the engine.
        Assert.Equal([(1, 3), (5, 5), (8, 9999)], PrintRanges.Parse("1-3, 5, 8-"));
        Assert.Equal([(1, 4)], PrintRanges.Parse("-4"));
        Assert.Empty(PrintRanges.Parse(" "));
        Assert.Throws<InvalidOperationException>(() => PrintRanges.Parse("3-1"));
        Assert.Throws<InvalidOperationException>(() => PrintRanges.Parse("0"));
        // Past the dialogs' last page: refused in both dialogs alike, not dropped.
        Assert.Throws<InvalidOperationException>(() => PrintRanges.Parse("10000"));
        Assert.Throws<InvalidOperationException>(() => PrintRanges.Parse("2-10000"));
    }

    [Fact]
    public void The_windows_devmode_answer_gives_the_copies_the_driver_makes_duplex_and_colour()
    {
        // Without the fields: nothing read, whatever the members hold.
        Assert.Equal((0, false, false), WindowsDevMode.Read(new DEVMODEW { dmCopies = 3, dmDuplex = 2, dmColor = 1 }));
        // DM_COPIES, DM_DUPLEX (vertical) and DM_COLOR (monochrome).
        Assert.Equal((3, true, true), WindowsDevMode.Read(new DEVMODEW { dmFields = 0x100 | 0x1000 | 0x800, dmCopies = 3, dmDuplex = 2, dmColor = 1 }));
        // Horizontal duplex counts, simplex and colour do not.
        Assert.Equal((1, true, false), WindowsDevMode.Read(new DEVMODEW { dmFields = 0x100 | 0x1000 | 0x800, dmCopies = 1, dmDuplex = 3, dmColor = 2 }));
        Assert.False(WindowsDevMode.Read(new DEVMODEW { dmFields = 0x1000, dmDuplex = 1 }).Duplex);

        // Copies handed to the driver: dmCopies and dmCollate with their fields.
        var devMode = new DEVMODEW { dmFields = 0x3 };
        WindowsDevMode.WriteCopies(ref devMode, 2, collate: true);
        Assert.Equal((0x3u | 0x100 | 0x8000, (short)2, (short)1), (devMode.dmFields, devMode.dmCopies, devMode.dmCollate));
        WindowsDevMode.WriteCopies(ref devMode, 4, collate: false);
        Assert.Equal(((short)4, (short)0), (devMode.dmCopies, devMode.dmCollate));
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
        // In black and white: the red's luma (0.299 * 255), white and grey stay.
        Assert.Equal([255, 255, 255, 255, 76, 76, 76, 255, 127, 127, 127, 255], PrintPageWriter.OnWhite(pixels, grayscale: true));
    }

    [Fact]
    public void The_portal_dialog_opens_with_the_previews_paper_orientation_margins_and_pages()
    {
        var preview = new SystemPrintOptions
        {
            PaperSize = PdfPaperSize.Letter, Orientation = PdfOrientation.Landscape, Margins = new PdfMargins(5, 6, 7, 8), Scale = 1.5,
            PageRanges = "1-3, 5, 8-",
        };

        var settings = PortalPrinter.SettingsOf(preview);
        var pageSetup = PortalPrinter.PageSetupOf(preview);

        Assert.Equal(("landscape", "na_letter", "215.9", "279.4"),
            (settings["orientation"].GetString(), settings["paper-format"].GetString(), settings["paper-width"].GetString(), settings["paper-height"].GetString()));
        // The portal counts pages from 0; an open end runs to the last page the dialog knows.
        Assert.Equal(("ranges", "0-2,4,7-9998"), (settings["print-pages"].GetString(), settings["page-ranges"].GetString()));
        // The scale is in the PDF, not in the settings, so the print system does not apply it twice.
        Assert.False(settings.ContainsKey("scale"));
        Assert.Equal(("na_letter", "US Letter", 215.9, 279.4, "landscape"), (pageSetup["Name"].GetString(), pageSetup["DisplayName"].GetString(),
            pageSetup["Width"].GetDouble(), pageSetup["Height"].GetDouble(), pageSetup["Orientation"].GetString()));
        Assert.Equal((5.0, 6.0, 7.0, 8.0), (pageSetup["MarginTop"].GetDouble(), pageSetup["MarginRight"].GetDouble(),
            pageSetup["MarginBottom"].GetDouble(), pageSetup["MarginLeft"].GetDouble()));

        // The defaults: A4 portrait, all pages, the page's own margins.
        var defaults = new SystemPrintOptions();
        var plain = PortalPrinter.SettingsOf(defaults);
        var plainSetup = PortalPrinter.PageSetupOf(defaults);
        Assert.Equal(("portrait", "iso_a4", "all"), (plain["orientation"].GetString(), plain["paper-format"].GetString(), plain["print-pages"].GetString()));
        Assert.False(plain.ContainsKey("page-ranges"));
        Assert.Equal(("iso_a4", "A4"), (plainSetup["Name"].GetString(), plainSetup["DisplayName"].GetString()));
        Assert.False(plainSetup.ContainsKey("MarginTop"));
        // Another size: a self-describing PWG name.
        Assert.Equal("custom_mwe_100x150mm", PortalPrinter.SettingsOf(new SystemPrintOptions { PaperSize = new(100, 150) })["paper-format"].GetString());
        Assert.Throws<InvalidOperationException>(() => PortalPrinter.SettingsOf(new SystemPrintOptions { PageRanges = "x" }));
    }

    [Fact]
    public void The_portals_answer_wins_for_paper_and_orientation_and_the_pdf_keeps_the_previews_margins_and_scale()
    {
        var preview = new SystemPrintOptions
        {
            Margins = new PdfMargins(5, 6, 7, 8), Scale = 1.5, PrintBackground = true, HeadersAndFooters = true, PageRanges = "2",
        };
        // The answer of PreparePrint after the person chose Letter landscape: its page setup and settings.
        var answer = new Dictionary<string, VariantValue>
        {
            ["PPDName"] = VariantValue.String("Letter"),
            ["Width"] = VariantValue.Double(215.9),
            ["Height"] = VariantValue.Double(279.4),
            ["Orientation"] = VariantValue.String("landscape"),
        };
        var answerSettings = new Dictionary<string, VariantValue>
        {
            ["orientation"] = VariantValue.String("landscape"), ["paper-width"] = VariantValue.String("215.9"), ["paper-height"] = VariantValue.String("279.4"),
            ["print-pages"] = VariantValue.String("ranges"), ["page-ranges"] = VariantValue.String("1"), ["n-copies"] = VariantValue.String("2"),
            ["duplex"] = VariantValue.String("vertical"), ["use-color"] = VariantValue.String("false"),
        };

        var layout = PortalPrinter.LayoutOf(answer, answerSettings, preview);

        Assert.Equal((PdfPaperSize.Letter, PdfOrientation.Landscape), (layout.PaperSize, layout.Orientation));
        Assert.Equal((new PdfMargins(5, 6, 7, 8), 1.5, true, true), (layout.Margins, layout.Scale, layout.PrintBackground, layout.HeadersAndFooters));
        // Pages, copies, duplex and colour are the token's: the print system applies them, so the PDF holds every page.
        Assert.Equal(string.Empty, layout.PageRanges);

        // Without a page setup the settings' paper and orientation count (A5 landscape, in mm as strings).
        var fromSettings = PortalPrinter.LayoutOf(new Dictionary<string, VariantValue>(), new Dictionary<string, VariantValue>
        {
            ["orientation"] = VariantValue.String("reverse_landscape"), ["paper-width"] = VariantValue.String("148"), ["paper-height"] = VariantValue.String("210"),
        }, preview);
        Assert.Equal((new PdfPaperSize(148, 210), PdfOrientation.Landscape), (fromSettings.PaperSize, fromSettings.Orientation));

        // Without either: the preview's paper and orientation.
        var unanswered = PortalPrinter.LayoutOf(new Dictionary<string, VariantValue>(), new Dictionary<string, VariantValue>(),
            preview with { PaperSize = PdfPaperSize.Letter, Orientation = PdfOrientation.Landscape });
        Assert.Equal((PdfPaperSize.Letter, PdfOrientation.Landscape), (unanswered.PaperSize, unanswered.Orientation));
        var empty = PortalPrinter.LayoutOf(new Dictionary<string, VariantValue>(), new Dictionary<string, VariantValue>(), new SystemPrintOptions());
        Assert.Equal((PdfPaperSize.A4, PdfOrientation.Portrait, (PdfMargins?)null, 1.0), (empty.PaperSize, empty.Orientation, empty.Margins, empty.Scale));
    }

    [Fact]
    public async Task A_portal_print_presets_the_dialog_takes_its_paper_and_prints_the_pdf_with_the_token()
    {
        await using var harness = Start();
        // The person turned the dialog to Letter landscape and asked for two copies.
        await using var bus = new FakePortalBus(0, new()
        {
            ["token"] = ("u", 7u),
            ["settings"] = ("a{sv}", new Dictionary<string, (string, object)>
            {
                ["orientation"] = ("s", "landscape"), ["paper-format"] = ("s", "na_letter"), ["n-copies"] = ("s", "2"),
            }),
            ["page-setup"] = ("a{sv}", new Dictionary<string, (string, object)>
            {
                ["Name"] = ("s", "na_letter"), ["Width"] = ("d", 215.9), ["Height"] = ("d", 279.4), ["Orientation"] = ("s", "landscape"),
            }),
        });
        var preview = new SystemPrintOptions
        {
            Title = "Drafts", Margins = new PdfMargins(10, 10, 10, 10), Scale = 0.5, PageRanges = "2-3", HeadersAndFooters = true,
        };

        var printing = Task.Run(() => PortalPrinter.PrintAsync(harness.Core, preview, bus.Address));
        harness.Pump(() => harness.Engine.Sent.OfType<PrintToPdf>().Any() || printing.IsCompleted);
        var request = harness.Engine.Sent.OfType<PrintToPdf>().Single();
        harness.Deliver(new PrintData(Page, request.RequestId, "%PDF-"u8.ToArray()));
        harness.Deliver(new PrintFinished(Page, request.RequestId, 3, null));
        harness.Pump(() => printing.IsCompleted);

        Assert.Equal(SystemPrintResult.Printed, await printing);
        // PreparePrint as the portal read it: the preview's paper, orientation, pages (from 0) and margins.
        var prepare = bus.PreparePrint!;
        Assert.Equal("Drafts", prepare[1]);
        var settings = (Dictionary<string, object>)prepare[2];
        Assert.Equal(["portrait", "iso_a4", "ranges", "1-2"],
            new[] { settings["orientation"], settings["paper-format"], settings["print-pages"], settings["page-ranges"] }.Cast<string>());
        var setup = (Dictionary<string, object>)prepare[3];
        Assert.Equal("iso_a4", setup["Name"]);
        Assert.Equal([210.0, 297.0, 10.0, 10.0], new[] { setup["Width"], setup["Height"], setup["MarginTop"], setup["MarginLeft"] }.Cast<double>());
        // The PDF: the dialog's paper and orientation, the preview's margins, scale and headers and footers, every page.
        Assert.Equal((816f, 1056f), (MathF.Round(request.PaperWidth), MathF.Round(request.PaperHeight)));
        Assert.True(request.Landscape);
        Assert.Equal((0.5f, string.Empty, true), (request.Scale, request.PageRanges, request.HeadersAndFooters));
        Assert.Equal(37.8f, request.MarginTop!.Value, 0.1f);
        // Print with the dialog's token: the print system applies its pages and copies.
        var print = bus.Print!;
        Assert.Equal("Drafts", print[1]);
        Assert.Equal(7u, ((Dictionary<string, object>)print[^1])["token"]);
    }

    [Fact]
    public async Task A_portal_dialog_closed_without_printing_prints_nothing()
    {
        await using var harness = Start();
        await using var bus = new FakePortalBus(1, []);

        var result = await Task.Run(() => PortalPrinter.PrintAsync(harness.Core, new SystemPrintOptions(), bus.Address));

        Assert.Equal(SystemPrintResult.Cancelled, result);
        Assert.NotNull(bus.PreparePrint);
        Assert.Null(bus.Print);
        Assert.Empty(harness.Engine.Sent.OfType<PrintToPdf>());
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
            var settings = PortalPrinter.SettingsOf(new SystemPrintOptions());
            var pageSetup = PortalPrinter.PageSetupOf(new SystemPrintOptions());

            var prepare = PortalPrinter.PreparePrintCall(parent, "Drafts", settings, pageSetup, "mwe1");
            var print = PortalPrinter.PrintCall(parent, "Drafts", pdf, 42, "mwe2");

            Assert.Equal(("PreparePrint", "ssa{sv}a{sv}a{sv}", "x11:3a00007", "Drafts"), (prepare.Member, prepare.Signature, prepare.Parent, prepare.Title));
            Assert.Null(prepare.Pdf);
            Assert.Same(settings, prepare.Settings);
            Assert.Same(pageSetup, prepare.PageSetup);
            Assert.Equal(("mwe1", true), (prepare.Options["handle_token"].GetString(), prepare.Options["modal"].GetBool()));
            Assert.False(prepare.Options.ContainsKey("token"));

            Assert.Equal(("Print", "ssha{sv}", "x11:3a00007", "Drafts"), (print.Member, print.Signature, print.Parent, print.Title));
            Assert.Same(pdf, print.Pdf);
            Assert.Null(print.Settings);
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
    public async Task The_portal_is_available_only_when_the_session_bus_answers_for_it()
    {
        await using var bus = new FakePortalBus(0, []);
        var missing = Path.Combine(Path.GetTempPath(), $"mwe-no-bus-{Guid.NewGuid():N}");

        Assert.True(await Task.Run(() => PortalPrinter.IsAvailableAsync(bus.Address)));
        Assert.False(await PortalPrinter.IsAvailableAsync(null));
        Assert.False(await PortalPrinter.IsAvailableAsync($"unix:path={missing}"));
        // Asking opens no dialog.
        Assert.Null(bus.PreparePrint);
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
