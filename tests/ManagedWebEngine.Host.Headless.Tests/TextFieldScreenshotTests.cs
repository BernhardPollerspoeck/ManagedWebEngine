using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Editing the fields of the reference page <c>forms-input/fields.html</c> through the headless engine with input messages
/// (#1179): a click into a field and typed text show the value, the focus ring and the caret; Shift+Home in the textarea
/// shows its selection. Writes <c>screenshots/forms-input/typing.png</c> and <c>screenshots/forms-input/selection.png</c>.
/// </summary>
public sealed class TextFieldScreenshotTests
{
    internal const int Width = 420;
    internal const int Height = 400;

    // The form starts at 20 px with a 1 px border and 16 px padding; each row is 44 px with a 16 px label.
    private const float FieldX = 60;
    private const float NameY = 37 + 16 + 8;
    private const float CommentY = 37 + 5 * 44 + 16 + 11;

    [Fact]
    public async Task Typing_into_a_field_and_selecting_in_the_textarea_show_value_ring_caret_and_selection()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "forms-input", "fields.html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        await NextFrameAfterAsync(connection, messages, page, m => m is LoadStateChanged { State: LoadState.Complete });

        await connection.SendAsync(Pointer(page, PointerAction.Down, FieldX, NameY, MouseButton.Left, MouseButtons.Left), cancellation);
        await connection.SendAsync(Pointer(page, PointerAction.Up, FieldX, NameY, MouseButton.Left, MouseButtons.None), cancellation);
        await connection.SendAsync(new TextInput(page, "Ada Lovelace"), cancellation);
        var typing = await FrameAfterSyncAsync(connection, messages, page);
        await SaveAsync("typing.png", typing, cancellation);

        // The typed text is dark on the white field, and the focus ring surrounds it.
        var typed = PngReader.Read(typing);
        Assert.Contains(Enumerable.Range(40, 60), x => typed.Pixel(x, (int)NameY).R < 100);

        await connection.SendAsync(Pointer(page, PointerAction.Down, FieldX + 150, CommentY, MouseButton.Left, MouseButtons.Left), cancellation);
        await connection.SendAsync(Pointer(page, PointerAction.Up, FieldX + 150, CommentY, MouseButton.Left, MouseButtons.None), cancellation);
        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "End", "End", Modifiers.None, false, 0), cancellation);
        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "Home", "Home", Modifiers.Shift, false, 0), cancellation);
        var selection = await FrameAfterSyncAsync(connection, messages, page);
        await SaveAsync("selection.png", selection, cancellation);

        var selected = PngReader.Read(selection);
        Assert.Contains(Enumerable.Range(40, 200), x => selected.Pixel(x, (int)CommentY) is (0x00, 0x78, 0xD7, _));
    }

    internal static PointerInput Pointer(PageId page, PointerAction action, float x, float y, MouseButton button, MouseButtons buttons) =>
        new(page, action, x, y, button, buttons, Modifiers.None, 0);

    // A Resize to the same size after the input forces a frame that shows everything sent before it.
    internal static async Task<byte[]> FrameAfterSyncAsync(IEngineConnection connection, IAsyncEnumerator<EngineMessage> messages, PageId page)
    {
        var marker = new PageId(99);
        await connection.SendAsync(new CreatePage(marker, 1, 1, 1), TestContext.Current.CancellationToken);
        await NextFrameAfterAsync(connection, messages, page, m => m is PageCreated created && created.Page == marker);
        await connection.SendAsync(new ClosePage(marker), TestContext.Current.CancellationToken);
        await connection.SendAsync(new Resize(page, Width, Height, 1), TestContext.Current.CancellationToken);
        return await NextFrameAfterAsync(connection, messages, page, _ => true);
    }

    // Reads messages (acknowledging frames) until one matches, then returns the PNG of the next frame of the page.
    internal static async Task<byte[]> NextFrameAfterAsync(IEngineConnection connection, IAsyncEnumerator<EngineMessage> messages, PageId page,
        Func<EngineMessage, bool> after)
    {
        var seen = false;
        while (await messages.MoveNextAsync())
        {
            var message = messages.Current;
            if (message is EngineFault fault)
            {
                Assert.Fail(fault.Message);
            }

            seen |= after(message);
            if (message is FrameReady frame && frame.Page == page)
            {
                var png = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                await connection.SendAsync(new FrameAck(page, frame.FrameId), TestContext.Current.CancellationToken);
                if (seen)
                {
                    return png;
                }
            }
        }

        throw new InvalidOperationException("The engine stopped before the frame.");
    }

    internal static async Task SaveAsync(string name, byte[] png, CancellationToken cancellation)
    {
        var folder = Path.Combine(ScreenshotFolder(), "forms-input");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, name), png, cancellation);
    }

    internal static string RepositoryRoot()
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
