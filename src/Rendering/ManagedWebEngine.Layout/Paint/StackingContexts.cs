using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using Decoration = ManagedWebEngine.Layout.Paint.PaintPhase.Decoration;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>How a box takes part in the painting order of its stacking context (CSS 2.2 Appendix E, §9.9.1).</summary>
internal enum StackingKind
{
    /// <summary>Painted in the normal flow of its context: block backgrounds, then inline content.</summary>
    InFlow,

    /// <summary>A float: painted atomically after the block backgrounds and before the inline content.</summary>
    Float,

    /// <summary>A positioned box with z-index auto: painted atomically in the z-index 0 layer, but its positioned descendants and
    /// stacking contexts belong to the enclosing stacking context.</summary>
    Positioned,

    /// <summary>A box that creates a stacking context: painted atomically in the layer of its z-index.</summary>
    StackingContext,
}

/// <summary>
/// A box painted outside the normal flow of its stacking context, with its border box origin (viewport space when painting,
/// document space when hit testing), the overflow clips of its ancestors inside the context that apply to it, and the
/// decorations it inherits. <see cref="Scroll"/> is the scroll position that still moves the fixed boxes inside it: none
/// inside a fixed box, which has been moved already; null inside a transformed box, which is the containing block of its
/// fixed descendants, so they behave like absolute ones.
/// </summary>
internal sealed record StackingEntry(BoxFragment Box, Point Position, PushClip[] Clips, Decoration[] Decorations, bool IsStackingContext,
    Point? Scroll = null)
{
    public int ZIndex => IsStackingContext ? Box.Style.ZIndex ?? 0 : 0;
}

/// <summary>The layers of one stacking context: negative z-index, z-index auto and 0 (tree order), positive z-index.</summary>
internal sealed record StackingLayers(IReadOnlyList<StackingEntry> Negative, IReadOnlyList<StackingEntry> Zero, IReadOnlyList<StackingEntry> Positive);

/// <summary>
/// The stacking context tree: which boxes create a stacking context, and which descendants each context paints in which layer.
/// The paint phase and hit testing both walk it, so hit testing returns what is painted on top.
/// </summary>
internal static class StackingContexts
{
    /// <summary>
    /// The triggers of a stacking context below the root (the root always is one): a positioned box, a flex item or a grid
    /// item with a z-index other than auto, an opacity below 1, and a transform (not on a non-atomic inline box).
    /// </summary>
    public static bool CreatesStackingContext(BoxFragment box, BoxFragment? parent) =>
        box.Style.Opacity < 1
        || (box.Style.HasTransform && box.Box is not InlineBox)
        || (box.Style.ZIndex is not null
            && (box.Style.Position != Position.Static || parent?.Box is FlexContainerBox or GridContainerBox));

    /// <summary>How <paramref name="box"/> paints; <paramref name="parent"/> is its parent box, or null inside a line or inline box.</summary>
    public static StackingKind Classify(BoxFragment box, BoxFragment? parent)
    {
        if (CreatesStackingContext(box, parent))
        {
            return StackingKind.StackingContext;
        }

        if (box.Style.Position != Position.Static)
        {
            return StackingKind.Positioned;
        }

        return BoxTreeBuilder.IsFloat(box.Box) ? StackingKind.Float : StackingKind.InFlow;
    }

    /// <summary>
    /// Collects the descendants of the stacking context <paramref name="context"/> that paint in its layers: its positioned
    /// descendants and child stacking contexts, also those inside floats, atomic inlines and positioned boxes with z-index auto,
    /// but none inside a child stacking context. Ties go by tree order. An absolutely positioned box is clipped only by the
    /// clips at and above its containing block, a fixed box by none (CSS 2.2 §11.1.1); a fixed box is moved by
    /// <paramref name="scroll"/>, because it is laid out against the viewport at scroll position 0. Inside a transformed
    /// context (<paramref name="scroll"/> null) fixed boxes are treated like absolute ones.
    /// </summary>
    public static StackingLayers Collect(BoxFragment context, Point position, Decoration[] decorations, Point? scroll,
        IReadOnlyDictionary<Node, Point>? offsets = null)
    {
        var entries = new List<StackingEntry>();
        var clips = new List<PushClip>();
        if (PaintPhase.OverflowClip(context, position) is { } clip)
        {
            clips.Add(clip);
        }

        // A transformed context is the containing block of its absolute and fixed descendants.
        var transformed = Transforms.Of(context, default) is not null;
        if (transformed)
        {
            scroll = null;
        }

        var containingBlockClips = context.Style.Position != Position.Static || transformed ? clips.Count : 0;
        Walk(context.Children, ParentOf(context), Scrolled(context, position, offsets), clips, containingBlockClips, scroll,
            decorations, entries, offsets);
        return new StackingLayers(
            [.. entries.Where(e => e.ZIndex < 0).OrderBy(e => e.ZIndex)],
            [.. entries.Where(e => e.ZIndex == 0)],
            [.. entries.Where(e => e.ZIndex > 0).OrderBy(e => e.ZIndex)]);
    }

    /// <summary>The node painted on top at <paramref name="point"/> (document space): the painting order walked back to front.</summary>
    /// <summary><paramref name="scroll"/> moves the fixed boxes to where they are painted.</summary>
    public static Node? HitTest(FragmentTree fragments, Point point, Point scroll, IReadOnlyDictionary<Node, Point>? offsets = null)
    {
        var root = fragments.Root;
        return HitStackingContext(root, root.Offset, point, scroll, offsets);
    }

    private static void Walk(IReadOnlyList<Fragment> children, BoxFragment? parent, Point origin, List<PushClip> clips,
        int containingBlockClips, Point? scroll, Decoration[] decorations, List<StackingEntry> entries,
        IReadOnlyDictionary<Node, Point>? offsets)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case LineFragment line:
                    Walk(line.Children, null, Add(origin, line.Offset), clips, containingBlockClips, scroll, decorations, entries, offsets);
                    break;
                case BoxFragment box:
                    var position = Add(origin, box.Offset);
                    var kind = Classify(box, parent);
                    var boxScroll = scroll;
                    var boxDecorations = decorations;
                    if (kind is StackingKind.StackingContext or StackingKind.Positioned)
                    {
                        PushClip[] boxClips;
                        switch (box.Style.Position)
                        {
                            case Position.Fixed when scroll is { } fixedScroll:
                                position = Add(position, fixedScroll);
                                boxScroll = default;
                                boxClips = [];
                                boxDecorations = [];
                                break;
                            case Position.Absolute or Position.Fixed:
                                boxClips = [.. clips.Take(containingBlockClips)];
                                boxDecorations = [];
                                break;
                            default:
                                boxClips = [.. clips];
                                break;
                        }

                        entries.Add(new StackingEntry(box, position, boxClips, boxDecorations, kind == StackingKind.StackingContext, boxScroll));
                    }

                    if (kind == StackingKind.StackingContext)
                    {
                        break;
                    }

                    // Decorations do not propagate into atomic inlines (inline-blocks, list markers).
                    var atomicInline = parent is null && box.Box is not InlineBox && kind != StackingKind.Positioned;
                    var inner = atomicInline ? [] : PaintPhase.WithOwnDecoration(boxDecorations, box.Style);

                    // The descendants of an absolute or fixed box are clipped as it is, plus by its own clip.
                    var innerClips = box.Style.Position switch
                    {
                        Position.Fixed when scroll is not null => new List<PushClip>(),
                        Position.Absolute or Position.Fixed => clips.Take(containingBlockClips).ToList(),
                        _ => clips,
                    };
                    var clipCount = innerClips.Count;
                    var clip = PaintPhase.OverflowClip(box, position);
                    if (clip is not null)
                    {
                        innerClips.Add(clip);
                    }

                    var innerContainingBlockClips = box.Style.Position != Position.Static ? innerClips.Count : containingBlockClips;
                    Walk(box.Children, ParentOf(box), Scrolled(box, position, offsets), innerClips, innerContainingBlockClips, boxScroll, inner,
                        entries, offsets);
                    if (clip is not null)
                    {
                        innerClips.RemoveAt(clipCount);
                    }

                    break;
            }
        }
    }

    private static Node? HitStackingContext(BoxFragment box, Point position, Point point, Point? scroll,
        IReadOnlyDictionary<Node, Point>? offsets)
    {
        // A transformed box is hit where it is painted: the point is mapped through the inverse of its transform.
        if (Transforms.Of(box, new Rect(position.X, position.Y, box.Size.Width, box.Size.Height)) is { } matrix)
        {
            if (!matrix.TryInvert(out var inverse))
            {
                return null;
            }

            point = inverse.Map(point);
        }

        var layers = Collect(box, position, [], scroll, offsets);
        if ((HitEntries(layers.Positive, point, offsets) ?? HitEntries(layers.Zero, point, offsets)) is { } top)
        {
            return top;
        }

        var inside = Contains(position, box.Size, point);
        if (InsideClip(box, position, point) && HitChildren(box.Children, ParentOf(box), Scrolled(box, position, offsets), point, offsets) is { } flow)
        {
            return flow;
        }

        if (HitEntries(layers.Negative, point, offsets) is { } below)
        {
            return below;
        }

        return inside ? box.Node : null;
    }

    private static Node? HitEntries(IReadOnlyList<StackingEntry> entries, Point point, IReadOnlyDictionary<Node, Point>? offsets)
    {
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!entry.Clips.All(c => Contains(new Point(c.Rect.X, c.Rect.Y), new Size(c.Rect.Width, c.Rect.Height), point)))
            {
                continue;
            }

            var node = entry.IsStackingContext
                ? HitStackingContext(entry.Box, entry.Position, point, entry.Scroll, offsets)
                : HitBox(entry.Box, entry.Position, point, offsets);
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>The normal flow of a box: later content paints over earlier content, the deepest hit wins.</summary>
    private static Node? HitBox(BoxFragment box, Point position, Point point, IReadOnlyDictionary<Node, Point>? offsets)
    {
        var inside = Contains(position, box.Size, point);
        if (InsideClip(box, position, point) && HitChildren(box.Children, ParentOf(box), Scrolled(box, position, offsets), point, offsets) is { } node)
        {
            return node;
        }

        return inside ? box.Node : null;
    }

    private static Node? HitChildren(IReadOnlyList<Fragment> children, BoxFragment? parent, Point origin, Point point,
        IReadOnlyDictionary<Node, Point>? offsets)
    {
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var node = children[i] switch
            {
                LineFragment line => HitChildren(line.Children, null, Add(origin, line.Offset), point, offsets),
                // Positioned boxes and stacking contexts are hit through the layers of their stacking context.
                BoxFragment box when Classify(box, parent) is StackingKind.StackingContext or StackingKind.Positioned => null,
                BoxFragment box => HitBox(box, Add(origin, box.Offset), point, offsets),
                var leaf => Contains(Add(origin, leaf.Offset), leaf.Size, point) ? leaf.Node : null,
            };
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>
    /// The origin of a box's children: its border box origin, moved back by its scroll offset if it is a scrolled scroll
    /// container (its content scrolls inside its clip).
    /// </summary>
    internal static Point Scrolled(BoxFragment box, Point position, IReadOnlyDictionary<Node, Point>? offsets) =>
        box.IsScrollContainer && box.Node is { } node && offsets is not null && offsets.TryGetValue(node, out var offset)
            ? new Point(position.X - offset.X, position.Y - offset.Y)
            : position;

    /// <summary>The children of an inline box are inline-level: they have no parent box for <see cref="Classify"/>.</summary>
    private static BoxFragment? ParentOf(BoxFragment box) => box.Box is InlineBox ? null : box;

    // The flow children of a clipping box are hit only inside its clip: the padding box without the scrollbars, as painted.
    private static bool InsideClip(BoxFragment box, Point position, Point point) =>
        PaintPhase.OverflowClip(box, position) is not { } clip
        || Contains(new Point(clip.Rect.X, clip.Rect.Y), new Size(clip.Rect.Width, clip.Rect.Height), point);

    private static bool Contains(Point position, Size size, Point point) =>
        point.X >= position.X && point.Y >= position.Y && point.X < position.X + size.Width && point.Y < position.Y + size.Height;

    private static Point Add(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
}
