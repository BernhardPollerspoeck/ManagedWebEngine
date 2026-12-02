using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Events from real input through the whole headless engine (tests/reference-pages/events/interactive.html): a click on
/// the counter, a click on the link whose listener cancels the navigation, a click on the inline onclick box and a key
/// press each turn their box green. Writes the screenshot <c>screenshots/events/interactive-after-input.png</c>.
/// </summary>
public sealed class EventScreenshotTests
{
    private const int Width = 640;
    private const int Height = 260;
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Click_link_click_and_key_handlers_change_the_page_and_the_canceled_link_does_not_navigate()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "events", "interactive.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);

        // The loaded page: every box red.
        var complete = false;
        byte[]? before = null;
        while (before is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    complete = true;
                    break;
                case FrameReady frame:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    before = complete ? PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride) : null;
                    break;
            }
        }

        Assert.NotNull(before);
        var loaded = PngReader.Read(before);
        loaded.AssertColor(25, 25, 255, 0, 0);
        loaded.AssertColor(225, 25, 255, 0, 0);
        loaded.AssertColor(425, 25, 255, 0, 0);

        // Real input: the counter, the link and the inline box clicked, then Shift+K pressed.
        foreach (var (x, time) in new[] { (110f, 1000L), (310f, 3000L), (510f, 5000L) })
        {
            await connection.SendAsync(new PointerInput(Page, PointerAction.Down, x, 70, MouseButton.Left, MouseButtons.Left, Modifiers.None, time), cancellation);
            await connection.SendAsync(new PointerInput(Page, PointerAction.Up, x, 70, MouseButton.Left, MouseButtons.None, Modifiers.None, time + 50), cancellation);
        }

        await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "K", "KeyK", Modifiers.Shift, false, 6000), cancellation);
        // The engine answers in order: once the marker page exists, every input above was handled.
        await connection.SendAsync(new CreatePage(new PageId(2), 1, 1, 1), cancellation);
        var handled = false;
        byte[]? after = null;
        while (after is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LinkClicked link:
                    Assert.Fail($"The canceled link navigated to {link.Url}.");
                    break;
                case PageCreated { Page.Value: 2 }:
                    handled = true;
                    // A frame drawn after all of it.
                    await connection.SendAsync(new Resize(Page, Width, Height, 1), cancellation);
                    break;
                case FrameReady frame when frame.Page == Page:
                    var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    after = handled ? PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride) : null;
                    break;
            }
        }

        Assert.NotNull(after);
        var folder = Path.Combine(ScreenshotFolder(), "events");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "interactive-after-input.png"), after, cancellation);

        var shot = PngReader.Read(after);
        shot.AssertColor(25, 25, 0, 128, 0);
        shot.AssertColor(225, 25, 0, 128, 0);
        shot.AssertColor(425, 25, 0, 128, 0);
        // The key field's border.
        shot.AssertColor(21, 170, 0, 128, 0);
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");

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
}
