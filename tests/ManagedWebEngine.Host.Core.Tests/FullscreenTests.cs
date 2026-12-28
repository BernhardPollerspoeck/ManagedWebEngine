namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// The fullscreen of the web view core (#1507): a page's request is granted without a handler, refused when the handler
/// cancels it, the page leaving fullscreen reaches the handler once, and the host's own exit (Esc in the host, the window
/// restored) tells the engine and restores the old state; so does a crash of the page in fullscreen.
/// </summary>
public sealed class FullscreenTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task A_request_is_granted_without_a_handler_and_refused_when_the_handler_cancels_it()
    {
        await using var harness = CoreHarness.Start();

        harness.Deliver(new FullscreenRequested(Page, true));
        Assert.Equal(new FullscreenAnswered(Page, true), harness.Engine.Sent[^1]);
        Assert.True(harness.Core.IsFullscreen);
        harness.Deliver(new FullscreenRequested(Page, false));
        Assert.False(harness.Core.IsFullscreen);

        harness.Core.FullscreenRequested += (_, e) => e.Cancel = e.Fullscreen;
        harness.Deliver(new FullscreenRequested(Page, true));
        Assert.Equal(new FullscreenAnswered(Page, false), harness.Engine.Sent[^1]);
        Assert.False(harness.Core.IsFullscreen);
    }

    [Fact]
    public async Task Leaving_fullscreen_in_the_page_or_in_the_host_restores_the_old_state()
    {
        await using var harness = CoreHarness.Start();
        var seen = new List<bool>();
        harness.Core.FullscreenRequested += (_, e) => seen.Add(e.Fullscreen);

        harness.Deliver(new FullscreenRequested(Page, true));
        harness.Deliver(new FullscreenRequested(Page, false));
        harness.Deliver(new FullscreenRequested(Page, false));
        Assert.Equal([true, false], seen);

        harness.Deliver(new FullscreenRequested(Page, true));
        harness.Core.ExitFullscreen();
        harness.Core.ExitFullscreen();
        Assert.False(harness.Core.IsFullscreen);
        Assert.Single(harness.Engine.Sent, m => m is ExitFullscreen);
        Assert.Equal(new ExitFullscreen(Page), harness.Engine.Sent[^1]);
        // The engine's own message after the host's exit changes nothing more.
        harness.Deliver(new FullscreenRequested(Page, false));
        Assert.Equal([true, false, true], seen);

        // A page that crashes in fullscreen has left it: the handler hears it, as if the page had said so.
        harness.Deliver(new FullscreenRequested(Page, true));
        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        Assert.False(harness.Core.IsFullscreen);
        Assert.Equal([true, false, true, true, false], seen);
    }
}
