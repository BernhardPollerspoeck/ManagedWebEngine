using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests.Animations;

/// <summary>The animation timeline against the real style engine, with a clock the test sets.</summary>
public sealed class AnimationTimelineTests
{
    [Fact]
    public void Transition_starts_when_a_computed_value_changes_and_reports_its_events()
    {
        var page = new TimelinePage("#box { opacity: 1; transition: opacity 1s linear } #box.off { opacity: 0 }");
        Assert.Equal(1, page.Frame().Opacity);

        page.Box.SetAttribute("class", "off");
        Assert.Equal(1, page.Frame().Opacity, 3);
        page.Now = 250;
        Assert.Equal(0.75f, page.Frame().Opacity, 3);
        Assert.True(page.Timeline.NeedsFrames);
        page.Now = 1000;
        Assert.Equal(0, page.Frame().Opacity, 3);

        Assert.Equal([AnimationEventKind.TransitionRun, AnimationEventKind.TransitionStart, AnimationEventKind.TransitionEnd],
            page.Timeline.Events.Select(e => e.Kind));
        Assert.All(page.Timeline.Events, e => Assert.Equal("opacity", e.Name));
        Assert.False(page.Timeline.NeedsFrames);
    }

    [Fact]
    public void Transition_reversed_half_way_is_shortened()
    {
        var page = new TimelinePage("#box { opacity: 1; transition: opacity 1s linear } #box.off { opacity: 0 }");
        page.Frame();
        page.Box.SetAttribute("class", "off");
        page.Frame();
        page.Now = 500;
        Assert.Equal(0.5f, page.Frame().Opacity, 3);

        page.Box.SetAttribute("class", "");
        page.Frame();
        page.Now = 750;

        // Back from 0.5 to 1 in half the time (500 ms).
        Assert.Equal(0.75f, page.Frame().Opacity, 3);
        Assert.Contains(page.Timeline.Events, e => e.Kind == AnimationEventKind.TransitionCancel);
        page.Now = 1000;
        Assert.Equal(1, page.Frame().Opacity, 3);
    }

    [Fact]
    public void New_own_style_equal_to_the_animated_value_is_still_noticed()
    {
        var page = new TimelinePage("#box { opacity: 1; transition: opacity 1s linear } #box.off { opacity: 0 } #box.half { opacity: 0.5 }");
        page.Frame();
        page.Box.SetAttribute("class", "off");
        page.Frame();
        page.Now = 500;
        Assert.Equal(0.5f, page.Frame().Opacity, 3);

        // The new own value is exactly the animated one: the transition towards 0 must stop all the same.
        page.Box.SetAttribute("class", "half");
        page.Frame();
        page.Now = 1500;

        Assert.Equal(0.5f, page.Frame().Opacity, 3);
    }

    [Fact]
    public void Transition_is_cancelled_when_its_property_leaves_transition_property()
    {
        var page = new TimelinePage("#box { opacity: 1; transition: opacity 1s linear } #box.off { opacity: 0 } #box.now { transition: none }");
        page.Frame();
        page.Box.SetAttribute("class", "off");
        page.Frame();
        page.Now = 250;
        page.Frame();

        page.Box.SetAttribute("class", "off now");

        Assert.Equal(0, page.Frame().Opacity);
        Assert.Equal(AnimationEventKind.TransitionCancel, page.Timeline.Events[^1].Kind);
    }

    [Fact]
    public void Transition_with_a_delay_shows_the_start_value_until_it_begins()
    {
        var page = new TimelinePage("#box { width: 0px; transition: width 1s linear 500ms } #box.wide { width: 100px }");
        page.Frame();
        page.Box.SetAttribute("class", "wide");
        page.Frame();
        page.Now = 400;
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), page.Frame().Width);
        page.Now = 1000;
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Length), page.Frame().Width);
    }

    [Fact]
    public void Animation_iterates_alternately_and_reports_start_iteration_and_end()
    {
        var page = new TimelinePage("@keyframes grow { from { width: 0px } to { width: 100px } } #box { animation: grow 1s linear 2 alternate }");

        Assert.Equal(0, page.Frame().Width.Value, 3);
        page.Now = 250;
        Assert.Equal(25, page.Frame().Width.Value, 3);
        page.Now = 1250;
        // The second iteration runs backwards.
        Assert.Equal(75, page.Frame().Width.Value, 3);
        page.Now = 2500;
        Assert.Equal(LengthKind.Auto, page.Frame().Width.Kind);

        Assert.Equal([AnimationEventKind.AnimationStart, AnimationEventKind.AnimationIteration, AnimationEventKind.AnimationEnd],
            page.Timeline.Events.Select(e => e.Kind));
        Assert.Equal([0, 1000, 2000], page.Timeline.Events.Select(e => e.ElapsedTime));
        Assert.All(page.Timeline.Events, e => Assert.Equal("grow", e.Name));
        Assert.False(page.Timeline.NeedsFrames);
    }

    [Fact]
    public void Animation_fill_modes_delay_and_missing_keyframes_from_the_element_style()
    {
        var page = new TimelinePage(
            "@keyframes fade { 50% { opacity: 0 } } #box { opacity: 1; animation: fade 1s linear 500ms both }");

        // Backwards fill during the delay: the 0% keyframe, here the element's own opacity.
        Assert.Equal(1, page.Frame().Opacity, 3);
        page.Now = 750;
        Assert.Equal(0.5f, page.Frame().Opacity, 3);
        page.Now = 1000;
        Assert.Equal(0, page.Frame().Opacity, 3);
        page.Now = 5000;
        Assert.Equal(1, page.Frame().Opacity, 3);
    }

    [Fact]
    public void Paused_animation_holds_its_time_until_it_runs_again()
    {
        var page = new TimelinePage(
            "@keyframes grow { to { width: 100px } } #box { width: 0px; animation: grow 1s linear } #box.paused { animation-play-state: paused }");
        page.Frame();
        page.Now = 200;
        page.Frame();
        page.Box.SetAttribute("class", "paused");
        page.Frame();
        page.Now = 700;
        Assert.Equal(20, page.Frame().Width.Value, 3);
        Assert.False(page.Timeline.NeedsFrames);

        page.Box.SetAttribute("class", "");
        page.Frame();
        page.Now = 1000;
        Assert.Equal(50, page.Frame().Width.Value, 3);
    }

    [Fact]
    public void Keyframe_timing_function_and_steps_apply_per_segment()
    {
        var page = new TimelinePage(
            "@keyframes move { from { left: 0px; animation-timing-function: steps(2, end) } to { left: 100px } } #box { position: relative; animation: move 1s linear }");
        page.Frame();
        page.Now = 400;
        Assert.Equal(0, page.Frame().Left.Value, 3);
        page.Now = 600;
        Assert.Equal(50, page.Frame().Left.Value, 3);
    }

    [Fact]
    public void Fixed_time_samples_every_animation_that_long_after_its_start_and_asks_for_no_frames()
    {
        var page = new TimelinePage("@keyframes grow { from { width: 0px } to { width: 100px } } #box { animation: grow 1s linear }", fixedTime: 500);

        Assert.Equal(50, page.Frame().Width.Value, 3);
        Assert.False(page.Timeline.NeedsFrames);
    }

    [Fact]
    public void Animation_name_without_keyframes_does_nothing()
    {
        var page = new TimelinePage("#box { opacity: 0.5; animation: missing 1s }");

        Assert.Equal(0.5f, page.Frame().Opacity);
        Assert.Empty(page.Timeline.Events);
        Assert.False(page.Timeline.NeedsFrames);
    }
}

/// <summary>A document with one div#box styled by <paramref name="css"/>, the real style engine and a timeline on a test clock.</summary>
internal sealed class TimelinePage
{
    private static readonly StyleEnvironment Environment = new(new Size(800, 600), 1);
    private readonly AngleSharpStyleEngine _engine;

    public TimelinePage(string css, double? fixedTime = null, string boxTag = "div")
    {
        var parser = new AngleSharpCssParser();
        _engine = new AngleSharpStyleEngine(parser);
        Document = new Document(Fakes.Url("https://example.test/"));
        var html = Document.CreateElement("html");
        var body = Document.CreateElement("body");
        Document.AppendChild(html);
        html.AppendChild(Document.CreateElement("head"));
        html.AppendChild(body);
        Box = Document.CreateElement(boxTag);
        Box.SetAttribute("id", "box");
        body.AppendChild(Box);
        _engine.SetStyleSheets(Document, [parser.ParseStyleSheet(css, new CssParseOptions(Document.Url, CssOrigin.Author))]);
        Timeline = new AnimationTimeline(_engine, () => Now, fixedTime);
    }

    public double Now { get; set; }

    public Document Document { get; }

    public Element Box { get; }

    public IStyleEngine StyleEngine => _engine;

    public AnimationTimeline Timeline { get; }

    /// <summary>A rendering update's style part: the style engine, then the timeline; the box's style as layout sees it.</summary>
    public ComputedStyle Frame()
    {
        Timeline.RestoreBaseStyles();
        _engine.UpdateStyles(Document, Environment);
        Timeline.Update(Document);
        return ElementStyle.Of(Box)!.Style;
    }
}
