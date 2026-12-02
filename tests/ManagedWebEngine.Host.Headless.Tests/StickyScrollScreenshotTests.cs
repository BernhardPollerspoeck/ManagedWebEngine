using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The sticky reference pages rendered through the headless engine at a viewport smaller than the page and scrolled: the
/// page header and the sidebar with the host message ScrollTo, the table head with the wheel over its scroll area. The
/// sticky box stays in view (its colour at the probe point after scrolling). Writes
/// <c>screenshots/sticky/&lt;page&gt;-scrolled.png</c>; the render step writes the pages before scrolling.
/// </summary>
public sealed class StickyScrollScreenshotTests
{
    private const int Width = 640;
    private const int Height = 400;

    [Theory]
    // header { background: #234 } at the top of the viewport.
    [InlineData("page-header", false, 600, 5, 5, 0x22, 0x33, 0x44)]
    // aside { top: 16px; background: #2a6 } 16px below the top of the viewport.
    [InlineData("sidebar", false, 600, 20, 22, 0x22, 0xaa, 0x66)]
    // th { background: #369 } at the top of the table's scroll area, scrolled 3 lines with the wheel.
    [InlineData("table-head", true, 3, 240, 64, 0x33, 0x66, 0x99)]
    public async Task Sticky_box_stays_in_view_while_its_container_scrolls(string name, bool wheel, float amount, int x, int y,
        byte r, byte g, byte b)
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "sticky", name + ".html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var complete = false;
        var scrolled = false;
        var scrollReported = false;
        PngReader? before = null;
        byte[]? png = null;
        await foreach (var message in connection.ReadMessagesAsync(cancellation))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    break;
                case ScrollPositionChanged scroll when !wheel && scroll.Y == amount:
                    scrollReported = true;
                    break;
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !scrolled)
                    {
                        before = PngReader.Read(pixels);
                        scrolled = true;
                        await connection.SendAsync(wheel
                            ? new WheelInput(page, 150, 200, 0, amount, WheelDeltaMode.Line, Modifiers.None, 0)
                            : new ScrollTo(page, 0, amount), cancellation);
                    }
                    else if (scrolled && (wheel || scrollReported))
                    {
                        png = pixels;
                    }

                    break;
            }

            if (png is not null)
            {
                break;
            }
        }

        Assert.NotNull(before);
        Assert.NotNull(png);
        var folder = Path.Combine(ScreenshotFolder(), "sticky");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, name + "-scrolled.png"), png, cancellation);

        var after = PngReader.Read(png);
        after.AssertColor(x, y, r, g, b);
        // The content around the sticky box moved.
        Assert.Contains(Enumerable.Range(0, Height), row => before.Pixel(x, row) != after.Pixel(x, row));
    }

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
}
