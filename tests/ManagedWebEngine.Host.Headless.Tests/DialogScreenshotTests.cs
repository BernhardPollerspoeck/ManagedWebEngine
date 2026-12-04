using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// A modal dialog through the whole headless engine (tests/reference-pages/dialog/modal.html, #1236): the page opens it
/// with showModal(); a click outside it on the page's red box does not reach the box (the page is inert, the click lands
/// on the ::backdrop), and Esc fires cancel and closes the dialog, which turns the status box green. Writes the screenshot
/// <c>screenshots/dialog/modal-after-escape.png</c>. Popovers through the same path: a click outside an auto popover closes
/// it and reaches the page past a manual toast, and Esc skips manual popovers on top.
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

    [Fact]
    public async Task Popovers_light_dismiss_on_a_real_click_let_clicks_through_and_Escape_skips_manual_popovers()
    {
        const string html = """
            <style>body { margin: 0 } #page { position: absolute; left: 300px; top: 200px; width: 100px; height: 100px; background: red }
            #menu { margin: 0; top: 10px; left: 10px; right: auto; bottom: auto; width: 100px; height: 100px }
            #toast { margin: 0; top: auto; left: auto; right: 10px; bottom: 10px }
            #invoker { position: absolute; left: 300px; top: 50px; width: 100px; height: 40px }</style>
            <button id="invoker" popovertarget="gone">Open</button><div id="gone" popover>Gone</div>
            <div id="page"></div><div id="menu" popover>Menu</div><div id="toast" popover="manual">Toast</div><dialog id="d">Dialog</dialog>
            <script>
              var clicks = 0, log = [];
              const menu = document.getElementById('menu'), toast = document.getElementById('toast'), d = document.getElementById('d');
              document.getElementById('page').addEventListener('click', () => clicks++);
              menu.addEventListener('toggle', e => log.push('menu ' + e.newState));
              d.addEventListener('cancel', () => log.push('cancel'));
              d.addEventListener('close', () => log.push('close'));
              const gone = document.getElementById('gone');
              gone.addEventListener('beforetoggle', () => { log.push('removed'); gone.remove(); });
              menu.showPopover();
              toast.showPopover();
            </script>
            """;
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(html)), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        var request = 0L;

        async Task<string?> Evaluate(string expression)
        {
            var id = ++request;
            await connection.SendAsync(new EvaluateScript(Page, id, expression, ReturnByValue: true, AwaitPromise: false, null), cancellation);
            while (await messages.MoveNextAsync())
            {
                switch (messages.Current)
                {
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                        break;
                    case ScriptEvaluated evaluated when evaluated.RequestId == id:
                        Assert.Null(evaluated.Exception);
                        return evaluated.Result?.Json;
                }
            }

            throw new InvalidOperationException("The engine stopped.");
        }

        async Task Click(float x, float y, long time)
        {
            await connection.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Left, MouseButtons.Left, Modifiers.None, time), cancellation);
            await connection.SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Left, MouseButtons.None, Modifiers.None, time + 50), cancellation);
        }

        async Task Escape(long time)
        {
            await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "Escape", "Escape", Modifiers.None, false, time), cancellation);
            await connection.SendAsync(new KeyInput(Page, KeyAction.Up, "Escape", "Escape", Modifiers.None, false, time + 50), cancellation);
        }

        const string state = "clicks + ' ' + log.join(',') + ' ' + toast.matches(':popover-open')";
        while (await messages.MoveNextAsync() && messages.Current is not LoadStateChanged { State: LoadState.Complete })
        {
            if (messages.Current is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
            }
        }

        // A click outside the auto popover, next to the manual toast, closes the menu and reaches the page.
        await Click(350, 250, 1000);
        Assert.Equal("\"1 menu open,menu closed true\"", await Evaluate(state));

        // Esc with the manual toast above the menu in the top layer closes the menu; the toast stays.
        await Evaluate("menu.showPopover(); toast.hidePopover(); toast.showPopover(); ''");
        await Escape(2000);
        Assert.Equal("\"1 menu open,menu closed,menu open,menu closed true\"", await Evaluate(state));

        // Esc with the manual toast above a modal dialog asks the dialog to close.
        await Evaluate("d.showModal(); toast.hidePopover(); toast.showPopover(); ''");
        await Escape(3000);
        Assert.Equal("\"1 menu open,menu closed,menu open,menu closed,cancel,close true\"", await Evaluate(state));
        Assert.Equal("false", await Evaluate("d.open"));

        // A popovertarget button runs the popover steps without exceptions: a beforetoggle listener that removes the
        // popover leaves it hidden, and the engine goes on.
        await Click(350, 70, 4000);
        Assert.Equal("\"1 menu open,menu closed,menu open,menu closed,cancel,close,removed true\"", await Evaluate(state));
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
