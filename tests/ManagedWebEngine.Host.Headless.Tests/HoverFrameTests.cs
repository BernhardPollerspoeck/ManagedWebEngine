using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>Pointer input through the whole engine: a :hover rule restyles and repaints.</summary>
public sealed class HoverFrameTests
{
    private const string Page =
        "data:text/html,<style>body{margin:0}div{width:100px;height:100px;background:rgb(0,0,255)}div:hover{background:rgb(255,0,0)}</style><div></div>";

    [Fact]
    public async Task Pointer_over_an_element_with_a_hover_background_repaints_it_and_moving_away_restores_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 200, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), Page), cancellationToken);
        await using var messages = connection.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

        // The first frame after Complete shows the page as loaded.
        var complete = false;
        FrameReady loaded;
        while (true)
        {
            Assert.True(await messages.MoveNextAsync());
            if (messages.Current is LoadStateChanged { State: LoadState.Complete })
            {
                complete = true;
            }
            else if (messages.Current is FrameReady frame)
            {
                if (complete)
                {
                    loaded = frame;
                    break;
                }

                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
            }
        }

        Assert.Equal((0, 0, 255), PixelAt(connection, loaded, 50, 50));
        await connection.SendAsync(new FrameAck(page, loaded.FrameId), cancellationToken);

        await connection.SendAsync(new PointerInput(page, PointerAction.Move, 50, 50, MouseButton.None, MouseButtons.None, Modifiers.None, 0),
            cancellationToken);
        var hovered = await NextFrameAsync(messages);
        Assert.Equal((255, 0, 0), PixelAt(connection, hovered, 50, 50));
        await connection.SendAsync(new FrameAck(page, hovered.FrameId), cancellationToken);

        await connection.SendAsync(new PointerInput(page, PointerAction.Move, 150, 150, MouseButton.None, MouseButtons.None, Modifiers.None, 1),
            cancellationToken);
        var away = await NextFrameAsync(messages);
        Assert.Equal((0, 0, 255), PixelAt(connection, away, 50, 50));
        Assert.True(away.FrameId > hovered.FrameId && hovered.FrameId > loaded.FrameId);
    }

    [Fact]
    public async Task Tab_focuses_the_first_link_and_Enter_reports_it()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 200, 200, 1), cancellationToken);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), "data:text/html,<p>text <a href=https://example.test/one>one</a>"),
            cancellationToken);
        await using var messages = connection.ReadMessagesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        var loaded = await NextFrameAsync(messages);
        await connection.SendAsync(new FrameAck(page, loaded.FrameId), cancellationToken);

        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "Tab", "Tab", Modifiers.None, false, 0), cancellationToken);
        await connection.SendAsync(new KeyInput(page, KeyAction.Down, "Enter", "Enter", Modifiers.None, false, 1), cancellationToken);

        while (await messages.MoveNextAsync())
        {
            if (messages.Current is FrameReady frame)
            {
                await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
            }
            else if (messages.Current is LinkClicked clicked)
            {
                Assert.Equal("https://example.test/one", clicked.Url);
                return;
            }
        }

        Assert.Fail("No LinkClicked.");
    }

    private static async Task<FrameReady> NextFrameAsync(IAsyncEnumerator<EngineMessage> messages)
    {
        while (await messages.MoveNextAsync())
        {
            if (messages.Current is FrameReady frame)
            {
                return frame;
            }
        }

        throw new InvalidOperationException("The engine closed the connection.");
    }

    // The frame is BGRA8 premultiplied; the tested pixels are opaque.
    private static (int R, int G, int B) PixelAt(IEngineConnection connection, FrameReady frame, int x, int y)
    {
        var pixels = connection.Frames.GetPixels(frame.Buffer);
        var offset = y * frame.Buffer.Stride + x * 4;
        return (pixels[offset + 2], pixels[offset + 1], pixels[offset]);
    }
}
