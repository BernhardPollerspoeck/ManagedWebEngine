using ManagedWebEngine.Host;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>
/// Smooth scrolling and scroll snap through the headless engine (#1292): Shift+wheel over a mandatory carousel animates to
/// the next item with scroll events on the way and scrollend at the end; a resize re-snaps to the item it rested on; a
/// fragment navigation on a page with scroll-behavior: smooth animates. The pages report through their title.
/// </summary>
public sealed class ScrollSnapEndToEndTests
{
    private const int Width = 640;
    private const int Height = 480;

    private const string Carousel = """
        <body style="margin:0"><div id="c" style="display:flex;width:400px;height:120px;overflow-x:auto;overflow-y:hidden;scroll-snap-type:x mandatory">
        <div style="flex:none;width:300px;height:100px;scroll-snap-align:start"></div>
        <div style="flex:none;width:300px;height:100px;scroll-snap-align:start"></div>
        <div style="flex:none;width:300px;height:100px;scroll-snap-align:start"></div></div>
        <script>
          var c = document.getElementById('c'), scrolls = 0;
          c.addEventListener('scroll', () => scrolls++);
          c.addEventListener('scrollend', () => document.title = 'done:' + scrolls + ':' + c.scrollLeft);
        </script></body>
        """;

    [Fact]
    public async Task Shift_wheel_over_a_mandatory_carousel_animates_to_the_next_item()
    {
        // One line (40 px) to the right: not half an item, still the carousel moves on to the second one at 300.
        var title = await RunAsync(Carousel, page => new WheelInput(page, 100, 50, 0, 1, WheelDeltaMode.Line, Modifiers.Shift, 0));

        var parts = title.Split(':');
        Assert.Equal("300", parts[2]);
        Assert.True(int.Parse(parts[1]) > 1, $"Only {parts[1]} scroll event(s): the scroll did not animate.");
    }

    [Fact]
    public async Task Resize_re_snaps_to_the_item_the_carousel_rested_on()
    {
        // The items are half the viewport wide: after the resize from 640 to 800 the second item starts at 400.
        const string html = """
            <body style="margin:0"><div id="c" style="display:flex;width:100%;height:120px;overflow-x:auto;overflow-y:hidden;scroll-snap-type:x mandatory">
            <div style="flex:none;width:50vw;height:100px;scroll-snap-align:start"></div>
            <div style="flex:none;width:50vw;height:100px;scroll-snap-align:start"></div>
            <div style="flex:none;width:50vw;height:100px;scroll-snap-align:start"></div></div>
            <script>
              var c = document.getElementById('c');
              c.scrollTo({ left: 300 });
              document.title = 'before:' + c.scrollLeft;
              addEventListener('resize', () => requestAnimationFrame(() => requestAnimationFrame(() => document.title = 'done:' + c.scrollLeft)));
            </script></body>
            """;

        var title = await RunAsync(html, page => new Resize(page, 800, Height, 1));

        Assert.Equal("done:400", title);
    }

    [Fact]
    public async Task Fragment_navigation_on_a_smooth_page_animates()
    {
        const string html = """
            <html style="scroll-behavior:smooth"><body style="margin:0"><div style="height:2000px"></div><p id="far">far</p>
            <div style="height:2000px"></div>
            <script>
              var scrolls = 0;
              addEventListener('scroll', () => scrolls++);
              document.addEventListener('scrollend', () => document.title = 'done:' + scrolls + ':' + scrollY);
              setTimeout(() => location.hash = '#far', 0);
            </script></body></html>
            """;

        var title = await RunAsync(html, null);

        var parts = title.Split(':');
        Assert.Equal("2000", parts[2]);
        Assert.True(int.Parse(parts[1]) > 1, $"Only {parts[1]} scroll event(s): the jump did not animate.");
    }

    // Loads the page, sends the input once it is complete and its first frame is there, and returns the first title that
    // starts with "done:".
    private static async Task<string> RunAsync(string html, Func<PageId, HostMessage>? input)
    {
        var cancellation = TestContext.Current.CancellationToken;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var connection = HeadlessEngine.Start();
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, Width, Height, 1), cancellation);
        await connection.SendAsync(new Navigate(page, navigation, "data:text/html," + Uri.EscapeDataString(html)), cancellation);
        var complete = false;
        var sent = false;
        await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
        {
            switch (message)
            {
                case EngineFault fault:
                    Assert.Fail(fault.Message);
                    break;
                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    break;
                case TitleChanged { Title: var title } when title.StartsWith("done:", StringComparison.Ordinal):
                    return title;
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                    if (complete && !sent && input is not null)
                    {
                        sent = true;
                        await connection.SendAsync(input(page), cancellation);
                    }

                    break;
            }
        }

        throw new InvalidOperationException("The page did not report.");
    }
}
