using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Picture-in-Picture (#1508) with the test media backend: requestPictureInPicture needs transient activation, the events
/// name the window, document.pictureInPictureElement follows, the video's frames reach the host as their own frame stream,
/// the window's controls and size come back, and closing the window leaves Picture-in-Picture.
/// </summary>
public sealed partial class MediaTests
{
    private const string PictureInPictureLog = """
        <script>
          const pv = document.getElementById('v');
          window.pip = [];
          pv.addEventListener('enterpictureinpicture', e => pip.push(['enter', e.pictureInPictureWindow.width, e.pictureInPictureWindow.height,
            document.pictureInPictureElement === pv, e.bubbles, e.cancelable, e instanceof PictureInPictureEvent].join(':')));
          pv.onleavepictureinpicture = e => pip.push(['leave', e.pictureInPictureWindow.width, document.pictureInPictureElement === null,
            pv.paused].join(':'));
          pv.addEventListener('click', () => pv.requestPictureInPicture().then(w => {
            w.onresize = () => pip.push('resize:' + w.width + 'x' + w.height);
            pip.push('resolved:' + (w instanceof PictureInPictureWindow));
          }, e => pip.push('click:' + e.name)));
        </script>
        """;

    [Fact]
    public async Task Picture_in_picture_needs_activation_fires_its_events_sends_frames_and_leaves_when_the_window_closes()
    {
        await using var session = await Session.OpenAsync("""<video id="v" src="/clip.test" width="320" height="180"></video>""" + PictureInPictureLog);
        await session.WaitForAsync("log.join()", "v:canplaythrough", contains: true);
        Assert.Equal("[true,null,false]", await session.EvaluateAsync(
            "[document.pictureInPictureEnabled, document.pictureInPictureElement, pv.disablePictureInPicture]"));

        // Without a user gesture: NotAllowedError; exitPictureInPicture with nothing in it: InvalidStateError.
        await session.EvaluateAsync("""
            pv.requestPictureInPicture().catch(e => pip.push('script:' + e.name));
            document.exitPictureInPicture().catch(e => pip.push('exit:' + e.name)); 0
            """);
        Assert.Equal("script:NotAllowedError,exit:InvalidStateError", await session.WaitForAsync("pip.join()", "exit:", contains: true));
        Assert.Empty(session.Seen.OfType<PictureInPictureChanged>());

        // A click on the video: the window opens with the video's size (64 × 36, the test clip's), paused as the video is.
        await session.EvaluateAsync("pip.length = 0; 0");
        await session.ClickAsync(new Primitives.Point(100, 50));
        var entered = await session.NextMessageAsync<PictureInPictureChanged>();
        Assert.Equal((true, 64, 36, true), (entered.Active, entered.Width, entered.Height, entered.Paused));
        Assert.Equal("enter:64:36:true:true:false:true,resolved:true", await session.WaitForAsync("pip.join()", "resolved", contains: true));
        Assert.Equal("true", await session.EvaluateAsync("document.pictureInPictureElement === pv"));

        // The video's current frame reaches the host in its own frame stream.
        var first = await session.NextMessageAsync<PictureInPictureFrame>();
        Assert.Equal((64, 36), (first.Width, first.Height));
        var pixels = session.Frames.GetPixels(first.Buffer).ToArray();
        Assert.Equal(255, pixels[(18 * first.Buffer.Stride) + (32 * 4) + 3]);
        await session.SendAsync(new PictureInPictureFrameAck(Page, first.FrameId));

        // Play in the window plays the video; its next frame follows the acknowledgement.
        await session.SendAsync(new PictureInPictureControl(Page, PictureInPictureAction.Play));
        Assert.False((await session.NextMessageAsync<PictureInPictureChanged>()).Paused);
        await session.WaitForAsync("log.join()", "v:playing", contains: true);
        session.Backend.Players.Single().Advance(0.5);
        var second = await session.NextMessageAsync<PictureInPictureFrame>();
        Assert.True(second.FrameId > first.FrameId);
        await session.SendAsync(new PictureInPictureFrameAck(Page, second.FrameId));

        // The person resizes the window, then closes it: resize, then leavepictureinpicture, and the video pauses.
        await session.SendAsync(new PictureInPictureResized(Page, 200, 113));
        await session.WaitForAsync("pip.join()", "resize:200x113", contains: true);
        await session.SendAsync(new PictureInPictureControl(Page, PictureInPictureAction.Close));
        var left = await session.NextMessageAsync<PictureInPictureChanged>(m => !m.Active);
        Assert.True(left.Paused);
        Assert.EndsWith(",leave:0:true:true", await session.WaitForAsync("pip.join()", "leave", contains: true), StringComparison.Ordinal);
        Assert.Equal("null", await session.EvaluateAsync("document.pictureInPictureElement"));
    }

    [Fact]
    public async Task Picture_in_picture_follows_the_disable_attribute_moves_between_videos_and_ends_when_the_video_is_removed()
    {
        await using var session = await Session.OpenAsync(
            """<video id="v" src="/clip.test" width="320" height="180" disablepictureinpicture></video>""" + PictureInPictureLog);
        await session.WaitForAsync("log.join()", "v:canplaythrough", contains: true);
        await session.ClickAsync(new Primitives.Point(100, 50));
        Assert.Equal("click:InvalidStateError", await session.WaitForAsync("pip.join()", "click:", contains: true));

        await session.EvaluateAsync("pip.length = 0; pv.disablePictureInPicture = false; 0");
        await session.ClickAsync(new Primitives.Point(100, 50));
        Assert.True((await session.NextMessageAsync<PictureInPictureChanged>()).Active);
        await session.WaitForAsync("pip.join()", "resolved", contains: true);

        // A second request of the video in it needs no activation and gives the same window.
        Assert.Equal("[64,36]", await session.EvaluateAsync("pv.requestPictureInPicture().then(w => [w.width, w.height])"));

        // While a video is in it, another one needs no activation either (the standard, as Chrome); the first one leaves. The
        // other video was never in a document (as the WPT helpers make theirs): it stays in Picture-in-Picture after the task.
        await session.EvaluateAsync("""
            window.other = document.createElement('video');
            other.src = '/clip.test';
            other.addEventListener('loadedmetadata', () => other.requestPictureInPicture().then(() => pip.push('other'), e => pip.push('other:' + e.name))); 0
            """);
        Assert.EndsWith(",leave:0:true:true,other", await session.WaitForAsync("pip.join()", "other", contains: true), StringComparison.Ordinal);
        await session.EvaluateAsync("0");
        Assert.Equal("true", await session.EvaluateAsync("document.pictureInPictureElement === other"));

        // Back to the video of the page, then it gets the disable attribute: it leaves Picture-in-Picture.
        await session.EvaluateAsync("pip.length = 0; pv.requestPictureInPicture().then(() => pip.push('back')); 0");
        await session.WaitForAsync("pip.join()", "back", contains: true);
        await session.EvaluateAsync("pv.disablePictureInPicture = true; 0");
        Assert.Contains("leave:0:true", await session.WaitForAsync("pip.join()", "leave", contains: true), StringComparison.Ordinal);

        // Nothing in it now: the request needs a gesture again; removing the video from its document ends it.
        await session.EvaluateAsync("pip.length = 0; pv.disablePictureInPicture = false; 0");
        await session.ClickAsync(new Primitives.Point(100, 50));
        await session.WaitForAsync("pip.join()", "resolved", contains: true);
        await session.EvaluateAsync("pv.remove(); 0");
        Assert.Contains("leave:0:true", await session.WaitForAsync("pip.join()", "leave", contains: true), StringComparison.Ordinal);
        Assert.False(session.Seen.OfType<PictureInPictureChanged>().LastOrDefault()?.Active ?? false);
    }
}
