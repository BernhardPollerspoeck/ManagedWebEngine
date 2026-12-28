namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// Picture-in-Picture in the web view core (#1508): the page's state reaches the wrapper, the window's controls and size go
/// to the engine, and a crashed renderer ends Picture-in-Picture so the wrapper closes its window.
/// </summary>
public sealed class PictureInPictureTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task The_page_state_reaches_the_wrapper_controls_go_to_the_engine_and_a_crash_ends_it()
    {
        await using var harness = CoreHarness.Start();
        var core = harness.Core;
        var changes = 0;
        core.PictureInPictureChanged += (_, _) => changes++;

        harness.Deliver(new PictureInPictureChanged(Page, true, 320, 180, Paused: false));
        Assert.Equal((true, 320, 180, false, 1), (core.IsPictureInPicture, core.PictureInPictureWidth, core.PictureInPictureHeight,
            core.PictureInPicturePaused, changes));

        core.ControlPictureInPicture(PictureInPictureAction.Pause);
        Assert.Equal(new PictureInPictureControl(Page, PictureInPictureAction.Pause), harness.Engine.Sent[^1]);
        core.ResizePictureInPicture(200, 113);
        Assert.Equal(new PictureInPictureResized(Page, 200, 113), harness.Engine.Sent[^1]);

        harness.Deliver(new PageCrashed(Page, PageCrashReason.Exited, "The renderer exited."));
        Assert.Equal((false, 0, 2), (core.IsPictureInPicture, core.PictureInPictureWidth, changes));
        Assert.Null(core.PictureInPictureFrame);
    }
}
