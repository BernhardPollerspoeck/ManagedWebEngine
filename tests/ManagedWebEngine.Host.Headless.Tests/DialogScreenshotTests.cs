using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// A modal dialog through the whole headless engine (tests/reference-pages/dialog/modal.html, #1236): the page opens it
/// with showModal(); a click outside it on the page's red box does not reach the box (the page is inert, the click lands
/// on the ::backdrop), and Esc fires cancel and closes the dialog, which turns the status box green. Writes the screenshot
/// <c>screenshots/dialog/modal-after-escape.png</c>.
/// </summary>
public sealed class DialogScreenshotTests
{
    private const int Width = 640;
    private const int Height = 400;
    private const float BoxRow = 150;
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Click_outside_a_modal_dialog_does_not_reach_the_page_and_Escape_closes_it()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "dialog", "modal.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);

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
        // The red page box behind the half-transparent black backdrop: darkened red.
        var open = PngReader.Read(before);
        var (x, y) = (FindBox(open), BoxRow);
        Assert.InRange(open.Pixel((int)x, (int)y).R, 100, 160);

        // A click on the page box behind the backdrop, then Esc.
        await connection.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000), cancellation);
        await connection.SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "Escape", "Escape", Modifiers.None, false, 2000), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Up, "Escape", "Escape", Modifiers.None, false, 2050), cancellation);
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
                case PageCreated { Page.Value: 2 }:
                    handled = true;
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
        var folder = Path.Combine(ScreenshotFolder(), "dialog");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "modal-after-escape.png"), after, cancellation);

        var shot = PngReader.Read(after);
        // The click did not reach the page box: still red, no backdrop any more.
        shot.AssertColor((int)x, (int)y, 255, 0, 0);
        // Esc fired cancel and closed the dialog: the status box is green.
        shot.AssertColor((int)x + 140, (int)y, 0, 128, 0);
    }

    // The left edge of the page box: the first column of the darkened red in the row of the boxes, plus a few pixels.
    private static float FindBox(PngReader image)
    {
        for (var x = 0; x < Width; x++)
        {
            var (r, g, b, _) = image.Pixel(x, (int)BoxRow);
            if (r > g + 60 && r > b + 60)
            {
                return x + 10;
            }
        }

        throw new InvalidOperationException("The page box was not found.");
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
