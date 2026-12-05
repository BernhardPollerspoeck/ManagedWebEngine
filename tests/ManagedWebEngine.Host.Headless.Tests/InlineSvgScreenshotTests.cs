using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Inline SVG (#1267) through the whole headless engine. On the reference page tests/reference-pages/svg-images/inline-svg.html
/// the pointer moves over the first sprite icon, whose link turns to its :hover colour, and the svg (drawn through
/// &lt;use&gt; with fill: currentColor) is drawn again from its new computed style; writes the screenshot
/// <c>screenshots/svg-images/inline-svg-hover.png</c>. A link that holds only an inline svg navigates when clicked (the svg
/// box as a whole is hit).
/// </summary>
public sealed class InlineSvgScreenshotTests
{
    private const string ClickPage = """
        <!DOCTYPE html>
        <style>body { margin: 0; padding: 20px; } svg { width: 80px; height: 80px; } svg path { fill: currentColor; }</style>
        <a href="https://example.test/next"><svg viewBox="0 0 8 8"><path d="M0 0h8v8H0z"/></svg></a>
        """;

    [Fact]
    public async Task The_hovered_sprite_icon_of_the_reference_page_takes_the_hover_color_of_its_link()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        var url = new Uri(Path.Combine(RepositoryRoot(), "tests", "reference-pages", "svg-images", "inline-svg.html")).AbsoluteUri;
        await connection.SendAsync(new CreatePage(page, 1024, 768, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellation);

        var complete = false;
        var hovered = false;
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
                    if (complete && !hovered)
                    {
                        // The heart and the square of the sprite sheet in the links' grey (#6b7280).
                        var loaded = PngReader.Read(pixels);
                        loaded.AssertColor(40, 160, 0x6b, 0x72, 0x80);
                        loaded.AssertColor(88, 160, 0x6b, 0x72, 0x80);
                        hovered = true;
                        await connection.SendAsync(new PointerInput(page, PointerAction.Move, 40, 160, MouseButton.None, MouseButtons.None,
                            Modifiers.None, 0), cancellation);
                    }
                    else if (hovered)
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
        var folder = Path.Combine(ScreenshotFolder(), "svg-images");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "inline-svg-hover.png"), png, cancellation);

        var shot = PngReader.Read(png);
        // The hovered heart in the hover colour (#db2777), the square next to it unchanged.
        shot.AssertColor(40, 160, 0xdb, 0x27, 0x77);
        shot.AssertColor(88, 160, 0x6b, 0x72, 0x80);
    }

    [Fact]
    public async Task A_click_on_a_link_that_holds_only_an_inline_svg_navigates()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, 240, 120, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(ClickPage)), cancellation);

        var complete = false;
        var clicked = false;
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
                case LinkClicked link:
                    Assert.Equal("https://example.test/next", link.Url);
                    return;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !clicked)
                    {
                        clicked = true;
                        await connection.SendAsync(new PointerInput(page, PointerAction.Down, 60, 60, MouseButton.Left, MouseButtons.Left,
                            Modifiers.None, 0), cancellation);
                        await connection.SendAsync(new PointerInput(page, PointerAction.Up, 60, 60, MouseButton.Left, MouseButtons.None,
                            Modifiers.None, 1), cancellation);
                    }

                    break;
            }
        }

        Assert.Fail("The link was not clicked.");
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
