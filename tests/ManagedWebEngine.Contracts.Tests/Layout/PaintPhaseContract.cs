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
    public void Column_rules_are_painted_after_the_border_and_before_the_descendants()
    {
        var style = Block(Red) with { ColumnRuleStyle = BorderStyle.Dashed, ColumnRuleColor = Blue, ColumnRuleWidth = 2 };
        var child = Box(new Point(10, 10), new Size(20, 20), Block(Green));
        var root = Box(default, new Size(100, 50), style, [child]);
        root = new BoxFragment(root.Offset, root.Size, root.Box, root.Style, root.Border, root.Padding, root.Children, false, null)
        {
            ColumnRules = [new Rect(49, 0, 2, 50)],
        };

        var items = Build(root);

        var side = new BorderSide(Blue, BorderLineStyle.Dashed);
        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new DrawBorder(new Rect(49, 0, 2, 50), new Edges(0, 0, 0, 2), side, side, side, side, default),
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
    public void A_frame_paints_its_nested_document_scrolled_moved_to_its_content_box_and_clipped_to_it()
    {
        var nested = Box(default, new Size(60, 100), Block(Green));
        var frame = new FrameFragment(new Point(10, 10), new Size(60, 40), null, ComputedStyle.Initial,
            new FrameContent(new FragmentTree(nested, new Size(60, 100)), new Point(0, 20)));
        var root = Box(default, new Size(100, 50), Block(Red), [frame]);

        var items = Build(root);

        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new PushClip(new Rect(10, 10, 60, 40), default),
            new PushTransform(new Matrix2D(1, 0, 0, 1, 10, 10)),
            new FillRect(new Rect(0, -20, 60, 100), Green),
            new PopTransform(),
            new PopClip(),
        ], items);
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
    public void Relative_offset_is_already_in_the_fragment_offset_and_not_applied_again()
    {
        var inner = Box(new Point(5, 5), new Size(10, 10), Block(Blue));
        var style = Block(Red) with
        {
            Position = Position.Relative,
            Left = new LengthPercentageAuto(10, LengthKind.Percentage),
            Bottom = new LengthPercentageAuto(4, LengthKind.Length),
        };
        // Layout has placed the box at its offset position (left 10% of 100, bottom 4).
        var moved = Box(new Point(10, -4), new Size(20, 20), style, [inner]);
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
            BackgroundLayers =
            [
                BackgroundLayer.Initial with
                {
                    Image = new UrlImage(TestUrl),
                    Repeat = BackgroundRepeat.NoRepeat,
                    PositionX = new LengthPercentage(50, true),
                    PositionY = new LengthPercentage(10, false),
                },
            ],
        };
        var root = Box(default, new Size(100, 50), style, border: new Edges(1, 1, 1, 1),
            background: [new BackgroundImage(new ImageId(3), new Size(20, 10))]);

        var items = Build(root);

        Assert.Equal<DisplayItem>([new DrawImageTiled(new ImageId(3), new Rect(0, 0, 100, 50), new Rect(40, 11, 20, 10), TileRepeat.None)], items);
    }

    [Fact]
    public void Layers_paint_bottom_to_top_each_in_its_clip_box()
    {
        var gradient = new Gradient(GradientKind.Linear, false, [new GradientStop(Red, null), new GradientStop(Blue, null)]) { Angle = 90 };
        var style = ComputedStyle.Initial with
        {
            BackgroundColor = Green,
            BackgroundLayers =
            [
                BackgroundLayer.Initial with { Image = gradient, Clip = BackgroundBox.ContentBox, Origin = BackgroundBox.ContentBox },
                BackgroundLayer.Initial with { Image = new UrlImage(TestUrl), Clip = BackgroundBox.PaddingBox, Repeat = BackgroundRepeat.NoRepeat },
            ],
        };
        var border = new Edges(2, 2, 2, 2);
        var padding = new Edges(3, 3, 3, 3);
        var box = new BlockContainerBox(null, style, false, false);
        var root = new BoxFragment(default, new Size(100, 50), box, style, border, padding, [], false,
            [null, new BackgroundImage(new ImageId(3), new Size(20, 10))]);

        var items = Build(root);

        // The colour is clipped like the bottom layer (the image, padding box); the top layer (the gradient) comes last.
        Assert.Equal(3, items.Count);
        Assert.Equal(new FillRect(new Rect(2, 2, 96, 46), Green), items[0]);
        Assert.Equal(new DrawImageTiled(new ImageId(3), new Rect(2, 2, 96, 46), new Rect(2, 2, 20, 10), TileRepeat.None), items[1]);
        var draw = Assert.IsType<DrawGradient>(items[2]);
        Assert.Equal((new Rect(5, 5, 90, 40), new Rect(5, 5, 90, 40), TileRepeat.Both), (draw.Area, draw.Tile, draw.Repeat));
        Assert.Equal(GradientPaintKind.Linear, draw.Gradient.Kind);
        Assert.Equal(0, draw.Gradient.Start.X, 3);
        Assert.Equal(20, draw.Gradient.Start.Y, 3);
        Assert.Equal(90, draw.Gradient.End.X, 3);
        Assert.Equal(20, draw.Gradient.End.Y, 3);
        Assert.Equal([new GradientColorStop(0, Red), new GradientColorStop(1, Blue)], draw.Gradient.Stops);
    }

    [Fact]
    public void Corner_direction_is_resolved_against_the_box()
    {
        var gradient = new Gradient(GradientKind.Linear, false, [new GradientStop(Red, null), new GradientStop(Blue, null)]) { Corner = GradientCorner.TopRight };
        var style = ComputedStyle.Initial with { BackgroundLayers = [BackgroundLayer.Initial with { Image = gradient }] };

        var draw = Assert.IsType<DrawGradient>(Assert.Single(Build(Box(default, new Size(200, 100), style))));

        // The 50% line runs from the top-left to the bottom-right corner: the line is perpendicular to that diagonal.
        var (start, end) = (draw.Gradient.Start, draw.Gradient.End);
        var direction = new Point(end.X - start.X, end.Y - start.Y);
        Assert.Equal(0, direction.X * 200 + direction.Y * 100, 2);
        Assert.True(direction.X > 0 && direction.Y < 0);
        Assert.Equal(100, (start.X + end.X) / 2, 3);
        Assert.Equal(50, (start.Y + end.Y) / 2, 3);
    }

    [Fact]
    public void Plain_conic_gradient_spans_the_whole_turn_from_its_angle()
    {
        var gradient = new Gradient(GradientKind.Conic, false,
        [
            new GradientStop(Red, new LengthPercentage(30, true)), new GradientStop(Green, new LengthPercentage(30, true)),
            new GradientStop(Green, new LengthPercentage(60, true)), new GradientStop(Blue, new LengthPercentage(60, true)),
        ]) { Angle = 45 };
        var style = ComputedStyle.Initial with { BackgroundLayers = [BackgroundLayer.Initial with { Image = gradient }] };

        var paint = Assert.IsType<DrawGradient>(Assert.Single(Build(Box(default, new Size(100, 100), style)))).Gradient;

        // Before the first stop the first colour holds: the stops keep their place in the turn instead of starting it.
        Assert.Equal((45f, 405f), (paint.From, paint.To));
        Assert.Equal(
            [new GradientColorStop(0.3f, Red), new GradientColorStop(0.3f, Green), new GradientColorStop(0.6f, Green), new GradientColorStop(0.6f, Blue)],
            paint.Stops.Select(stop => stop with { Offset = MathF.Round(stop.Offset, 4) }));
    }

    [Fact]
    public void Fixed_layers_are_positioned_in_the_viewport()
    {
        var gradient = new Gradient(GradientKind.Linear, false, [new GradientStop(Red, null), new GradientStop(Blue, null)]);
        var style = ComputedStyle.Initial with
        {
            BackgroundLayers = [BackgroundLayer.Initial with { Image = gradient, Attachment = BackgroundAttachment.Fixed }],
        };

        var draw = Assert.IsType<DrawGradient>(Assert.Single(Build(Box(new Point(10, 300), new Size(100, 50), style))));

        Assert.Equal(new Rect(10, 300, 100, 50), draw.Area);
        Assert.Equal(new Rect(0, 0, Viewport.Width, Viewport.Height), draw.Tile);
    }

    [Fact]
    public void Background_clip_text_clips_to_the_glyphs_of_the_box()
    {
        var gradient = new Gradient(GradientKind.Linear, false, [new GradientStop(Red, null), new GradientStop(Blue, null)]);
        var style = ComputedStyle.Initial with
        {
            BackgroundLayers = [BackgroundLayer.Initial with { Image = gradient, Clip = BackgroundBox.Text }],
        };
        var root = Box(default, new Size(100, 20), style, [Text(new Point(4, 0), "ab", ComputedStyle.Initial)]);

        var items = Build(root);

        var clip = Assert.IsType<PushGlyphClip>(items[0]);
        Assert.Equal(new Point(4, 16), Assert.Single(clip.Runs).Origin);
        Assert.IsType<DrawGradient>(items[1]);
        Assert.IsType<PopClip>(items[2]);
    }

    [Fact]
    public void Background_image_with_only_a_ratio_is_contained_in_the_padding_box()
    {
        // An SVG with only a viewBox: no natural size, ratio 2:1; background-size auto sizes it as contain (98x48 area).
        var style = ComputedStyle.Initial with
        {
            BackgroundLayers = [BackgroundLayer.Initial with { Image = new UrlImage(TestUrl), Repeat = BackgroundRepeat.NoRepeat }],
        };
        var root = Box(default, new Size(100, 50), style, border: new Edges(1, 1, 1, 1),
            background: [new BackgroundImage(new ImageId(3), default, 2)]);

        var items = Build(root);

        Assert.Equal<DisplayItem>([new DrawImageTiled(new ImageId(3), new Rect(0, 0, 100, 50), new Rect(1, 1, 96, 48), TileRepeat.None)], items);
    }

    [Fact]
    public void Background_image_without_size_and_ratio_fills_the_padding_box()
    {
        var style = ComputedStyle.Initial with
        {
            BackgroundLayers = [BackgroundLayer.Initial with { Image = new UrlImage(TestUrl), Repeat = BackgroundRepeat.NoRepeat }],
        };
        var root = Box(default, new Size(100, 50), style, border: new Edges(1, 1, 1, 1),
            background: [new BackgroundImage(new ImageId(3), default)]);

        var items = Build(root);

        Assert.Equal<DisplayItem>([new DrawImageTiled(new ImageId(3), new Rect(0, 0, 100, 50), new Rect(1, 1, 98, 48), TileRepeat.None)], items);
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
    public void Transformed_box_is_wrapped_in_its_transform_around_the_origin()
    {
        var style = Block(Green) with { Transform = [new ScaleTransform(2, 2)] };
        var child = Box(new Point(10, 20), new Size(40, 20), style);
        var root = Box(default, new Size(100, 50), Block(Red), [child]);

        var items = Build(root);

        // transform-origin 50% 50% of the border box (10, 20, 40, 20): the point (30, 30) stays where it is.
        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new PushTransform(new Matrix2D(2, 0, 0, 2, -30, -30)),
            new FillRect(new Rect(10, 20, 40, 20), Green),
            new PopTransform(),
        ], items);
    }

    [Fact]
    public void A_stacking_context_of_a_layer_element_paints_into_its_layer_with_its_transform_and_opacity_as_properties()
    {
        var element = new Document(Primitives.Url.TryParse("https://example.test/", null, out var url) ? url! : throw new InvalidOperationException())
            .CreateElement("div");
        var style = Block(Green) with { Transform = [new ScaleTransform(2, 2)], Opacity = 0.5f };
        var child = Box(new Point(10, 20), new Size(40, 20), style, node: element);
        var root = Box(default, new Size(100, 50), Block(Red), [child]);
        var tree = new FragmentTree(root, root.Size);

        var list = CreatePaintPhase().BuildDisplayList(tree, Viewport, null, null, new Dictionary<Node, LayerId> { [element] = new(4) });

        Assert.Equal<DisplayItem>([new FillRect(new Rect(0, 0, 100, 50), Red), new DrawLayer(new LayerId(4))], list.Items);
        var layer = Assert.Single(list.Layers);
        Assert.Equal(new LayerId(4), layer.Id);
        Assert.Equal<DisplayItem>([new FillRect(new Rect(10, 20, 40, 20), Green)], layer.Items);
        Assert.Equal(new Matrix2D(2, 0, 0, 2, -30, -30), layer.Transform);
        Assert.Equal(0.5f, layer.Opacity);
        Assert.Equal(new Rect(10, 20, 40, 20), layer.Bounds);
        Assert.Null(layer.Clip);

        // Drawn in its place with its properties, the layer gives the items of a paint without layers.
        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 50), Red),
            new PushTransform(layer.Transform!.Value), new PushOpacity(layer.Opacity), .. layer.Items, new PopOpacity(), new PopTransform(),
        ], CreatePaintPhase().BuildDisplayList(tree, Viewport).Items);

        // New transform and opacity values update the layer without a new paint; ending the opacity group needs one.
        var updated = CreatePaintPhase().UpdateLayers(list, new Dictionary<LayerId, ComputedStyle>
        {
            [new LayerId(4)] = style with { Transform = [new TranslateTransform(new(5, false), new(0, false))], Opacity = 0.25f },
        });
        Assert.NotNull(updated);
        Assert.Same(list.Items, updated.Items);
        Assert.Equal(Matrix2D.Translation(5, 0), Assert.Single(updated.Layers).Transform);
        Assert.Equal(0.25f, updated.Layers[0].Opacity);
        Assert.Null(CreatePaintPhase().UpdateLayers(list, new Dictionary<LayerId, ComputedStyle> { [new LayerId(4)] = style with { Opacity = 1 } }));
        Assert.Null(CreatePaintPhase().UpdateLayers(list, new Dictionary<LayerId, ComputedStyle> { [new LayerId(5)] = style }));
    }

    [Fact]
    public void Transformed_box_paints_after_its_non_positioned_siblings()
    {
        var transformed = Box(new Point(0, 0), new Size(50, 50), Block(Green) with { Transform = [new TranslateTransform(new(10, false), new(50, true))] });
        var later = Box(new Point(0, 50), new Size(50, 50), Block(Blue));
        var root = Box(default, new Size(100, 100), Block(Red), [transformed, later]);

        var items = Build(root);

        // translate(10px, 50%): the percentage is of the box's own height.
        Assert.Equal<DisplayItem>(
        [
            new FillRect(new Rect(0, 0, 100, 100), Red),
            new FillRect(new Rect(0, 50, 50, 50), Blue),
            new PushTransform(Matrix2D.Translation(10, 25)),
            new FillRect(new Rect(0, 0, 50, 50), Green),
            new PopTransform(),
        ], items);
    }

    private static Url TestUrl => Url.TryParse("https://example.test/bg.png", null, out var url) ? url! : throw new InvalidOperationException();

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
    public void Find_highlights_are_painted_under_the_glyphs_of_their_characters_the_active_one_in_its_own_colour()
    {
        var (root, node) = SelectableText(ComputedStyle.Initial with { Color = Green });
        var first = TextRange.Between(new TextPosition(node, 0), new TextPosition(node, 1));
        var second = TextRange.Between(new TextPosition(node, 2), new TextPosition(node, 4));
        var highlights = new Dictionary<Node, IReadOnlyList<TextHighlight>>
        {
            [node] = [new TextHighlight(first, Active: false), new TextHighlight(second, Active: true)],
        };

        var items = CreatePaintPhase().BuildDisplayList(new FragmentTree(root, root.Size), Viewport, null, null, null, highlights).Items;

        var inactive = Assert.IsType<FillRect>(items[0]);
        var active = Assert.IsType<FillRect>(items[1]);
        Assert.Equal(new Rect(0, 0, 8, 20), inactive.Rect);
        Assert.Equal(new Rect(16, 0, 16, 20), active.Rect);
        Assert.NotEqual(inactive.Color, active.Color);
        // The text keeps its colour.
        var glyphs = Assert.IsType<DrawGlyphs>(Assert.Single(items.Skip(2)));
        Assert.Equal(Green, glyphs.Color);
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

    [Fact]
    public void Content_of_a_scroll_container_moves_by_its_scroll_offset_inside_its_clip()
    {
        Url.TryParse("https://example.test/", null, out var url);
        var element = new Document(url!).CreateElement("div");
        var style = Block(Red) with { OverflowX = Overflow.Hidden, OverflowY = Overflow.Hidden };
        var child = Box(default, new Size(100, 200), Block(Green));
        var scroller = new BoxFragment(default, new Size(100, 50), new BlockContainerBox(element, style, false, false, null), style,
            default, default, [child], true, null)
        {
            IsScrollContainer = true,
            ScrollableOverflow = new Rect(0, 0, 100, 200),
        };
        var tree = new FragmentTree(scroller, scroller.Size);

        var still = CreatePaintPhase().BuildDisplayList(tree, Viewport, null, null).Items;
        var scrolled = CreatePaintPhase().BuildDisplayList(tree, Viewport, null,
            new Dictionary<Node, Point> { [element] = new Point(0, 30) }).Items;

        Assert.Contains(new FillRect(new Rect(0, 0, 100, 200), Green), still);
        Assert.Contains(new FillRect(new Rect(0, -30, 100, 200), Green), scrolled);
        // The moved content stays inside the container's clip.
        var clip = scrolled.ToList().FindIndex(i => i is PushClip);
        var fill = scrolled.ToList().IndexOf(new FillRect(new Rect(0, -30, 100, 200), Green));
        Assert.InRange(clip, 0, fill - 1);
        Assert.Contains(scrolled.Skip(fill), i => i is PopClip);
    }

    [Fact]
    public void A_media_notice_is_drawn_as_a_dark_panel_with_its_lines_and_replaces_the_time_and_timeline_of_an_audio_element()
    {
        var content = new MediaContent(null, null) { Notice = new MediaNotice("Media not available") };
        var line = Text(default, "Media", ComputedStyle.Initial).Glyphs;
        var label = new ShapedText([line], line.Width);
        var video = new MediaFragment(default, new Size(320, 180), null, ComputedStyle.Initial, content, new Rect(0, 0, 320, 180))
        {
            IsVideo = true,
            HasControls = true,
            TimeLabel = label,
            NoticeLines = [label],
        };
        var audio = new MediaFragment(default, new Size(300, 54), null, ComputedStyle.Initial, content, new Rect(0, 0, 300, 54))
        {
            HasControls = true,
            TimeLabel = label,
            NoticeLines = [label],
        };
        var bare = new MediaFragment(default, new Size(300, 54), null, ComputedStyle.Initial, content with { Notice = null },
            new Rect(0, 0, 300, 54)) { HasControls = true, TimeLabel = label };

        var videoItems = Build(Box(default, new Size(320, 180), ComputedStyle.Initial, [video]));
        var audioItems = Build(Box(default, new Size(300, 54), ComputedStyle.Initial, [audio]));
        var bareItems = Build(Box(default, new Size(300, 54), ComputedStyle.Initial, [bare]));

        // The video's panel above the controls bar, the line drawn inside it after the controls.
        var panel = MediaControlsLayout.Notice(new Size(320, 180), video: true, lines: 1);
        var fill = videoItems.FindIndex(i => i is FillRoundedRect r && r.Rect == panel && r.Color.A > 128 && r.Color.R == 0);
        Assert.True(fill >= 0, "No notice panel.");
        Assert.Contains(videoItems.Skip(fill), i => i is DrawGlyphs g && g.Origin.Y > panel.Y && g.Origin.Y < panel.Y + panel.Height);

        // The audio element: its panel in place of the time and the timeline, which are not drawn (no time label glyphs,
        // no timeline track), while the controls without a notice draw both.
        var audioPanel = MediaControlsLayout.Notice(new Size(300, 54), video: false, lines: 1);
        Assert.Contains(audioItems, i => i is FillRoundedRect r && r.Rect == audioPanel);
        Assert.Single(audioItems, i => i is DrawGlyphs);
        Assert.Single(bareItems, i => i is DrawGlyphs);
        Assert.True(audioItems.Count(i => i is FillRect) < bareItems.Count(i => i is FillRect));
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
        Edges border = default, bool clips = false, IReadOnlyList<BackgroundImage?>? background = null, Node? node = null) =>
        new(offset, size, new BlockContainerBox(node, style, false, false, background), style, border, default, children ?? [], clips, background);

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
