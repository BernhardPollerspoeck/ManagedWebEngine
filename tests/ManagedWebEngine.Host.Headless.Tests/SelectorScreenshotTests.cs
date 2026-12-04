using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// #1234: clicks the custom checkbox of <c>tests/reference-pages/selectors/form-states.html</c>; its label, styled by
/// <c>input:checked + label</c>, turns from red to green, and the page after the click is written to
/// <c>screenshots/selectors/form-states-after-click.png</c>. On <c>tests/reference-pages/selectors/target-and-user-states.html</c>
/// a followed link moves <c>:target</c> to its section and typing an invalid address makes the field <c>:user-invalid</c>
/// (<c>screenshots/selectors/target-and-user-states-after-input.png</c>).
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

    [Fact]
    public async Task Following_a_link_targets_its_section_and_typing_shows_the_user_state()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "selectors", "target-and-user-states.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, 560, 1), cancellation);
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
        // No target and no user interaction yet: grey section border, grey field border.
        PngReader.Read(before).AssertColor(11, 120, 0xb0, 0xbe, 0xc5);
        PngReader.Read(before).AssertColor(11, 346, 0x9e, 0x9e, 0x9e);

        // "Go to first": the engine reports the link, and the test, as the host, navigates to it (as every host does).
        await Click(connection, 50, 53, cancellation);
        string? link = null;
        while (link is null && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LinkClicked clicked:
                    link = clicked.Url;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    break;
            }
        }

        Assert.EndsWith("#first", link, StringComparison.Ordinal);
        await connection.SendAsync(new Navigate(Page, new NavigationId(2), link!), cancellation);
        var loaded = false;
        while (!loaded && await messages.MoveNextAsync())
        {
            switch (messages.Current)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete, Navigation.Value: 2 }:
                    loaded = true;
                    break;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                    break;
            }
        }

        // Then the e-mail field and an invalid address.
        await Click(connection, 100, 346, cancellation);
        await connection.SendAsync(new TextInput(Page, "not-an-address"), cancellation);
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
                    await connection.SendAsync(new Resize(Page, Width, 560, 1), cancellation);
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
        await File.WriteAllBytesAsync(Path.Combine(folder, "target-and-user-states-after-input.png"), after, cancellation);

        var shot = PngReader.Read(after);
        // The first section is the target (amber border), the second is not; the typed field is :user-invalid (red border).
        shot.AssertColor(11, 120, 0xf9, 0xa8, 0x25);
        shot.AssertColor(11, 220, 0xb0, 0xbe, 0xc5);
        shot.AssertColor(11, 346, 0xd3, 0x2f, 0x2f);
    }

    private static async Task Click(IEngineConnection connection, float x, float y, CancellationToken cancellation)
    {
        await connection.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1000), cancellation);
        await connection.SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, 1050), cancellation);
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
