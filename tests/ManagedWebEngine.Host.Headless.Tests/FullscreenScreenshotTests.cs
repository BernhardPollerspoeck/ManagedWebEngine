using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// The Fullscreen API through the whole headless engine (#1507): a click asks for fullscreen, the test answers as the host,
/// and the element fills the viewport over its black ::backdrop. First a div (<c>screenshots/fullscreen/div.png</c>), then,
/// after Esc gave the page back, a video with its controls (<c>screenshots/fullscreen/video.png</c>).
/// </summary>
public sealed class FullscreenScreenshotTests
{
    private const int Width = 640;
    private const int Height = 400;
    private static readonly PageId Page = new(1);

    private const string Html = """
        <!DOCTYPE html>
        <style>
          body { margin: 0; background: white }
          #box { width: 200px; height: 100px; margin: 20px; background: rgba(0, 128, 255, 0.5); border: 8px solid rgb(255, 160, 0) }
          #box:fullscreen { border-color: rgb(0, 160, 0) }
          video { display: block; width: 240px; height: 135px; margin: 20px }
        </style>
        <div id="box"></div>
        <video id="v" controls></video>
        <script>
          var target = 'box';
          document.addEventListener('click', () => document.getElementById(target).requestFullscreen());
        </script>
        """;

    [Fact]
    public async Task A_div_and_a_video_fill_the_viewport_in_fullscreen_and_Escape_gives_the_page_back()
    {
        var cancellation = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        await connection.SendAsync(new CreatePage(Page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(Page, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(Html)), cancellation);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        var request = 0L;
        var time = 1000L;

        // Reads up to the message that ends the wait, acknowledging frames; returns the PNG of the frame it waited for.
        async Task<byte[]?> ReadUntil(Func<EngineMessage, bool> done, Func<bool>? frameWanted = null)
        {
            while (await messages.MoveNextAsync())
            {
                switch (messages.Current)
                {
                    case EngineFault fault:
                        Assert.Fail(fault.Message);
                        break;
                    case FrameReady frame:
                        var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                        await connection.SendAsync(new FrameAck(Page, frame.FrameId), cancellation);
                        if (frameWanted?.Invoke() == true)
                        {
                            return PngEncoder.Encode(pixels, frame.Width, frame.Height, frame.Buffer.Stride);
                        }

                        break;
                    case FullscreenRequested { Fullscreen: true }:
                        await connection.SendAsync(new FullscreenAnswered(Page, true), cancellation);
                        break;
                }

                if (done(messages.Current))
                {
                    return null;
                }
            }

            throw new InvalidOperationException("The engine stopped.");
        }

        async Task<string?> Evaluate(string expression)
        {
            var id = ++request;
            await connection.SendAsync(new EvaluateScript(Page, id, expression, ReturnByValue: true, AwaitPromise: false, null), cancellation);
            string? result = null;
            await ReadUntil(m => m is ScriptEvaluated evaluated && evaluated.RequestId == id && (result = evaluated.Result?.Json) is var _);
            return result;
        }

        // Clicks, then waits until the element is the fullscreen element and a frame after that came.
        async Task<PngReader> Fullscreen(string id, string name)
        {
            await Evaluate($"target = '{id}', 0");
            time += 1000;
            await connection.SendAsync(new PointerInput(Page, PointerAction.Down, 300, 300, MouseButton.Left, MouseButtons.Left, Modifiers.None, time), cancellation);
            await connection.SendAsync(new PointerInput(Page, PointerAction.Up, 300, 300, MouseButton.Left, MouseButtons.None, Modifiers.None, time + 50), cancellation);
            await ReadUntil(m => m is FullscreenRequested { Fullscreen: true });
            while (await Evaluate($"document.fullscreenElement === document.getElementById('{id}')") != "true")
            {
            }

            // A resize forces a fresh frame of the fullscreen state.
            await connection.SendAsync(new Resize(Page, Width, Height, 1), cancellation);
            var png = await ReadUntil(_ => false, () => true);
            var folder = Path.Combine(ScreenshotFolder(), "fullscreen");
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(Path.Combine(folder, name), png!, cancellation);
            return PngReader.Read(png!);
        }

        await ReadUntil(m => m is LoadStateChanged { State: LoadState.Complete });

        var div = await Fullscreen("box", "div.png");
        // The div fills the viewport: its :fullscreen border (green) at the edges, its half-transparent blue inside over the
        // black ::backdrop, nothing of the white page.
        div.AssertColor(2, 2, 0, 160, 0);
        div.AssertColor(Width - 3, Height - 3, 0, 160, 0);
        div.AssertColor(Width / 2, Height / 2, 0, 64, 128);

        await connection.SendAsync(new KeyInput(Page, KeyAction.Down, "Escape", "Escape", Modifiers.None, false, time + 500), cancellation);
        await connection.SendAsync(new KeyInput(Page, KeyAction.Up, "Escape", "Escape", Modifiers.None, false, time + 550), cancellation);
        await ReadUntil(m => m is FullscreenRequested { Fullscreen: false });
        Assert.Equal("[null,200]", await Evaluate("[document.fullscreenElement, document.getElementById('box').clientWidth]"));

        var video = await Fullscreen("v", "video.png");
        // The video fills the viewport: black over the black ::backdrop, its control bar at the bottom.
        video.AssertColor(Width / 2, Height / 3, 0, 0, 0, tolerance: 8);
        video.AssertColor(40, 40, 0, 0, 0, tolerance: 8);
    }

    private static string ScreenshotFolder() =>
        Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } folder
            ? folder
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
}
