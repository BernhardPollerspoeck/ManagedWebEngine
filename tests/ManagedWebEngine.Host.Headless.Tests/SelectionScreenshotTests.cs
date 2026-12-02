using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The reference page <c>selection/selection-colors.html</c> with all its text selected (Ctrl+A) through the headless engine:
/// the default highlight, and the colours of <c>::selection</c> rules, also inherited by text inside inline elements.
/// Writes the screenshot <c>screenshots/selection/selection-colors-selected.png</c>.
/// </summary>
public sealed class SelectionScreenshotTests
{
    private const int Width = 700;
    private const int Height = 380;

    [Fact]
    public async Task Selected_text_takes_the_colours_of_the_selection_pseudo_element()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "selection", "selection-colors.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var complete = false;
        var selected = false;
        byte[]? before = null;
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
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !selected)
                    {
                        before = pixels;
                        selected = true;
                        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "a", "KeyA", Modifiers.Control, false, 0), cancellation);
                    }
                    else if (selected && !pixels.AsSpan().SequenceEqual(before))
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

        Assert.NotNull(png);
        var folder = Path.Combine(ScreenshotFolder(), "selection");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "selection-colors-selected.png"), png, cancellation);

        // Just inside the left edge of each paragraph's highlight, above the glyphs: default, warm, cool, background only; the
        // user-select: none paragraph keeps its grey background.
        var after = PngReader.Read(png);
        after.AssertColor(26, 116, 0x00, 0x78, 0xD7);
        after.AssertColor(26, 160, 0xFF, 0xD5, 0x4F);
        after.AssertColor(26, 236, 0x1B, 0x5E, 0x20);
        after.AssertColor(26, 284, 0xFF, 0xCD, 0xD2);
        after.AssertColor(500, 337, 0xF4, 0xF4, 0xF4);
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
