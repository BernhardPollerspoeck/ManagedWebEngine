using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>Transforms leave layout alone; hit testing and the scrollable size follow the transformed box.</summary>
public sealed class TransformTests
{
    [Fact]
    public void Transform_does_not_change_layout()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), Height = Px(20), Transform = [new RotateTransform(90)] });

        var placed = page.Layout().BoxOf(box);

        Assert.Equal((0f, 0f, 200f, 20f), (placed.X, placed.Y, placed.Width, placed.Height));
    }

    [Fact]
    public void Click_lands_on_the_rotated_link()
    {
        var page = new LayoutHarness();
        var spacer = page.Add(page.Body, "div", BlockStyle with { Height = Px(100) });
        var link = page.Add(page.Body, "a", BlockStyle with { Width = Px(200), Height = Px(20), Transform = [new RotateTransform(90)] });
        link.SetAttribute("href", "https://example.test/next");
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        // Border box 0..200 by 100..120, rotated by 90deg around (100, 110): now 90..110 by 10..210.
        Assert.Equal(link, engine.HitTest(tree, new Point(100, 30)));
        Assert.Equal(link, engine.HitTest(tree, new Point(105, 200)));
        Assert.Equal(spacer, engine.HitTest(tree, new Point(20, 50)));
        Assert.NotEqual(link, engine.HitTest(tree, new Point(20, 110)));
        Assert.NotEqual(link, engine.HitTest(tree, new Point(180, 110)));
    }

    [Fact]
    public void Centered_overlay_with_negative_percent_translate_is_hit_where_it_is_painted()
    {
        var page = new LayoutHarness();
        var overlay = page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100),
            Height = Px(50),
            MarginLeft = Px(400),
            Transform = [new TranslateTransform(new LengthPercentage(-50, true), new LengthPercentage(-50, true))],
        });
        page.Add(page.Body, "div", BlockStyle with { Height = Px(100) });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        // Laid out at 400..500 by 0..50, painted at 350..450 by -25..25.
        Assert.Equal(overlay, engine.HitTest(tree, new Point(360, 10)));
        Assert.NotEqual(overlay, engine.HitTest(tree, new Point(480, 10)));
    }

    [Fact]
    public void Non_invertible_transform_is_not_hit()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with { Height = Px(50), Transform = [new ScaleTransform(0, 1)] });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        Assert.NotEqual(box, engine.HitTest(tree, new Point(400, 25)));
    }

    [Fact]
    public void Scrollable_size_uses_the_transformed_bounds_of_box_and_descendants()
    {
        var page = new LayoutHarness();
        var box = page.Add(page.Body, "div", BlockStyle with { Width = Px(100), Height = Px(100), Transform = [new TranslateTransform(new(900, false), new(0, false))] });
        page.Add(box, "div", BlockStyle with { Width = Px(50), Height = Px(700) });

        var tree = page.Layout();

        Assert.Equal(new Size(1000, 700), tree.DocumentSize);
    }
}
