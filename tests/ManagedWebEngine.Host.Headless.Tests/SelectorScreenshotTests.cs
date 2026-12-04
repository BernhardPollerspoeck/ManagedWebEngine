using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// #1234: clicks the custom checkbox of <c>tests/reference-pages/selectors/form-states.html</c>; its label, styled by
/// <c>input:checked + label</c>, turns from red to green, and the page after the click is written to
/// <c>screenshots/selectors/form-states-after-click.png</c>.
/// </summary>
public sealed class SelectorScreenshotTests
{
    private const int Width = 640;
    private const int Height = 420;
    private static readonly PageId Page = new(1);

    [Fact]
    public async Task Clicking_a_checkbox_restyles_its_label()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "selectors", "form-states.html")).AbsoluteUri;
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
        // The unchecked box's label is red, the checked one's green.
        PngReader.Read(before).AssertColor(240, 12, 0xc6, 0x28, 0x28);
        PngReader.Read(before).AssertColor(240, 52, 0x2e, 0x7d, 0x32);

        await connection.SendAsync(new PointerInput(Page, PointerAction.Down, 20, 20, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000), cancellation);
        await connection.SendAsync(new PointerInput(Page, PointerAction.Up, 20, 20, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050), cancellation);
        // The engine answers in order: once the marker page exists, the click was handled.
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
        var folder = Path.Combine(ScreenshotFolder(), "selectors");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "form-states-after-click.png"), after, cancellation);

        var shot = PngReader.Read(after);
        shot.AssertColor(240, 12, 0x2e, 0x7d, 0x32);
        shot.AssertColor(240, 52, 0x2e, 0x7d, 0x32);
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
