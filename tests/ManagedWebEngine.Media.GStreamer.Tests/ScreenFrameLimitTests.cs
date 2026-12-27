namespace ManagedWebEngine.Media.GStreamer.Tests;

/// <summary>The frame rate limit of a screen stream (#1514), by the frames' own times: no GStreamer needed.</summary>
public sealed class ScreenFrameLimitTests
{
    [Fact]
    public void A_source_of_twice_the_rate_passes_every_other_frame()
    {
        var limit = new ScreenFrameLimit(15);

        var passed = Enumerable.Range(0, 30).Where(index => limit.Pass(index / 30.0)).ToArray();

        Assert.Equal(Enumerable.Range(0, 15).Select(index => index * 2), passed);
    }

    [Fact]
    public void A_source_at_the_limit_with_jitter_loses_no_frame()
    {
        var limit = new ScreenFrameLimit(30);
        double[] times = [0, 0.0330, 0.0670, 0.0995, 0.1340, 0.1660];

        Assert.All(times, time => Assert.True(limit.Pass(time)));
    }

    // A PipeWire stream sends a frame only when the screen changed: after a pause the next frame passes at once, and the
    // limit counts from it, so no burst follows.
    [Fact]
    public void After_a_pause_the_next_frame_passes_and_the_slots_start_from_it()
    {
        var limit = new ScreenFrameLimit(10);

        Assert.True(limit.Pass(0));
        Assert.True(limit.Pass(2.03));
        Assert.False(limit.Pass(2.06));
        Assert.False(limit.Pass(2.10));
        Assert.True(limit.Pass(2.13));
    }

    // The screen rests after a frame the limit dropped: pipewiresrc's keepalive sends that frame again, and it passes.
    [Fact]
    public void A_repeat_of_a_dropped_frame_passes_with_its_old_time_or_a_new_one()
    {
        var oldTime = new ScreenFrameLimit(15);
        Assert.True(oldTime.Pass(0));
        Assert.False(oldTime.Pass(0.033));

        Assert.True(oldTime.Pass(0.033));

        var newTime = new ScreenFrameLimit(15);
        Assert.True(newTime.Pass(0));
        Assert.False(newTime.Pass(0.033));

        Assert.True(newTime.Pass(0.283));
    }

    // A repeat of a frame that passed shows nothing new: it keeps to the limit.
    [Fact]
    public void A_repeat_of_a_frame_that_passed_is_dropped_before_its_slot()
    {
        var limit = new ScreenFrameLimit(15);

        Assert.True(limit.Pass(0.5));
        Assert.False(limit.Pass(0.5));
        Assert.False(limit.Pass(0.5));
        Assert.True(limit.Pass(0.5 + 1 / 15.0));
    }
}
