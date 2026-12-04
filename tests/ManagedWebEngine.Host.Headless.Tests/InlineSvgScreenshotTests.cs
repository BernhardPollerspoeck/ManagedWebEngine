using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Inline SVG (#1267) through the whole headless engine: a link that holds only an inline svg icon with fill: currentColor
/// is drawn in the link's color, turns to its :hover color under the pointer (the svg is drawn again from its new computed
/// style) and navigates when clicked (the svg box as a whole is hit). Writes the screenshot
/// <c>screenshots/svg-images/inline-svg-hover.png</c> of the hovered state.
/// </summary>
public sealed class InlineSvgScreenshotTests
{
    private const int Width = 240;
    private const int Height = 120;

    private const string Html = """
        <!DOCTYPE html>
        <style>
          body { margin: 0; padding: 20px; background: #fff; }
          a { color: rgb(0, 0, 255); }
          a:hover { color: rgb(255, 0, 0); }
          svg { width: 80px; height: 80px; }
          svg path { fill: currentColor; }
        </style>
        <a href="https://example.test/next"><svg viewBox="0 0 8 8"><path d="M0 0h8v8H0z"/></svg></a>
        <a href="https://example.test/other"><svg viewBox="0 0 8 8"><path d="M0 0h8v8H0z"/></svg></a>
        """;

    [Fact]
    public async Task An_icon_link_takes_its_hover_color_and_a_click_on_the_svg_navigates()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(Html)), cancellation);

        var complete = false;
        var hovered = false;
        byte[]? png = null;
        string? clicked = null;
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
                    clicked = link.Url;
                    break;
                case FrameReady frame:
                    var pixels = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !hovered)
                    {
                        // Both icons in the link color.
                        var loaded = PngReader.Read(pixels);
                        loaded.AssertColor(60, 60, 0, 0, 255);
                        hovered = true;
                        await connection.SendAsync(new PointerInput(page, PointerAction.Move, 60, 60, MouseButton.None, MouseButtons.None,
                            Modifiers.None, 0), cancellation);
                    }
                    else if (hovered && png is null)
                    {
                        png = pixels;
                        await connection.SendAsync(new PointerInput(page, PointerAction.Down, 60, 60, MouseButton.Left, MouseButtons.Left,
                            Modifiers.None, 1), cancellation);
                        await connection.SendAsync(new PointerInput(page, PointerAction.Up, 60, 60, MouseButton.Left, MouseButtons.None,
                            Modifiers.None, 2), cancellation);
                    }

                    break;
            }

            if (png is not null && clicked is not null)
            {
                break;
            }
        }

        Assert.NotNull(png);
        var folder = Path.Combine(ScreenshotFolder(), "svg-images");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "inline-svg-hover.png"), png, cancellation);

        var shot = PngReader.Read(png);
        // The hovered icon in the hover color, the other one unchanged.
        shot.AssertColor(60, 60, 255, 0, 0);
        Assert.Equal((0, 0, 255), (shot.Pixel(150, 60).R, shot.Pixel(150, 60).G, shot.Pixel(150, 60).B));
        Assert.Equal("https://example.test/next", clicked);
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
