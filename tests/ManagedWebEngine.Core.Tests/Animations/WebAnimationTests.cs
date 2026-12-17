using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core.Tests.Animations;

/// <summary>The Web Animations model on the animation timeline (#1429): script animations next to CSS ones, on a test clock.</summary>
public sealed class WebAnimationTests
{
    private const string Keyframes = "@keyframes k { from { opacity: 0; transform: translateX(0px) } to { opacity: 1; transform: translateX(100px) } }";

    [Fact]
    public void A_script_opacity_and_transform_animation_samples_like_the_same_CSS_animation()
    {
        var css = new TimelinePage($"{Keyframes} #box {{ animation: k 1s linear }}");
        var script = new TimelinePage("#box { }");
        script.Frame();
        var animation = Animate(script, 1000);
        Assert.Equal("running", animation.PlayState);
        Assert.True(animation.Pending);

        css.Frame();
        script.Frame();
        Assert.False(animation.Pending);
        css.Now = script.Now = 500;
        var expected = css.Frame();
        var actual = script.Frame();

        Assert.Equal(0.5f, actual.Opacity, 3);
        Assert.Equal(expected.Opacity, actual.Opacity, 3);
        Assert.Equal(expected.Transform, actual.Transform);
        Assert.Equal(500, animation.CurrentTime);
        Assert.True(script.Timeline.NeedsFrames);
    }

    [Fact]
    public void A_finished_animation_sends_its_finish_notice_and_without_fill_shows_the_own_style_again()
    {
        var page = new TimelinePage("#box { opacity: 0.5 }");
        page.Frame();
        var animation = Animate(page, 1000);
        animation.Listener = new Callback();
        page.Frame();
        page.Now = 1200;

        Assert.Equal(0.5f, page.Frame().Opacity, 3);
        Assert.Equal("finished", animation.PlayState);
        Assert.Equal(1000, animation.CurrentTime);
        Assert.Equal("ready;finish|1000|1200", ((WebAnimation)animation).TakeNoticeText());
    }

    [Fact]
    public void Pausing_a_CSS_animation_from_getAnimations_freezes_it_and_seeking_moves_it()
    {
        var page = new TimelinePage($"{Keyframes} #box {{ animation: k 1s linear }}");
        page.Frame();
        page.Now = 250;
        page.Frame();
        var animation = Assert.Single(page.Timeline.GetAnimations(page.Document, subtree: true));
        Assert.Equal("CSSAnimation", animation.Kind);
        Assert.Equal("k", animation.Name);

        ((IScriptAnimation)animation).Pause();
        page.Now = 300;
        page.Frame();
        page.Now = 900;
        Assert.Equal(0.3f, page.Frame().Opacity, 3);
        Assert.Equal("paused", animation.PlayState);

        animation.CurrentTime = 600;
        Assert.Equal(0.6f, page.Frame().Opacity, 3);
    }

    [Fact]
    public void Composite_add_and_fill_forwards_replacement_and_commit_styles()
    {
        var page = new TimelinePage("#box { opacity: 0.25 }");
        page.Frame();
        var first = Animate(page, 100, fill: "forwards");
        first.Listener = new Callback();
        page.Frame();
        page.Now = 200;
        Assert.Equal(1, page.Frame().Opacity, 3);
        Assert.Equal([new KeyValuePair<string, string>("opacity", "1"), new("transform", "translate(100px, 0px)")], first.CommitStyles());

        // A later filling animation of the same property replaces the first, which is removed.
        var second = Animate(page, 100, fill: "forwards", composite: "add", from: "0", to: "0.5");
        page.Frame();
        page.Now = 400;
        Assert.Equal(0.75f, page.Frame().Opacity, 3);
        Assert.Equal("removed", first.ReplaceState);
        Assert.Contains("remove|", ((WebAnimation)first).TakeNoticeText(), StringComparison.Ordinal);
        Assert.Equal([second], page.Timeline.GetAnimations(page.Box, subtree: false));
    }

    [Fact]
    public void Reverse_finish_cancel_and_playback_rate_follow_the_playback_model()
    {
        var page = new TimelinePage("#box { }");
        page.Frame();
        var animation = Animate(page, 1000);
        page.Frame();
        page.Now = 400;
        page.Frame();

        animation.UpdatePlaybackRate(2);
        page.Frame();
        page.Now = 500;
        Assert.Equal(600, animation.CurrentTime!.Value, 3);

        animation.Reverse();
        page.Frame();
        page.Now = 600;
        Assert.Equal(400, animation.CurrentTime!.Value, 3);

        animation.Finish();
        Assert.Equal(0, animation.CurrentTime);
        Assert.Equal("finished", animation.PlayState);
        Assert.Throws<InvalidOperationException>(() =>
        {
            animation.PlaybackRate = 0;
            animation.Finish();
        });

        animation.Cancel();
        Assert.Equal("idle", animation.PlayState);
        Assert.Null(animation.CurrentTime);
    }

    [Fact]
    public void Effect_timing_gives_the_computed_timing_of_delay_iterations_and_direction()
    {
        var page = new TimelinePage("#box { }");
        page.Frame();
        var animation = Animate(page, 100);
        var effect = animation.Effect!;
        effect.Timing = effect.Timing with { Delay = 50, Iterations = 3, Direction = "alternate", Fill = "both" };
        page.Frame();
        page.Now = 175;

        var timing = effect.ComputedTiming;
        Assert.Equal(350, timing.EndTime);
        Assert.Equal(300, timing.ActiveDuration);
        Assert.Equal(175, timing.LocalTime);
        Assert.Equal(1, timing.CurrentIteration);
        Assert.Equal(0.75, timing.Progress!.Value, 3);
        Assert.Throws<ArgumentException>(() => effect.Timing = effect.Timing with { Easing = "bogus" });
        Assert.Equal([0, 1], effect.GetKeyframes().Select(k => k.ComputedOffset));
    }

    private static IScriptAnimation Animate(TimelinePage page, double duration, string fill = "auto", string composite = "replace",
        string from = "0", string to = "1")
    {
        var effect = new KeyframeEffect(page.Timeline) { Target = page.Box };
        IScriptAnimationEffect script = effect;
        script.Timing = new ScriptEffectTiming(0, 0, fill, 0, 1, duration, "normal", "linear");
        script.Composite = composite;
        script.SetKeyframes([
            new ScriptKeyframe(null, "linear", "auto", [new("opacity", from), new("transform", "translateX(0px)")]),
            new ScriptKeyframe(null, "linear", "auto", [new("opacity", to), new("transform", "translateX(100px)")]),
        ]);
        IScriptAnimation animation = new WebAnimation(page.Timeline, effect);
        animation.Play();
        return animation;
    }

    private sealed class Callback : ScriptCallback;
}
