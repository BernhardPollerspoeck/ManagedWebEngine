using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The reference page with a fixed header and a fixed "to top" button, rendered through the headless engine at a viewport
/// smaller than the page and scrolled with the host message ScrollTo: both fixed boxes stay where they are in the viewport.
/// Writes the screenshot <c>screenshots/position/fixed-header-scrolled.png</c>.
/// </summary>
public sealed class FixedPositionScrollScreenshotTests
{
    private const int Width = 640;
    private const int Height = 400;
    private const float ScrollY = 500;

    [Fact]
    public async Task Fixed_header_and_button_stay_in_the_viewport_while_the_page_scrolls()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "position", "fixed-header.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var complete = false;
        var scrolled = false;
        var scrollReported = false;
        PngReader? top = null;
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
                case ScrollPositionChanged { Y: ScrollY }:
                    scrollReported = true;
                    break;
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !scrolled)
                    {
                        top = PngReader.Read(pixels);
                        scrolled = true;
                        await connection.SendAsync(new ScrollTo(page, 0, ScrollY), cancellation);
                    }
                    else if (scrollReported)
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

        Assert.NotNull(top);
        Assert.NotNull(png);
        var folder = Path.Combine(ScreenshotFolder(), "position");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "fixed-header-scrolled.png"), png, cancellation);

        var after = PngReader.Read(png);
        foreach (var frame in new[] { top, after })
        {
            // header { background: #234 } at the top, .to-top { background: #c60 } 16px from the bottom right corner.
            frame.AssertColor(5, 5, 0x22, 0x33, 0x44);
            frame.AssertColor(Width - 20, Height - 20, 0xcc, 0x66, 0x00);
        }

        // The page content moved: at scroll 0 the main padding (no background) is under the header, after scrolling a section (#dde).
        Assert.Equal(0, top.Pixel(40, 56).A);
        after.AssertColor(40, 56, 0xdd, 0xdd, 0xee);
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
