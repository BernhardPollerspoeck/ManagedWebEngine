using System.Globalization;
using static ManagedWebEngine.Host.Core.Tests.CoreHarness;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>Printing to PDF in the web view core (#1301): PrintToPdfAsync, its options and chunks, and PrintRequested.</summary>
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
