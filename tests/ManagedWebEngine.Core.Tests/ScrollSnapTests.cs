using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

/// <summary>Smooth scrolls on a fake clock and the choice of scroll snap positions (#1292).</summary>
public sealed class ScrollSnapTests
{
    private static readonly Document Page = new(Fakes.Url("https://example.test/"));

    [Fact]
    public void Smooth_scroll_eases_over_a_distance_based_duration_and_ends_at_its_target()
    {
        var time = 0.0;
        var animations = new ScrollAnimations(() => time);
        var scroller = Page.CreateElement("div");
        animations.Start(scroller, new Point(0, 0), new Point(0, 400));
        var duration = ScrollAnimations.DurationFor(400);
        Assert.Equal(300, duration, 3);

        var start = Assert.Single(animations.Tick());
        Assert.Equal(0, start.Position.Y);
        time = duration / 4;
        var quarter = Assert.Single(animations.Tick()).Position.Y;
        time = duration / 2;
        var half = Assert.Single(animations.Tick()).Position.Y;
        time = duration * 3 / 4;
        var threeQuarters = Assert.Single(animations.Tick()).Position.Y;

        // Ease-in-out: slow at the ends, the middle at half the distance.
        Assert.InRange(quarter, 1, 100);
        Assert.Equal(200, half, 1);
        Assert.InRange(threeQuarters, 300, 399);
        Assert.True(animations.Running);

        time = duration;
        var end = Assert.Single(animations.Tick());
        Assert.Equal(new Point(0, 400), end.Position);
        Assert.True(end.Ended);
        Assert.False(animations.Running);
        Assert.Empty(animations.Tick());
    }

    [Fact]
    public void Duration_grows_with_the_distance_up_to_a_cap()
    {
        Assert.True(ScrollAnimations.DurationFor(100) < ScrollAnimations.DurationFor(1000));
        Assert.Equal(ScrollAnimations.MaxDuration, ScrollAnimations.DurationFor(100_000));
    }

    [Fact]
    public void New_target_during_an_animation_retargets_it_from_where_it_is()
    {
        var time = 0.0;
        var animations = new ScrollAnimations(() => time);
        var scroller = Page.CreateElement("div");
        animations.Start(scroller, default, new Point(0, 1000));
        time = ScrollAnimations.DurationFor(1000) / 2;
        var middle = Assert.Single(animations.Tick()).Position;

        animations.Start(scroller, middle, new Point(0, 200));
        Assert.Equal(new Point(0, 200), animations.TargetOf(scroller));
        Assert.Equal(middle, Assert.Single(animations.Tick()).Position);

        time += ScrollAnimations.MaxDuration;
        var end = Assert.Single(animations.Tick());
        Assert.Equal(new Point(0, 200), end.Position);
        Assert.True(end.Ended);
    }

    [Fact]
    public void Wheel_click_eases_out_briefly_and_a_quick_second_click_extends_it_without_jumping_back()
    {
        var time = 0.0;
        var animations = new ScrollAnimations(() => time);
        var scroller = Page.CreateElement("div");
        Assert.InRange(ScrollAnimations.WheelDuration, 100, 150);

        animations.StartWheel(scroller, default, new Point(0, 40));
        Assert.Equal(0, Assert.Single(animations.Tick()).Position.Y);
        time = ScrollAnimations.WheelDuration / 2;
        var half = Assert.Single(animations.Tick()).Position.Y;

        // Ease-out: fast at first, past the middle of the way at half the time.
        Assert.InRange(half, 21, 39);

        // A second click on its way: from where the scroller is to the first click's target plus the second.
        animations.StartWheel(scroller, new Point(0, half), new Point(0, animations.TargetOf(scroller)!.Value.Y + 40));
        Assert.Equal(new Point(0, 80), animations.TargetOf(scroller));
        var positions = new List<float>();
        for (var step = 0; step <= 10; step++)
        {
            time = ScrollAnimations.WheelDuration / 2 + ScrollAnimations.WheelDuration * step / 10;
            positions.Add(Assert.Single(animations.Tick()).Position.Y);
        }

        Assert.Equal(half, positions[0]);
        Assert.Equal(positions.Order(), positions);
        Assert.Equal(80, positions[^1]);
        Assert.False(animations.Running);
    }

    [Fact]
    public void Mandatory_snaps_to_the_nearest_position_and_in_the_direction_of_a_short_wheel_step()
    {
        var (container, items) = Carousel(mandatory: true);

        // scrollTo(130): the nearest item start is 100.
        var (offset, area, _) = ScrollSnap.Snap(container, default, new Point(130, 0), default);
        Assert.Equal(100, offset.X);
        Assert.Same(items[1], area);

        // A wheel step of 40 px to the right from 100 goes on to the next item, back to the left to the previous one.
        Assert.Equal(200, ScrollSnap.Snap(container, new Point(100, 0), new Point(140, 0), new Point(1, 0)).Offset.X);
        Assert.Equal(0, ScrollSnap.Snap(container, new Point(100, 0), new Point(60, 0), new Point(-1, 0)).Offset.X);

        // At the end of the range there is nothing further: it stays on the last one.
        Assert.Equal(300, ScrollSnap.Snap(container, new Point(300, 0), new Point(340, 0), new Point(1, 0)).Offset.X);
    }

    [Fact]
    public void Proximity_snaps_only_close_to_a_snap_position()
    {
        var (container, _) = Carousel(mandatory: false);

        // A third of the 100 px snapport: within 33 px it snaps, further away it stays.
        Assert.Equal(100, ScrollSnap.Snap(container, default, new Point(120, 0), default).Offset.X);
        var (offset, area, _) = ScrollSnap.Snap(container, default, new Point(150, 0), default);
        Assert.Equal(150, offset.X);
        Assert.Null(area);
    }

    [Fact]
    public void Scroll_snap_stop_always_keeps_a_scroll_from_passing_over_an_area()
    {
        var (container, items) = Carousel(mandatory: true, alwaysStopAt: 1);

        // A long fling from 0 towards 300 stops at the item with scroll-snap-stop: always.
        var (offset, area, _) = ScrollSnap.Snap(container, default, new Point(290, 0), new Point(1, 0));
        Assert.Equal(100, offset.X);
        Assert.Same(items[1], area);

        // Starting on it, the next fling goes on.
        Assert.Equal(300, ScrollSnap.Snap(container, new Point(100, 0), new Point(290, 0), new Point(1, 0)).Offset.X);
    }

    [Fact]
    public void Scroll_padding_shrinks_the_snapport_and_scroll_margin_grows_the_area()
    {
        var item = Page.CreateElement("div");
        var style = ComputedStyle.Initial with
        {
            ScrollSnapAxis = ScrollSnapAxis.Y,
            ScrollSnapStrictness = ScrollSnapStrictness.Mandatory,
            ScrollPaddingTop = new LengthPercentage(10, true),
        };
        // An area at y 500 with scroll-margin-top 20 (its rect starts at 480); the scrollport is 200 high, so the padding is 20.
        var area = new SnapArea(item, new Rect(0, 480, 100, 120), ScrollSnapAlign.None, ScrollSnapAlign.Start, false);
        var container = SnapContainer.Of(style, new Rect(0, 0, 100, 200), new Point(0, 2000), [area])!;

        Assert.Equal(460, ScrollSnap.Snap(container, default, new Point(0, 400), default).Offset.Y);

        // End and center alignment against the snapport 20..200.
        var end = area with { AlignY = ScrollSnapAlign.End };
        Assert.Equal(400, ScrollSnap.PositionOf(container with { Areas = [end] }, end, default).Y);
        var center = area with { AlignY = ScrollSnapAlign.Center };
        Assert.Equal(430, ScrollSnap.PositionOf(container with { Areas = [center] }, center, default).Y);
    }

    [Fact]
    public void Resnap_follows_the_snapped_area_when_a_layout_moves_it()
    {
        var (container, items) = Carousel(mandatory: true);

        // Snapped to item 2 at 200; a resize makes the items 150 wide: item 2 now starts at 300.
        var wider = container with
        {
            Areas = items.Select((item, i) => new SnapArea(item, new Rect(i * 150, 0, 150, 100), ScrollSnapAlign.Start,
                ScrollSnapAlign.None, false)).ToList(),
            MaxOffset = new Point(500, 0),
        };
        Assert.Equal(new Point(300, 0), ScrollSnap.Resnap(wider, items[2], null, new Point(200, 0)));
    }

    [Fact]
    public void Resnap_leaves_a_scroller_alone_when_the_layout_did_not_move_its_area()
    {
        var (container, items) = Carousel(mandatory: true);

        // The same layout (every frame lays out): nothing to do, so an offset given since (a thumb drag) is kept.
        Assert.Null(ScrollSnap.Resnap(container, items[2], null, new Point(200, 0)));
        // An area that is gone keeps its axis.
        Assert.Null(ScrollSnap.Resnap(container with { Areas = [] }, items[2], null, new Point(200, 0)));
    }

    // Four 100 px items side by side in a 100 px wide carousel (scroll range 0..300), snapped at their start.
    private static (SnapContainer Container, Element[] Items) Carousel(bool mandatory, int alwaysStopAt = -1)
    {
        var items = Enumerable.Range(0, 4).Select(_ => Page.CreateElement("div")).ToArray();
        var areas = items.Select((item, i) =>
            new SnapArea(item, new Rect(i * 100, 0, 100, 100), ScrollSnapAlign.Start, ScrollSnapAlign.None, i == alwaysStopAt)).ToList();
        var style = ComputedStyle.Initial with
        {
            ScrollSnapAxis = ScrollSnapAxis.X,
            ScrollSnapStrictness = mandatory ? ScrollSnapStrictness.Mandatory : ScrollSnapStrictness.Proximity,
        };
        return (SnapContainer.Of(style, new Rect(0, 0, 100, 100), new Point(300, 0), areas)!, items);
    }
}
