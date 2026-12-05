using ManagedWebEngine.Css;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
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
    public void Flipped_card_is_hit_on_its_back_and_the_hidden_front_is_not()
    {
        var page = new LayoutHarness();
        var scene = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), Height = Px(100), Perspective = 600 });
        var card = page.Add(scene, "div", BlockStyle with
        {
            Height = Px(100),
            Position = Position.Relative,
            TransformStyle = TransformStyle.Preserve3D,
            Transform = [new RotateTransform(180, 0, 1, 0)],
        });
        var face = BlockStyle with
        {
            Position = Position.Absolute, Left = Px(0), Top = Px(0), Width = Px(100), Height = Px(100), BackfaceVisibility = BackfaceVisibility.Hidden,
        };
        var front = page.Add(card, "div", face);
        var back = page.Add(card, "div", face with { Transform = [new RotateTransform(180, 0, 1, 0)] });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        // The card turns about its centre (x 100): both faces, laid out at 0..100, are drawn mirrored at 100..200; the
        // front shows its back there and is hidden, so the back is hit.
        Assert.Equal(back, engine.HitTest(tree, new Point(150, 50)));
        Assert.NotEqual(front, engine.HitTest(tree, new Point(150, 50)));
        Assert.NotEqual(back, engine.HitTest(tree, new Point(50, 50)));
    }

    [Fact]
    public void Hidden_back_face_outside_a_3D_context_is_neither_painted_nor_hit()
    {
        var page = new LayoutHarness();
        var scene = page.Add(page.Body, "div", BlockStyle with { Width = Px(200), Height = Px(100), Perspective = 600 });
        var face = BlockStyle with { Width = Px(100), Height = Px(50), BackfaceVisibility = BackfaceVisibility.Hidden };
        var turned = page.Add(scene, "div", face with { BackgroundColor = new Color(255, 0, 0, 255), Transform = [new RotateTransform(180, 0, 1, 0)] });
        var shown = page.Add(scene, "div", face with { BackgroundColor = new Color(0, 0, 255, 255), Transform = [new RotateTransform(30, 0, 1, 0)] });
        var engine = new LayoutEngine(page.Services());
        var tree = engine.Layout(page.Document, new LayoutEnvironment(new Size(800, 600), 1));

        var list = new PaintPhase().BuildDisplayList(tree, new Rect(0, 0, 800, 600));

        Assert.DoesNotContain(list.Items.OfType<FillRect>(), fill => fill.Color == new Color(255, 0, 0, 255));
        Assert.Contains(list.Items.OfType<FillRect>(), fill => fill.Color == new Color(0, 0, 255, 255));
        Assert.NotEqual(turned, engine.HitTest(tree, new Point(50, 25)));
        Assert.Equal(shown, engine.HitTest(tree, new Point(50, 75)));
    }

    [Fact]
    public void Paint_draws_a_rotated_child_of_a_perspective_parent_through_a_3D_item_and_translateZ_0_as_2D()
    {
        var page = new LayoutHarness();
        var row = page.Add(page.Body, "div", BlockStyle with { Width = Px(300), Perspective = 500 });
        page.Add(row, "div", BlockStyle with { Width = Px(100), Height = Px(50), Transform = [new RotateTransform(45, 0, 1, 0)] });
        page.Add(page.Body, "div", BlockStyle with
        {
            Width = Px(100), Height = Px(50), Transform = [new TranslateTransform(new(20, false), default, 0), new TranslateTransform(default, default, 0)],
        });

        var list = new PaintPhase().BuildDisplayList(page.Layout(), new Rect(0, 0, 800, 600));

        var tilted = Assert.Single(list.Items.OfType<PushTransform3D>());
        Assert.False(tilted.Matrix.Is2D);
        Assert.Contains(list.Items.OfType<PushTransform>(), push => push.Matrix == Matrix2D.Translation(20, 0));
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
