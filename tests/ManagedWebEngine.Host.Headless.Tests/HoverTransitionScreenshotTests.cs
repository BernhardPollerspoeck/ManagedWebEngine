using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// A hover effect with transition (#1184) through the whole headless engine: the pointer moves over the first of two cards,
/// and with a fixed animation time of 500 ms the frame after the hover shows its 1 s transitions half way. Writes the
/// screenshot <c>screenshots/interaction/hover-transition.png</c>.
/// </summary>
public sealed class HoverTransitionScreenshotTests
{
    private const int Width = 520;
    private const int Height = 240;

    // #36c to #d33 in 1 s linear: half way (136, 77, 128). The scale and the shadow transition with it.
    private const string Html = """
        <!DOCTYPE html>
        <style>
          body { margin: 0; padding: 60px 40px; font: 16px sans-serif; background: #f4f4f8; }
          .card { display: inline-block; width: 160px; height: 100px; margin-right: 60px; border-radius: 8px; background: #36c;
                  color: #fff; text-align: center; line-height: 100px;
                  transition: background-color 1s linear, transform 1s linear, box-shadow 1s linear; }
          .card:hover { background: #d33; transform: scale(1.2); box-shadow: 0 12px 24px rgba(0, 0, 0, 0.5); }
        </style>
        <div class="card">hovered</div><div class="card">not hovered</div>
        """;

    [Fact]
    public async Task Hovered_card_shows_its_transitions_half_way_at_a_fixed_animation_time()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start(animationTime: TimeSpan.FromMilliseconds(500));
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(Html)), cancellation);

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
                        // The loaded page: both cards at rest.
                        var loaded = PngReader.Read(pixels);
                        loaded.AssertColor(60, 110, 0x33, 0x66, 0xcc);
                        hovered = true;
                        await connection.SendAsync(new PointerInput(page, PointerAction.Move, 120, 110, MouseButton.None, MouseButtons.None,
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
        var folder = Path.Combine(ScreenshotFolder(), "interaction");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "hover-transition.png"), png, cancellation);

        var shot = PngReader.Read(png);
        // The hovered card half way from blue to red; the other card unchanged.
        shot.AssertColor(60, 110, 136, 77, 128);
        shot.AssertColor(320, 110, 0x33, 0x66, 0xcc);
        // Scaled to 1.1 half way: the card reaches 8 px beyond its left edge at x 40.
        shot.AssertColor(35, 110, 136, 77, 128);
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
