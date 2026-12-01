using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>The contract of <see cref="IPaintPhase"/>: hand-built fragment trees in, display lists compared as values.</summary>
public abstract class PaintPhaseContract
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Rect Viewport = new(0, 0, 200, 100);

    protected abstract IPaintPhase CreatePaintPhase();

    [Fact]
    public void Background_then_border_then_descendants_in_tree_order()
    {
        var style = Block(Red) with
        {
            BorderTopStyle = BorderStyle.Solid, BorderRightStyle = BorderStyle.Solid,
            BorderBottomStyle = BorderStyle.Solid, BorderLeftStyle = BorderStyle.Solid,
            BorderTopColor = Blue, BorderRightColor = Blue, BorderBottomColor = Blue, BorderLeftColor = Blue,
        };
        var child = Box(new Point(10, 10), new Size(20, 20), Block(Green));
        var root = Box(default, new Size(100, 50), style, [child], border: new Edges(2, 2, 2, 2));

        var items = Build(root);

        var side = new BorderSide(Blue, BorderLineStyle.Solid);
        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new DrawBorder(new Rect(0, 0, 100, 50), new Edges(2, 2, 2, 2), side, side, side, side, default),
            new FillRect(new Rect(10, 10, 20, 20), Green),
        ], items);
    }

    [Fact]
    public void Viewport_origin_is_subtracted()
    {
        var root = Box(new Point(0, 0), new Size(100, 500), Block(Red));

        var list = CreatePaintPhase().BuildDisplayList(new FragmentTree(root, new Size(100, 500)), new Rect(0, 40, 200, 100));

        Assert.Equal(new Size(200, 100), list.ViewportCssPx);
        Assert.Equal<DisplayItem>([new FillRect(new Rect(0, -40, 100, 500), Red)], list.Items);
    }

    [Fact]
    public void Overflow_clip_wraps_descendants_in_the_padding_box()
    {
        var child = Box(new Point(0, 0), new Size(300, 300), Block(Green));
        var root = Box(default, new Size(100, 50), Block(Red), [child], border: new Edges(5, 5, 5, 5), clips: true);

        var items = Build(root);

        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new PushClip(new Rect(5, 5, 90, 40), default),
            new FillRect(new Rect(0, 0, 300, 300), Green),
            new PopClip(),
            new PushClip(new Rect(5, 5, 90, 40), default),
            new PopClip(),
        ], items);
    }

    [Fact]
    public void Opacity_groups_paint_after_the_in_flow_content_of_their_stacking_context()
    {
        var translucent = Box(new Point(0, 0), new Size(50, 50), Block(Red) with { Opacity = 0.5f });
        var opaque = Box(new Point(0, 50), new Size(50, 50), Block(Blue));
        var root = Box(default, new Size(100, 100), ComputedStyle.Initial, [translucent, opaque]);

        var items = Build(root);

        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 50, 50, 50), Blue),
            new PushOpacity(0.5f),
            new FillRect(new Rect(0, 0, 50, 50), Red),
            new PopOpacity(),
        ], items);
    }

    [Fact]
    public void Relative_offset_moves_the_box_and_its_descendants()
    {
        var inner = Box(new Point(5, 5), new Size(10, 10), Block(Blue));
        var style = Block(Red) with
        {
            Position = Position.Relative,
            Left = new LengthPercentageAuto(10, LengthKind.Percentage),
            Bottom = new LengthPercentageAuto(4, LengthKind.Length),
        };
        var moved = Box(new Point(0, 0), new Size(20, 20), style, [inner]);
        var root = Box(default, new Size(100, 100), ComputedStyle.Initial, [moved]);

        var items = Build(root);

        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(10, -4, 20, 20), Red),
            new FillRect(new Rect(15, 1, 10, 10), Blue),
        ], items);
    }

    [Fact]
    public void Clip_of_an_ancestor_wraps_a_box_painted_later()
    {
        var moved = Box(new Point(0, 0), new Size(20, 20), Block(Red) with { Position = Position.Relative });
        var clipper = Box(new Point(10, 10), new Size(50, 50), ComputedStyle.Initial, [moved], clips: true);
        var root = Box(default, new Size(100, 100), ComputedStyle.Initial, [clipper]);

        var items = Build(root);

        var clip = new PushClip(new Rect(10, 10, 50, 50), default);
        Assert.Equal<DisplayItem>([clip, new PopClip(), clip, new PopClip(), clip, new FillRect(new Rect(10, 10, 20, 20), Red), new PopClip()], items);
    }

    [Fact]
    public void Inline_content_paints_after_all_block_backgrounds()
    {
        var text = Text(new Point(0, 0), "ab", ComputedStyle.Initial with { Color = Green });
        var first = Box(new Point(0, 0), new Size(100, 20), ComputedStyle.Initial, [new LineFragment(new Point(0, 0), new Size(100, 20), [text], 16)]);
        var second = Box(new Point(0, 0), new Size(100, 40), Block(Blue));
        var root = Box(default, new Size(100, 60), ComputedStyle.Initial, [first, second]);

        var items = Build(root);

        Assert.IsType<FillRect>(items[0]);
        var glyphs = Assert.IsType<DrawGlyphs>(items[1]);
        Assert.Equal(2, items.Count);
        Assert.Equal(new Point(0, 16), glyphs.Origin);
        Assert.Equal(Green, glyphs.Color);
        Assert.Equal([new Point(0, 0), new Point(8, 0)], glyphs.Positions);
        Assert.Equal([(ushort)'a', (ushort)'b'], glyphs.GlyphIds);
    }

    [Fact]
    public void Decorations_of_an_inline_box_reach_its_text_underline_below_and_line_through_above()
    {
        var decorating = ComputedStyle.Initial with
        {
            TextDecorationLine = TextDecorationLine.Underline | TextDecorationLine.LineThrough,
            TextDecorationColor = Red,
            BackgroundColor = Blue,
        };
        var text = Text(new Point(0, 0), "ab", ComputedStyle.InheritFrom(decorating));
        var span = new BoxFragment(new Point(10, 0), new Size(16, 20), new InlineBox(null, decorating), decorating, default, default,
            [text], false, null);
        var block = Box(new Point(0, 0), new Size(100, 20), ComputedStyle.Initial, [new LineFragment(new Point(0, 0), new Size(100, 20), [span], 16)]);

        var items = Build(Box(default, new Size(100, 20), ComputedStyle.Initial, [block]));

        Assert.Equal(new FillRect(new Rect(10, 0, 16, 20), Blue), items[0]);
        var underline = Assert.IsType<DrawLine>(items[1]);
        Assert.IsType<DrawGlyphs>(items[2]);
        var lineThrough = Assert.IsType<DrawLine>(items[3]);
        Assert.Equal(4, items.Count);
        Assert.True(underline.From.Y > 16, "underline below the baseline");
        Assert.True(lineThrough.From.Y < 16, "line-through above the baseline");
        Assert.Equal((10f, 26f, Red, LineStyle.Solid), (underline.From.X, underline.To.X, underline.Color, underline.Style));
    }

    [Fact]
    public void Replaced_image_draws_into_its_content_rect()
    {
        var image = new ImageFragment(new Point(5, 5), new Size(40, 30), null, ComputedStyle.Initial, new ImageId(7), new Rect(2, 2, 36, 26));
        var block = Box(new Point(0, 0), new Size(100, 40), ComputedStyle.Initial, [new LineFragment(new Point(0, 0), new Size(100, 40), [image], 30)]);

        var items = Build(Box(default, new Size(100, 40), ComputedStyle.Initial, [block]));

        var draw = Assert.IsType<DrawImage>(Assert.Single(items));
        Assert.Equal((new ImageId(7), new Rect(7, 7, 36, 26)), (draw.Image, draw.Destination));
    }

    [Fact]
    public void Background_image_is_tiled_from_its_position_in_the_padding_box()
    {
        var style = ComputedStyle.Initial with
        {
            BackgroundRepeat = BackgroundRepeat.NoRepeat,
            BackgroundPositionX = new LengthPercentage(50, true),
            BackgroundPositionY = new LengthPercentage(10, false),
        };
        var root = Box(default, new Size(100, 50), style, border: new Edges(1, 1, 1, 1),
            background: new BackgroundImage(new ImageId(3), new Size(20, 10)));

        var items = Build(root);

        Assert.Equal<DisplayItem>([new DrawImageTiled(new ImageId(3), new Rect(0, 0, 100, 50), new Rect(40, 11, 20, 10), TileRepeat.None)], items);
    }

    [Fact]
    public void Border_radius_rounds_the_background()
    {
        var radius = new CornerRadius(new LengthPercentage(10, false), new LengthPercentage(10, false));
        var style = Block(Red) with
        {
            BorderTopLeftRadius = radius, BorderTopRightRadius = radius, BorderBottomRightRadius = radius, BorderBottomLeftRadius = radius,
        };

        var items = Build(Box(default, new Size(100, 50), style));

        var corner = new Size(10, 10);
        Assert.Equal<DisplayItem>([new FillRoundedRect(new Rect(0, 0, 100, 50), new CornerRadii(corner, corner, corner, corner), Red)], items);
    }

    [Fact]
    public void Selected_text_gets_a_background_under_its_glyphs_and_another_colour()
    {
        var (root, node) = SelectableText(ComputedStyle.Initial with { Color = Green });
        var selection = TextRange.Between(new TextPosition(node, 1), new TextPosition(node, 3));

        var items = CreatePaintPhase().BuildDisplayList(new FragmentTree(root, root.Size), Viewport, selection).Items;

        var background = Assert.IsType<FillRect>(items[0]);
        Assert.Equal(new Rect(8, 0, 16, 20), background.Rect);
        var glyphs = items.OfType<DrawGlyphs>().ToList();
        Assert.Equal(2, glyphs.Count);
        Assert.Equal([(ushort)'a', (ushort)'d'], glyphs[0].GlyphIds);
        Assert.Equal([new Point(0, 0), new Point(24, 0)], glyphs[0].Positions);
        Assert.Equal(Green, glyphs[0].Color);
        Assert.Equal([(ushort)'b', (ushort)'c'], glyphs[1].GlyphIds);
        Assert.NotEqual(Green, glyphs[1].Color);
        Assert.NotEqual(background.Color, glyphs[1].Color);
    }

    [Fact]
    public void Selected_text_with_user_select_none_is_painted_as_usual()
    {
        var (root, node) = SelectableText(ComputedStyle.Initial with { Color = Green, UserSelect = UserSelect.None });
        var selection = TextRange.Between(new TextPosition(node, 0), new TextPosition(node, 4));

        var items = CreatePaintPhase().BuildDisplayList(new FragmentTree(root, root.Size), Viewport, selection).Items;

        var glyphs = Assert.IsType<DrawGlyphs>(Assert.Single(items));
        Assert.Equal(Green, glyphs.Color);
    }

    // The text "abcd" of a DOM text node on one line.
    private static (BoxFragment Root, Node Node) SelectableText(ComputedStyle style)
    {
        Url.TryParse("https://example.test/", null, out var url);
        var node = new Document(url!).CreateTextNode("abcd");
        var plain = Text(default, "abcd", style);
        var text = new TextFragment(default, plain.Size, node, style, plain.Glyphs, plain.Baseline)
        {
            Text = "abcd",
            SourceOffsets = [0, 1, 2, 3, 4],
        };
        var block = Box(default, new Size(100, 20), ComputedStyle.Initial, [new LineFragment(default, new Size(100, 20), [text], 16)]);
        return (block, node);
    }

    private List<DisplayItem> Build(BoxFragment root) =>
        [.. CreatePaintPhase().BuildDisplayList(new FragmentTree(root, root.Size), Viewport).Items];

    private static ComputedStyle Block(Color background) => ComputedStyle.Initial with { BackgroundColor = background };

    private static BoxFragment Box(Point offset, Size size, ComputedStyle style, IReadOnlyList<Fragment>? children = null,
        Edges border = default, bool clips = false, BackgroundImage? background = null) =>
        new(offset, size, new BlockContainerBox(null, style, false, false, background), style, border, default, children ?? [], clips, background);

    /// <summary>One glyph per character, glyph id = code unit, 8 px advance, size 16.</summary>
    private static TextFragment Text(Point offset, string text, ComputedStyle style)
    {
        var glyphs = text.Select(c => (ushort)c).ToArray();
        var advances = text.Select(_ => 8f).ToArray();
        var run = new GlyphRun(new FontFaceId(1), 16, 0, text.Length, glyphs, advances, new Point[text.Length],
            Enumerable.Range(0, text.Length).ToArray(), text.Length * 8);
        return new TextFragment(offset, new Size(text.Length * 8, 20), null, style, run, 16);
    }
}

public sealed class LayoutPaintPhaseContract : PaintPhaseContract
{
    protected override IPaintPhase CreatePaintPhase() => new ManagedWebEngine.Layout.Paint.PaintPhase();
}
