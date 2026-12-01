using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// Builds the display list from the fragment tree in the painting order of CSS 2.2 Appendix E. Each stacking context paints:
/// <list type="number">
/// <item>its own background and border;</item>
/// <item>its child stacking contexts with a negative z-index, lowest first;</item>
/// <item>the backgrounds and borders of its block-level descendants, in tree order;</item>
/// <item>its floats, each painted atomically;</item>
/// <item>its inline content in tree order: inline box backgrounds and borders, text with its decorations, replaced images,
/// list markers, and atomic inlines (inline-blocks) painted atomically;</item>
/// <item>its positioned descendants with z-index auto and its child stacking contexts with z-index 0, in tree order;</item>
/// <item>its child stacking contexts with a positive z-index, lowest first.</item>
/// </list>
/// Ties go by tree order. <see cref="StackingContexts"/> decides what creates a stacking context and collects the layers.
/// An opacity below 1 groups the whole stacking context into one layer. Overflow clipping wraps a box's descendants in a clip
/// of its padding box, also for descendants painted later in a layer. Absolute positioning is not part of M1.
/// </summary>
public sealed class PaintPhase : IPaintPhase
{
    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        var builder = new Builder();
        var root = fragments.Root;
        var origin = new Point(root.Offset.X - viewportCssPx.X, root.Offset.Y - viewportCssPx.Y);
        builder.PaintStackingContext(root, origin, []);
        return new DisplayList(builder.Items, new Size(viewportCssPx.Width, viewportCssPx.Height));
    }

    /// <summary>A text decoration propagated from a decorating box to the text inside it.</summary>
    internal readonly record struct Decoration(TextDecorationLine Line, Color Color, LineStyle Style);

    /// <summary>A float painted in step 4, with the clips and decorations in effect where it sits in the tree.</summary>
    private sealed record Deferred(BoxFragment Box, Point Position, PushClip[] Clips, Decoration[] Decorations);

    private sealed class Builder
    {
        private List<PushClip> _clips = [];

        public List<DisplayItem> Items { get; } = [];

        /// <summary>Paints a stacking context and its layers; <paramref name="position"/> is its border box origin in viewport space.</summary>
        public void PaintStackingContext(BoxFragment box, Point position, Decoration[] decorations)
        {
            var opacity = Math.Clamp(box.Style.Opacity, 0, 1);
            if (opacity < 1)
            {
                Items.Add(new PushOpacity(opacity));
            }

            var inner = WithOwnDecoration(decorations, box.Style);
            var layers = StackingContexts.Collect(box, position, inner);
            PaintBoxDecorations(box, position);
            PaintEntries(layers.Negative);
            PaintFlow(box, position, inner);
            PaintEntries(layers.Zero);
            PaintEntries(layers.Positive);

            if (opacity < 1)
            {
                Items.Add(new PopOpacity());
            }
        }

        /// <summary>
        /// Paints a box atomically as if it created a stacking context (a positioned box with z-index auto, a float, an atomic
        /// inline); its positioned descendants and stacking contexts are painted by the enclosing stacking context.
        /// </summary>
        private void PaintPseudoStackingContext(BoxFragment box, Point position, Decoration[] decorations)
        {
            PaintBoxDecorations(box, position);
            PaintFlow(box, position, WithOwnDecoration(decorations, box.Style));
        }

        private void PaintEntries(IReadOnlyList<StackingEntry> entries)
        {
            foreach (var entry in entries)
            {
                Items.AddRange(entry.Clips);
                if (entry.IsStackingContext)
                {
                    PaintStackingContext(entry.Box, entry.Position, entry.Decorations);
                }
                else
                {
                    PaintPseudoStackingContext(entry.Box, entry.Position, entry.Decorations);
                }

                for (var i = 0; i < entry.Clips.Length; i++)
                {
                    Items.Add(new PopClip());
                }
            }
        }

        /// <summary>Steps 3 to 5: block backgrounds, floats and inline content of the normal flow inside <paramref name="box"/>.</summary>
        private void PaintFlow(BoxFragment box, Point position, Decoration[] decorations)
        {
            var savedClips = _clips;
            _clips = [];
            var floats = new List<Deferred>();

            PushOverflowClip(box, position);
            PaintBlockBackgrounds(box, position, floats, decorations);
            PopOverflowClip(box);
            foreach (var entry in floats)
            {
                Items.AddRange(entry.Clips);
                PaintPseudoStackingContext(entry.Box, entry.Position, entry.Decorations);
                for (var i = 0; i < entry.Clips.Length; i++)
                {
                    Items.Add(new PopClip());
                }
            }

            PushOverflowClip(box, position);
            PaintForeground(box, position, decorations);
            PopOverflowClip(box);
            _clips = savedClips;
        }

        /// <summary>Step 3: backgrounds and borders of block-level descendants. Line content waits for step 5, floats for step 4.</summary>
        private void PaintBlockBackgrounds(BoxFragment parent, Point parentPosition, List<Deferred> floats, Decoration[] decorations)
        {
            foreach (var child in parent.Children)
            {
                if (child is not BoxFragment box)
                {
                    continue;
                }

                var position = PositionOf(box, parent, parentPosition);
                switch (StackingContexts.Classify(box, parent))
                {
                    case StackingKind.Float:
                        floats.Add(new Deferred(box, position, [.. _clips], decorations));
                        continue;
                    case StackingKind.Positioned or StackingKind.StackingContext:
                        continue;
                }

                PaintBoxDecorations(box, position);
                PushOverflowClip(box, position);
                PaintBlockBackgrounds(box, position, floats, WithOwnDecoration(decorations, box.Style));
                PopOverflowClip(box);
            }
        }

        /// <summary>Step 5: inline content of the block-level descendants, in tree order.</summary>
        private void PaintForeground(BoxFragment parent, Point parentPosition, Decoration[] decorations)
        {
            foreach (var child in parent.Children)
            {
                switch (child)
                {
                    case BoxFragment box:
                        if (StackingContexts.Classify(box, parent) != StackingKind.InFlow)
                        {
                            break;
                        }

                        var position = PositionOf(box, parent, parentPosition);
                        PushOverflowClip(box, position);
                        PaintForeground(box, position, WithOwnDecoration(decorations, box.Style));
                        PopOverflowClip(box);
                        break;
                    case LineFragment line:
                        var linePosition = Add(parentPosition, line.Offset);
                        foreach (var item in line.Children)
                        {
                            PaintInline(item, line.Size, linePosition, decorations);
                        }

                        break;
                    default:
                        PaintInline(child, parent.Size, parentPosition, decorations);
                        break;
                }
            }
        }

        private void PaintInline(Fragment fragment, Size parentSize, Point parentPosition, Decoration[] decorations)
        {
            switch (fragment)
            {
                case TextFragment text:
                    PaintText(text, Add(parentPosition, text.Offset), decorations);
                    break;
                case ImageFragment image:
                    PaintImage(image, Add(parentPosition, image.Offset));
                    break;
                case LineFragment line:
                    foreach (var item in line.Children)
                    {
                        PaintInline(item, line.Size, Add(parentPosition, line.Offset), decorations);
                    }

                    break;
                // Positioned boxes and stacking contexts are painted in a layer of their stacking context.
                case BoxFragment box when StackingContexts.Classify(box, null) is not (StackingKind.Positioned or StackingKind.StackingContext):
                    var position = Add(Add(parentPosition, box.Offset), RelativeOffset(box.Style, parentSize));
                    if (box.Box is InlineBox)
                    {
                        PaintBoxDecorations(box, position);
                        var inner = WithOwnDecoration(decorations, box.Style);
                        PushOverflowClip(box, position);
                        foreach (var item in box.Children)
                        {
                            PaintInline(item, box.Size, position, inner);
                        }

                        PopOverflowClip(box);
                    }
                    else
                    {
                        // Atomic inline (inline-block, inline table, list marker box): painted as if it were a stacking context;
                        // decorations do not propagate into it.
                        PaintPseudoStackingContext(box, position, []);
                    }

                    break;
            }
        }

        private void PaintBoxDecorations(BoxFragment box, Point position)
        {
            if (box.Style.Visibility != Visibility.Visible)
            {
                return;
            }

            var borderBox = new Rect(position.X, position.Y, box.Size.Width, box.Size.Height);
            var radii = Radii(box.Style, box.Size);
            PaintBackground(box.Style, box.Background, borderBox, box.Border, radii);
            PaintBorder(box.Style, borderBox, box.Border, radii);
        }

        private void PaintBackground(ComputedStyle style, BackgroundImage? image, Rect borderBox, Edges border, CornerRadii radii)
        {
            var rounded = !IsZero(radii);
            if (style.BackgroundColor.A > 0)
            {
                Items.Add(rounded
                    ? new FillRoundedRect(borderBox, radii, style.BackgroundColor)
                    : new FillRect(borderBox, style.BackgroundColor));
            }

            if (image is null || image.NaturalSize.Width <= 0 || image.NaturalSize.Height <= 0)
            {
                return;
            }

            // The positioning area is the padding box; the painting area the border box (background-origin/-clip initial values).
            var area = Deflate(borderBox, border);
            var tileSize = TileSize(style.BackgroundSize, image.NaturalSize, new Size(area.Width, area.Height));
            if (tileSize.Width <= 0 || tileSize.Height <= 0)
            {
                return;
            }

            var x = area.X + Resolve(style.BackgroundPositionX, area.Width - tileSize.Width);
            var y = area.Y + Resolve(style.BackgroundPositionY, area.Height - tileSize.Height);
            var repeat = style.BackgroundRepeat switch
            {
                BackgroundRepeat.NoRepeat => TileRepeat.None,
                BackgroundRepeat.RepeatX => TileRepeat.X,
                BackgroundRepeat.RepeatY => TileRepeat.Y,
                _ => TileRepeat.Both,
            };

            if (rounded)
            {
                Items.Add(new PushClip(borderBox, radii));
            }

            Items.Add(new DrawImageTiled(image.Image, borderBox, new Rect(x, y, tileSize.Width, tileSize.Height), repeat));
            if (rounded)
            {
                Items.Add(new PopClip());
            }
        }

        private void PaintBorder(ComputedStyle style, Rect borderBox, Edges widths, CornerRadii radii)
        {
            var used = new Edges(
                HasLine(style.BorderTopStyle) ? widths.Top : 0,
                HasLine(style.BorderRightStyle) ? widths.Right : 0,
                HasLine(style.BorderBottomStyle) ? widths.Bottom : 0,
                HasLine(style.BorderLeftStyle) ? widths.Left : 0);
            if (used.Top <= 0 && used.Right <= 0 && used.Bottom <= 0 && used.Left <= 0)
            {
                return;
            }

            Items.Add(new DrawBorder(borderBox, used,
                Side(style.BorderTopColor, style.BorderTopStyle),
                Side(style.BorderRightColor, style.BorderRightStyle),
                Side(style.BorderBottomColor, style.BorderBottomStyle),
                Side(style.BorderLeftColor, style.BorderLeftStyle),
                radii));
        }

        private void PaintText(TextFragment text, Point position, Decoration[] decorations)
        {
            var style = text.Style;
            if (style.Visibility != Visibility.Visible)
            {
                return;
            }

            var run = text.Glyphs;
            var baseline = new Point(position.X, position.Y + text.Baseline);
            var all = WithOwnDecoration(decorations, style);
            var thickness = Math.Max(1, run.SizePx / 16);

            // Underline and overline are painted below the text, line-through above it (CSS Text Decoration 3, §2.4).
            foreach (var decoration in all)
            {
                if (decoration.Line.HasFlag(TextDecorationLine.Underline))
                {
                    AddLine(position.X, text.Size.Width, baseline.Y + Math.Max(1, run.SizePx / 10), thickness, decoration);
                }

                if (decoration.Line.HasFlag(TextDecorationLine.Overline))
                {
                    AddLine(position.X, text.Size.Width, position.Y + thickness / 2, thickness, decoration);
                }
            }

            var count = run.GlyphIds.Length;
            if (count > 0)
            {
                var positions = new Point[count];
                var pen = 0f;
                for (var i = 0; i < count; i++)
                {
                    var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                    positions[i] = new Point(pen + offset.X, offset.Y);
                    pen += i < run.Advances.Length ? run.Advances[i] : 0;
                }

                Items.Add(new DrawGlyphs(run.Font, run.SizePx, baseline, run.GlyphIds, positions, style.Color));
            }

            foreach (var decoration in all)
            {
                if (decoration.Line.HasFlag(TextDecorationLine.LineThrough))
                {
                    AddLine(position.X, text.Size.Width, baseline.Y - run.SizePx * 0.3f, thickness, decoration);
                }
            }
        }

        private void AddLine(float x, float width, float y, float thickness, Decoration decoration)
        {
            if (width > 0)
            {
                Items.Add(new DrawLine(new Point(x, y), new Point(x + width, y), thickness, decoration.Color, decoration.Style));
            }
        }

        private void PaintImage(ImageFragment image, Point position)
        {
            var style = image.Style;
            if (style.Visibility != Visibility.Visible)
            {
                return;
            }

            var borderBox = new Rect(position.X, position.Y, image.Size.Width, image.Size.Height);
            var border = new Edges(
                HasLine(style.BorderTopStyle) ? style.BorderTopWidth : 0,
                HasLine(style.BorderRightStyle) ? style.BorderRightWidth : 0,
                HasLine(style.BorderBottomStyle) ? style.BorderBottomWidth : 0,
                HasLine(style.BorderLeftStyle) ? style.BorderLeftWidth : 0);
            var radii = Radii(style, image.Size);
            PaintBackground(style, null, borderBox, border, radii);
            PaintBorder(style, borderBox, border, radii);

            var content = image.ContentRect;
            if (content.Width <= 0 || content.Height <= 0)
            {
                return;
            }

            // The fragment does not carry the image's natural size, so Source stays empty: the backend reads an empty
            // Source as "the whole image" (object-fit is already resolved into ContentRect by layout).
            var destination = new Rect(position.X + content.X, position.Y + content.Y, content.Width, content.Height);
            Items.Add(new DrawImage(image.Image, new Rect(0, 0, 0, 0), destination, ImageSampling.Smooth));
        }

        private void PushOverflowClip(BoxFragment box, Point position)
        {
            if (OverflowClip(box, position) is { } clip)
            {
                Items.Add(clip);
                _clips.Add(clip);
            }
        }

        private void PopOverflowClip(BoxFragment box)
        {
            if (box.ClipsOverflow)
            {
                Items.Add(new PopClip());
                _clips.RemoveAt(_clips.Count - 1);
            }
        }
    }

    /// <summary>The clip of a box's descendants: its padding box with the inner border radii; null if it does not clip.</summary>
    internal static PushClip? OverflowClip(BoxFragment box, Point position)
    {
        if (!box.ClipsOverflow)
        {
            return null;
        }

        var borderBox = new Rect(position.X, position.Y, box.Size.Width, box.Size.Height);
        var outer = Radii(box.Style, box.Size);
        var b = box.Border;
        return new PushClip(Deflate(borderBox, b), new CornerRadii(
            Shrink(outer.TopLeft, b.Left, b.Top),
            Shrink(outer.TopRight, b.Right, b.Top),
            Shrink(outer.BottomRight, b.Right, b.Bottom),
            Shrink(outer.BottomLeft, b.Left, b.Bottom)));
    }

    private static Point PositionOf(BoxFragment box, BoxFragment parent, Point parentPosition) =>
        Add(Add(parentPosition, box.Offset), RelativeOffset(box.Style, parent.Size));

    /// <summary>CSS 2.2 §9.4.3: left wins over right, top over bottom; percentages of the containing block (the parent's size).</summary>
    internal static Point RelativeOffset(ComputedStyle style, Size containingBlock)
    {
        if (style.Position != Position.Relative)
        {
            return default;
        }

        var x = style.Left.Kind != LengthKind.Auto ? Resolve(style.Left, containingBlock.Width)
            : style.Right.Kind != LengthKind.Auto ? -Resolve(style.Right, containingBlock.Width) : 0;
        var y = style.Top.Kind != LengthKind.Auto ? Resolve(style.Top, containingBlock.Height)
            : style.Bottom.Kind != LengthKind.Auto ? -Resolve(style.Bottom, containingBlock.Height) : 0;
        return new Point(x, y);
    }

    internal static Decoration[] WithOwnDecoration(Decoration[] inherited, ComputedStyle style)
    {
        if (style.TextDecorationLine == TextDecorationLine.None)
        {
            return inherited;
        }

        var own = new Decoration(style.TextDecorationLine, style.TextDecorationColor, (LineStyle)style.TextDecorationStyle);
        return inherited.Contains(own) ? inherited : [.. inherited, own];
    }

    /// <summary>The used corner radii of the border box, scaled down where neighbouring radii overlap (CSS Backgrounds 3, §5.5).</summary>
    private static CornerRadii Radii(ComputedStyle style, Size size)
    {
        var tl = Corner(style.BorderTopLeftRadius, size);
        var tr = Corner(style.BorderTopRightRadius, size);
        var br = Corner(style.BorderBottomRightRadius, size);
        var bl = Corner(style.BorderBottomLeftRadius, size);
        var f = Math.Min(Math.Min(Ratio(size.Width, tl.Width + tr.Width), Ratio(size.Width, bl.Width + br.Width)),
            Math.Min(Ratio(size.Height, tl.Height + bl.Height), Ratio(size.Height, tr.Height + br.Height)));
        return f < 1
            ? new CornerRadii(Scale(tl, f), Scale(tr, f), Scale(br, f), Scale(bl, f))
            : new CornerRadii(tl, tr, br, bl);
    }

    private static Size Corner(CornerRadius radius, Size size)
    {
        var corner = new Size(Resolve(radius.Horizontal, size.Width), Resolve(radius.Vertical, size.Height));
        return corner.Width > 0 && corner.Height > 0 ? corner : default;
    }

    private static float Ratio(float length, float sum) => sum > 0 ? length / sum : 1;

    private static Size Scale(Size size, float f) => new(size.Width * f, size.Height * f);

    private static Size Shrink(Size radius, float horizontal, float vertical)
    {
        var shrunk = new Size(Math.Max(0, radius.Width - horizontal), Math.Max(0, radius.Height - vertical));
        return shrunk.Width > 0 && shrunk.Height > 0 ? shrunk : default;
    }

    private static bool IsZero(CornerRadii radii) => radii == default;

    /// <summary>background-size; auto keeps the natural size and aspect ratio (CSS Backgrounds 3, §3.9).</summary>
    private static Size TileSize(BackgroundSize size, Size natural, Size area)
    {
        var ratio = natural.Width / natural.Height;
        switch (size.Kind)
        {
            case BackgroundSizeKind.Cover:
            case BackgroundSizeKind.Contain:
                var scale = size.Kind == BackgroundSizeKind.Cover
                    ? Math.Max(area.Width / natural.Width, area.Height / natural.Height)
                    : Math.Min(area.Width / natural.Width, area.Height / natural.Height);
                return new Size(natural.Width * scale, natural.Height * scale);
            case BackgroundSizeKind.Explicit:
                var autoWidth = size.Width.Kind == LengthKind.Auto;
                var autoHeight = size.Height.Kind == LengthKind.Auto;
                var width = Resolve(size.Width, area.Width);
                var height = Resolve(size.Height, area.Height);
                return (autoWidth, autoHeight) switch
                {
                    (true, true) => natural,
                    (true, false) => new Size(height * ratio, height),
                    (false, true) => new Size(width, width / ratio),
                    _ => new Size(width, height),
                };
            default:
                return natural;
        }
    }

    private static float Resolve(LengthPercentage value, float basis) => value.IsPercentage ? value.Value / 100 * basis : value.Value;

    private static float Resolve(LengthPercentageAuto value, float basis) => value.Kind switch
    {
        LengthKind.Percentage => value.Value / 100 * basis,
        LengthKind.Length => value.Value,
        _ => 0,
    };

    private static bool HasLine(BorderStyle style) => style is not (BorderStyle.None or BorderStyle.Hidden);

    private static BorderSide Side(Color color, BorderStyle style) => new(color, style switch
    {
        BorderStyle.Dashed => BorderLineStyle.Dashed,
        BorderStyle.Dotted => BorderLineStyle.Dotted,
        BorderStyle.Double => BorderLineStyle.Double,
        BorderStyle.Groove => BorderLineStyle.Groove,
        BorderStyle.Ridge => BorderLineStyle.Ridge,
        BorderStyle.Inset => BorderLineStyle.Inset,
        BorderStyle.Outset => BorderLineStyle.Outset,
        _ => BorderLineStyle.Solid,
    });

    private static Rect Deflate(Rect rect, Edges edges) => new(rect.X + edges.Left, rect.Y + edges.Top,
        Math.Max(0, rect.Width - edges.Left - edges.Right), Math.Max(0, rect.Height - edges.Top - edges.Bottom));

    private static Point Add(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
}
