using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The scroll reference pages (code block, chat pane, table with a fixed height) rendered through the headless engine and
/// scrolled with the wheel over their inner scroll container: the container's content moves, the viewport stays. Writes
/// <c>screenshots/scroll/&lt;page&gt;-scrolled.png</c>. Also: Space pages the viewport down.
/// </summary>
public sealed class ScrollContainerScreenshotTests
{
    private const int Width = 640;
    private const int Height = 480;

    [Theory]
    [InlineData("code-block", 150, 150, 0, 3)]
    [InlineData("code-block-sideways", 150, 150, 4, 0)]
    [InlineData("chat-pane", 150, 200, 0, 4)]
    [InlineData("fixed-height-table", 150, 200, 0, 3)]
    public async Task Wheel_over_an_inner_scroll_container_scrolls_its_content_not_the_viewport(string name, float x, float y,
        float lines, float linesDown)
    {
        var file = name == "code-block-sideways" ? "code-block" : name;
        var cancellation = TestContext.Current.CancellationToken;
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "scroll", file + ".html")).AbsoluteUri;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var complete = false;
        var wheeled = false;
        var viewportScrolled = false;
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
                case ScrollPositionChanged:
                    viewportScrolled = true;
                    break;
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !wheeled)
                    {
                        before = PngReader.Read(pixels);
                        wheeled = true;
                        await connection.SendAsync(new WheelInput(page, x, y, lines, linesDown, WheelDeltaMode.Line, Modifiers.None, 0),
                            cancellation);
                    }
                    else if (wheeled)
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
        Assert.False(viewportScrolled);
        var after = PngReader.Read(png);
        Assert.Contains(Enumerable.Range(0, 200), row => before.Pixel((int)x, (int)y - 100 + row) != after.Pixel((int)x, (int)y - 100 + row));

        if (name != "code-block-sideways")
        {
            var folder = Path.Combine(ScreenshotFolder(), "scroll");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, name + "-scrolled.png"), png, cancellation);
        }
    }

    [Fact]
    public async Task Wheel_chains_to_the_viewport_once_the_container_is_at_its_end()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var html = "<body style=\"margin:0\"><div style=\"height:200px;overflow:auto\"><div style=\"height:400px\"></div></div>"
            + "<div style=\"height:3000px\"></div></body>";
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(html)), cancellation);

        // The first wheel (100 lines) scrolls the 200 px container to its end and must not move the viewport; the second
        // one finds the container at its end and goes on to the viewport.
        var complete = false;
        var wheels = 0;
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
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && wheels < 2)
                    {
                        wheels++;
                        await connection.SendAsync(new WheelInput(page, 100, 100, 0, 100, WheelDeltaMode.Line, Modifiers.None, 0),
                            cancellation);
                    }

                    break;
                case ScrollPositionChanged scroll:
                    Assert.Equal(2, wheels);
                    Assert.True(scroll.Y > 0);
                    return;
            }
        }

        Assert.Fail("The viewport did not scroll.");
    }

    [Fact]
    public async Task Thumb_drag_survives_leaving_the_view_and_a_covered_bar_is_not_pressed()
    {
        var cancellation = TestContext.Current.CancellationToken;
        // Two 200 px containers with 1000 px of 50 px red and blue stripes: A on the left, B on the right with its bar under a
        // green box. Thumb: 40 px long, 5 px of content per pixel.
        var stripes = string.Concat(Enumerable.Range(0, 20).Select(i =>
            $"<div style=\"height:50px;background:{(i % 2 == 0 ? "red" : "blue")}\"></div>"));
        var html = "<body style=\"margin:0\">"
            + $"<div style=\"position:absolute;left:0;top:0;width:200px;height:200px;overflow:auto\">{stripes}</div>"
            + $"<div style=\"position:absolute;left:250px;top:0;width:200px;height:200px;overflow:auto\">{stripes}</div>"
            + "<div style=\"position:absolute;left:435px;top:0;width:30px;height:200px;background:green;z-index:1\"></div></body>";
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(html)), cancellation);

        var complete = false;
        var sent = false;
        (byte R, byte G, byte B, byte A) a = default, b = default;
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
                    var png = PngReader.Read(PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height,
                        frame.Buffer.Stride));
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    (a, b) = (png.Pixel(50, 25), png.Pixel(300, 25));
                    if (complete && !sent)
                    {
                        sent = true;
                        // B first: the press on its covered bar must not start a drag.
                        await connection.SendAsync(Pointer(page, PointerAction.Down, 445, 10, MouseButton.Left), cancellation);
                        await connection.SendAsync(Pointer(page, PointerAction.Move, 445, 40, MouseButton.None), cancellation);
                        await connection.SendAsync(Pointer(page, PointerAction.Up, 445, 40, MouseButton.Left), cancellation);
                        // A: the drag goes on after the pointer leaves the view and comes back; 30 px scroll 150 px.
                        await connection.SendAsync(Pointer(page, PointerAction.Down, 195, 10, MouseButton.Left), cancellation);
                        await connection.SendAsync(Pointer(page, PointerAction.Leave, 195, 10, MouseButton.None), cancellation);
                        await connection.SendAsync(Pointer(page, PointerAction.Move, 195, 40, MouseButton.None), cancellation);
                        await connection.SendAsync(Pointer(page, PointerAction.Up, 195, 40, MouseButton.Left), cancellation);
                    }
                    else if (sent && a.B > 200)
                    {
                        // A shows content 175 px down (a blue stripe); B has not moved (still its first, red stripe).
                        Assert.True(b.R > 200 && b.B < 50, $"The covered bar was pressed: {b}");
                        return;
                    }

                    break;
            }
        }

        Assert.Fail($"The thumb drag did not scroll: {a}");

        static PointerInput Pointer(PageId page, PointerAction action, float x, float y, MouseButton button) =>
            new(page, action, x, y, button, action == PointerAction.Up || action == PointerAction.Leave ? 0 : MouseButtons.Left,
                Modifiers.None, 0);
    }

    [Fact]
    public async Task Space_pages_the_viewport_down()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var html = "<body style=\"margin:0\"><div style=\"height:3000px;background:#ccc\"></div></body>";
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(html)), cancellation);

        var complete = false;
        var pressed = false;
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
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !pressed)
                    {
                        pressed = true;
                        await connection.SendAsync(new KeyInput(page, KeyAction.Down, " ", "Space", Modifiers.None, false, 0), cancellation);
                    }

                    break;
                case ScrollPositionChanged scroll:
                    Assert.Equal(Height * 0.875f, scroll.Y, 0.01f);
                    return;
            }
        }

        Assert.Fail("The page did not scroll.");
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
