using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>clip-path clips hit testing and is painted as a path clip around the box's stacking context (inside its opacity, around its filter); masks too.</summary>
public sealed class ClipPathTests
{
    private static readonly LengthPercentage Half = new(50, true);

    [Fact]
    public void Circle_clips_hit_testing_to_its_outline()
    {
        var page = new LayoutHarness();
        var below = page.Add(page.Body, "div", BlockStyle with { Width = Px(100), Height = Px(100) });
        var avatar = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100),
            Height = Px(100),
            MarginTop = Px(-100),
            ClipPath = new ClipPath(new CircleShape(new ShapeRadius(ShapeRadiusKind.ClosestSide, default), Half, Half), ShapeBox.BorderBox),
        });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        Assert.Equal(avatar, engine.HitTest(tree, new Point(50, 50)));
        // The corner is outside the circle: the box below is hit.
        Assert.Equal(below, engine.HitTest(tree, new Point(5, 5)));
    }

    [Fact]
    public void Polygon_with_even_odd_and_path_shapes_follow_their_fill_rule()
    {
        var zero = new LengthPercentage(0, false);
        var full = new LengthPercentage(100, true);
        var quarter = new LengthPercentage(25, true);
        var threeQuarters = new LengthPercentage(75, true);
        var page = new LayoutHarness();
        // An outer and an inner square in one polygon: with evenodd the middle is a hole.
        var ring = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100),
            Height = Px(100),
            ClipPath = new ClipPath(new PolygonShape(ShapeFillRule.EvenOdd,
            [
                new(zero, zero), new(full, zero), new(full, full), new(zero, full), new(zero, zero),
                new(quarter, quarter), new(threeQuarters, quarter), new(threeQuarters, threeQuarters), new(quarter, threeQuarters), new(quarter, quarter),
            ]), ShapeBox.BorderBox),
        });
        var triangle = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100),
            Height = Px(100),
            ClipPath = new ClipPath(new PathShape(ShapeFillRule.NonZero, "M0,0 h100 L50 100 z"), ShapeBox.BorderBox),
        });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        Assert.Equal(ring, engine.HitTest(tree, new Point(10, 10)));
        Assert.NotEqual(ring, engine.HitTest(tree, new Point(50, 50)));
        Assert.Equal(triangle, engine.HitTest(tree, new Point(50, 110)));
        Assert.NotEqual(triangle, engine.HitTest(tree, new Point(10, 190)));
    }

    [Fact]
    public void Clip_path_and_mask_wrap_the_painted_box()
    {
        var page = new LayoutHarness();
        page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100),
            Height = Px(50),
            BackgroundColor = new Color(255, 0, 0, 255),
            ClipPath = new ClipPath(new InsetShape(Px10(), Px10(), Px10(), Px10()), ShapeBox.BorderBox),
            MaskLayers = [MaskLayer.Initial with { Image = new Gradient(GradientKind.Linear, false, [new(new Color(0, 0, 0, 255), null), new(new Color(0, 0, 0, 0), null)]) }],
            Opacity = 0.5f,
            Filter = [new FilterFunction(FilterKind.Blur, 4)],
        });

        var items = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600)).Items;

        var clip = items.OfType<PushPathClip>().Single();
        Assert.Equal(new PathMoveTo(new Point(10, 10)), clip.Path.Commands[0]);
        var mask = items.OfType<PushMask>().Single();
        var gradient = Assert.IsType<DrawGradient>(mask.Layers[0].Image);
        Assert.Equal(new Rect(0, 0, 100, 50), gradient.Area);
        var clipAt = items.ToList().IndexOf(clip);
        var fill = items.ToList().FindIndex(item => item is FillRect { Color.R: 255 });
        Assert.True(clipAt < items.ToList().IndexOf(mask) && items.ToList().IndexOf(mask) < fill);
        Assert.True(fill < items.ToList().FindIndex(item => item is PopMask));

        // Filter first, then clip and mask, then opacity: the filter group is inside the clip and mask, the opacity outside.
        var order = items.Select(item => item.GetType().Name).Where(name => name is "PushOpacity" or "PushPathClip" or "PushMask" or "PushFilter"
            or "PopFilter" or "PopMask" or "PopClip" or "PopOpacity").ToList();
        Assert.Equal(["PushOpacity", "PushPathClip", "PushMask", "PushFilter", "PopFilter", "PopMask", "PopClip", "PopOpacity"], order);
    }

    [Fact]
    public void Svg_path_data_reads_relative_smooth_and_arc_commands()
    {
        var commands = ClipPaths.SvgPath("m10 10 l5 0 h5 v5 s 0 5 -5 5 a5 5 0 0 1 -5 -5 Z x", new Point(100, 0));

        Assert.Equal(
        [
            new PathMoveTo(new Point(110, 10)),
            new PathLineTo(new Point(115, 10)),
            new PathLineTo(new Point(120, 10)),
            new PathLineTo(new Point(120, 15)),
            new PathCubicTo(new Point(120, 15), new Point(120, 20), new Point(115, 20)),
            new PathArcTo(new Size(5, 5), 0, false, true, new Point(110, 15)),
            new PathClose(),
        ], commands);
    }

    private static LengthPercentage Px10() => new(10, false);
}
