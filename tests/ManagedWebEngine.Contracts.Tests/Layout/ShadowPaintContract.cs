using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>
/// The shadow part of the <see cref="IPaintPhase"/> contract: box shadows around the background (CSS Backgrounds 3, §7.1),
/// text shadows below the text (CSS Text Decoration 3, §4), the first shadow on top.
/// </summary>
public abstract class ShadowPaintContract
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Gray = new(128, 128, 128, 255);

    protected abstract IPaintPhase CreatePaintPhase();

    [Fact]
    public void Outer_shadows_below_the_background_inset_shadows_between_background_and_border()
    {
        var radius = new CornerRadius(new LengthPercentage(10, false), new LengthPercentage(10, false));
        var style = ComputedStyle.Initial with
        {
            BackgroundColor = Red,
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid,
            BorderBottomStyle = BorderStyle.Solid, BorderLeftStyle = BorderStyle.Solid,
            BorderTopColor = Blue, BorderRightColor = Blue, BorderBottomColor = Blue, BorderLeftColor = Blue,
            BorderTopLeftRadius = radius, BorderTopRightRadius = radius, BorderBottomRightRadius = radius, BorderBottomLeftRadius = radius,
            BoxShadow =
            [
                new Shadow(1, 2, 3, 4, Green, false),
                new Shadow(5, 6, 0, 0, Gray, true),
                new Shadow(-1, -1, 0, 0, Blue, false),
            ],
        };
        var root = Box(new Size(100, 50), style, new Edges(2, 2, 2, 2));

        var items = Build(root);

        var outer = new Size(10, 10);
        var inner = new Size(8, 8);
        var outerRadii = new CornerRadii(outer, outer, outer, outer);
        var side = new BorderSide(Blue, BorderLineStyle.Solid);
        Assert.Equal<DisplayItem>(
        [
            new DrawBoxShadow(new Rect(0, 0, 100, 50), outerRadii, new Point(-1, -1), 0, 0, Blue, false),
            new DrawBoxShadow(new Rect(0, 0, 100, 50), outerRadii, new Point(1, 2), 3, 4, Green, false),
            new FillRoundedRect(new Rect(0, 0, 100, 50), outerRadii, Red),
            new DrawBoxShadow(new Rect(2, 2, 96, 46), new CornerRadii(inner, inner, inner, inner), new Point(5, 6), 0, 0, Gray, true),
            new DrawBorder(new Rect(0, 0, 100, 50), new Edges(2, 2, 2, 2), side, side, side, side, outerRadii),
        ], items);
    }

    [Fact]
    public void Transparent_shadows_and_hidden_boxes_paint_nothing()
    {
        var transparent = ComputedStyle.Initial with { BoxShadow = [new Shadow(1, 1, 0, 0, default, false)] };
        var hidden = ComputedStyle.Initial with { Visibility = Visibility.Hidden, BoxShadow = [new Shadow(1, 1, 0, 0, Red, false)] };

        Assert.Empty(Build(Box(new Size(10, 10), transparent)));
        Assert.Empty(Build(Box(new Size(10, 10), hidden)));
    }

    [Fact]
    public void Text_shadows_paint_below_the_glyphs_last_shadow_first()
    {
        var style = ComputedStyle.Initial with
        {
            Color = Green,
            TextShadow = [new Shadow(1, 1, 2, 0, Red, false), new Shadow(3, 4, 0, 0, Blue, false)],
        };
        var run = new GlyphRun(new FontFaceId(1), 16, 0, 2, [(ushort)'a', (ushort)'b'], [8f, 8f], new Point[2], [0, 1], 16);
        var text = new TextFragment(default, new Size(16, 20), null, style, run, 16);
        var block = Box(new Size(100, 20), ComputedStyle.Initial, children: [new LineFragment(default, new Size(100, 20), [text], 16)]);

        var items = Build(block);

        Assert.Equal(3, items.Count);
        var below = Assert.IsType<DrawTextShadow>(items[0]);
        var above = Assert.IsType<DrawTextShadow>(items[1]);
        var glyphs = Assert.IsType<DrawGlyphs>(items[2]);
        Assert.Equal((new Point(3, 20), Blue, 0f), (below.Origin, below.Color, below.Blur));
        Assert.Equal((new Point(1, 17), Red, 2f), (above.Origin, above.Color, above.Blur));
        Assert.Equal(glyphs.GlyphIds, above.GlyphIds);
        Assert.Equal(glyphs.Positions, above.Positions);
        Assert.Equal((glyphs.Font, glyphs.SizePx), (above.Font, above.SizePx));
    }

    [Fact]
    public void Text_shadows_cover_the_decoration_lines_below_all_of_them()
    {
        var style = ComputedStyle.Initial with
        {
            TextDecorationLine = TextDecorationLine.Underline | TextDecorationLine.LineThrough,
            TextDecorationColor = Green,
            TextDecorationStyle = TextDecorationStyle.Dashed,
            TextShadow = [new Shadow(2, 3, 1, 0, Gray, false)],
        };
        var run = new GlyphRun(new FontFaceId(1), 16, 0, 2, [(ushort)'a', (ushort)'b'], [8f, 8f], new Point[2], [0, 1], 16);
        var text = new TextFragment(default, new Size(16, 20), null, style, run, 16);
        var block = Box(new Size(100, 20), ComputedStyle.Initial, children: [new LineFragment(default, new Size(100, 20), [text], 16)]);

        var items = Build(block);

        Assert.Equal(6, items.Count);
        var underlineShadow = Assert.IsType<DrawLineShadow>(items[0]);
        Assert.IsType<DrawTextShadow>(items[1]);
        var lineThroughShadow = Assert.IsType<DrawLineShadow>(items[2]);
        var underline = Assert.IsType<DrawLine>(items[3]);
        Assert.IsType<DrawGlyphs>(items[4]);
        var lineThrough = Assert.IsType<DrawLine>(items[5]);
        Assert.Equal(new DrawLineShadow(new Point(underline.From.X + 2, underline.From.Y + 3), new Point(underline.To.X + 2, underline.To.Y + 3),
            underline.Thickness, Gray, LineStyle.Dashed, 1), underlineShadow);
        Assert.Equal(new DrawLineShadow(new Point(lineThrough.From.X + 2, lineThrough.From.Y + 3), new Point(lineThrough.To.X + 2, lineThrough.To.Y + 3),
            lineThrough.Thickness, Gray, LineStyle.Dashed, 1), lineThroughShadow);
    }

    private List<DisplayItem> Build(BoxFragment root) =>
        [.. CreatePaintPhase().BuildDisplayList(new FragmentTree(root, root.Size), new Rect(0, 0, 200, 100)).Items];

    private static BoxFragment Box(Size size, ComputedStyle style, Edges border = default, IReadOnlyList<Fragment>? children = null) =>
        new(default, size, new BlockContainerBox(null, style, false, false, null), style, border, default, children ?? [], false, null);
}

public sealed class LayoutShadowPaintContract : ShadowPaintContract
{
    protected override IPaintPhase CreatePaintPhase() => new ManagedWebEngine.Layout.Paint.PaintPhase();
}
