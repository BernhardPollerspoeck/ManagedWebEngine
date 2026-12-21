using ManagedWebEngine.Host.Skia;
using SkiaSharp;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>The raw Skia host draws the core's frame, scrollbar and crash page into an SKCanvas.</summary>
public sealed class SkiaPainterTests
{
    [Fact]
    public async Task The_frame_is_drawn_pixel_for_pixel_with_the_scrollbar_beside_it()
    {
        await using var harness = CoreHarness.Start(startUrl: null);
        var core = harness.Core;
        core.SetViewport(40, 30, 1);
        harness.Deliver(new DocumentSizeChanged(CoreHarness.Page, 40, 120));
        var pixels = new byte[40 * 30 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // An opaque gradient, so every pixel differs from its neighbours.
            (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = ((byte)(i / 4 % 40 * 6), (byte)(i / 160 * 8), 0x80, 255);
        }

        var frame = harness.Engine.DeliverFrame(CoreHarness.Page, 40, 30, pixels);
        harness.Pump(() => harness.Engine.Sent.Contains(new FrameAck(CoreHarness.Page, frame.FrameId)));

        using var bitmap = new SKBitmap(new SKImageInfo(40 + (int)WebViewSkiaPainter.ScrollbarWidth, 30, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            WebViewSkiaPainter.Paint(core, canvas);
        }

        var drawn = bitmap.GetPixelSpan();
        var rowBytes = bitmap.RowBytes;
        for (var y = 0; y < 30; y++)
        {
            Assert.Equal(pixels.AsSpan(y * 160, 160).ToArray(), drawn.Slice(y * rowBytes, 160).ToArray());
        }

        // The thumb (a quarter of the track at the top) and the track below it.
        Assert.Equal(new SKColor(0xA0, 0xA0, 0xA0), bitmap.GetPixel(45, 2));
        Assert.Equal(new SKColor(0xF0, 0xF0, 0xF0), bitmap.GetPixel(45, 25));
    }

    [Fact]
    public async Task A_crashed_page_is_drawn_over_the_frame_with_its_reload_button()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        harness.Deliver(new PageCrashed(CoreHarness.Page, PageCrashReason.Exited, "The renderer process ended unexpectedly."));

        using var bitmap = new SKBitmap(new SKImageInfo(412, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            WebViewSkiaPainter.Paint(core, canvas);
        }

        var button = WebViewSkiaPainter.ReloadButton(core);
        Assert.Equal(new SKColor(0xF4, 0xF4, 0xF5), bitmap.GetPixel(2, 2));
        Assert.Equal(new SKColor(0xE0, 0xE0, 0xE3), bitmap.GetPixel((int)button.X + 4, (int)button.Y + 4));
    }

    [Fact]
    public async Task A_page_out_of_memory_shows_the_reason_on_its_crash_page()
    {
        await using var harness = CoreHarness.Start();
        // Wide enough for the whole reason in the two lines the crash page has for it.
        harness.Core.SetViewport(600, 300, 1);
        harness.Deliver(new PageCrashed(CoreHarness.Page, PageCrashReason.OutOfMemory, "The renderer process ran out of memory and ended."));

        using var bitmap = new SKBitmap(new SKImageInfo(612, 300, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            WebViewSkiaPainter.Paint(harness.Core, canvas);
        }

        // The crash page of #1466, under screenshots/crash-page/ (MANAGEDWEBENGINE_SCREENSHOTS, else the output folder).
        var root = Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var target = Path.Combine(root, "crash-page");
        Directory.CreateDirectory(target);
        using (var file = File.Create(Path.Combine(target, "out-of-memory.png")))
        {
            bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
        }

        Assert.Equal("This page ran out of memory", harness.Core.CrashHeading);
        // The heading and the reason are drawn: dark text pixels on the light page above the Reload button.
        var button = WebViewSkiaPainter.ReloadButton(harness.Core);
        var dark = Enumerable.Range((int)button.X, 200).SelectMany(x => Enumerable.Range(Math.Max(0, (int)button.Y - 80), 80)
            .Select(y => bitmap.GetPixel(x, y))).Count(pixel => pixel.Red < 100);
        Assert.True(dark > 50, $"Only {dark} dark pixels where the heading is drawn.");
    }
}
