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
/// document space when hit testing), the overflow clips of its ancestors inside the context, and the decorations it inherits.
/// </summary>
internal sealed record StackingEntry(BoxFragment Box, Point Position, PushClip[] Clips, Decoration[] Decorations, bool IsStackingContext)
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
    /// The triggers of a stacking context below the root (the root always is one): a positioned box or a flex item with a
    /// z-index other than auto, and an opacity below 1. Further triggers (transforms, grid items) are added here.
    /// </summary>
    public static bool CreatesStackingContext(BoxFragment box, BoxFragment? parent) =>
        box.Style.Opacity < 1
        || (box.Style.ZIndex is not null && (box.Style.Position != Position.Static || parent?.Box is FlexContainerBox));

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

        return box.Style.Float != Float.None && parent?.Box is not FlexContainerBox ? StackingKind.Float : StackingKind.InFlow;
    }

    /// <summary>
    /// Collects the descendants of the stacking context <paramref name="context"/> that paint in its layers: its positioned
    /// descendants and child stacking contexts, also those inside floats, atomic inlines and positioned boxes with z-index auto,
    /// but none inside a child stacking context. Ties go by tree order.
    /// </summary>
    public static StackingLayers Collect(BoxFragment context, Point position, Decoration[] decorations)
    {
        var entries = new List<StackingEntry>();
        var clips = new List<PushClip>();
        if (PaintPhase.OverflowClip(context, position) is { } clip)
        {
            clips.Add(clip);
        }

        Walk(context.Children, ParentOf(context), context.Size, position, clips, decorations, entries);
        return new StackingLayers(
            [.. entries.Where(e => e.ZIndex < 0).OrderBy(e => e.ZIndex)],
            [.. entries.Where(e => e.ZIndex == 0)],
            [.. entries.Where(e => e.ZIndex > 0).OrderBy(e => e.ZIndex)]);
    }

    /// <summary>The node painted on top at <paramref name="point"/> (document space): the painting order walked back to front.</summary>
    public static Node? HitTest(FragmentTree fragments, Point point)
    {
        var root = fragments.Root;
        return HitStackingContext(root, root.Offset, point);
    }

    private static void Walk(IReadOnlyList<Fragment> children, BoxFragment? parent, Size containingBlock, Point origin,
        List<PushClip> clips, Decoration[] decorations, List<StackingEntry> entries)
    {
        foreach (var child in children)
        {
            switch (child)
            {
                case LineFragment line:
                    Walk(line.Children, null, line.Size, Add(origin, line.Offset), clips, decorations, entries);
                    break;
                case BoxFragment box:
                    var position = Add(Add(origin, box.Offset), PaintPhase.RelativeOffset(box.Style, containingBlock));
                    var kind = Classify(box, parent);
                    if (kind is StackingKind.StackingContext or StackingKind.Positioned)
                    {
                        entries.Add(new StackingEntry(box, position, [.. clips], decorations, kind == StackingKind.StackingContext));
                    }

                    if (kind == StackingKind.StackingContext)
                    {
                        break;
                    }

                    // Decorations do not propagate into atomic inlines (inline-blocks, list markers).
                    var atomicInline = parent is null && box.Box is not InlineBox && kind != StackingKind.Positioned;
                    var inner = atomicInline ? [] : PaintPhase.WithOwnDecoration(decorations, box.Style);
                    var clip = PaintPhase.OverflowClip(box, position);
                    if (clip is not null)
                    {
                        clips.Add(clip);
                    }

                    Walk(box.Children, ParentOf(box), box.Size, position, clips, inner, entries);
                    if (clip is not null)
                    {
                        clips.RemoveAt(clips.Count - 1);
                    }

                    break;
            }
        }
    }

    private static Node? HitStackingContext(BoxFragment box, Point position, Point point)
    {
        var layers = Collect(box, position, []);
        if ((HitEntries(layers.Positive, point) ?? HitEntries(layers.Zero, point)) is { } top)
        {
            return top;
        }

        var inside = Contains(position, box.Size, point);
        if ((inside || !box.ClipsOverflow) && HitChildren(box.Children, ParentOf(box), box.Size, position, point) is { } flow)
        {
            return flow;
        }

        if (HitEntries(layers.Negative, point) is { } below)
        {
            return below;
        }

        return inside ? box.Node : null;
    }

    private static Node? HitEntries(IReadOnlyList<StackingEntry> entries, Point point)
    {
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!entry.Clips.All(c => Contains(new Point(c.Rect.X, c.Rect.Y), new Size(c.Rect.Width, c.Rect.Height), point)))
            {
                continue;
            }

            var node = entry.IsStackingContext
                ? HitStackingContext(entry.Box, entry.Position, point)
                : HitBox(entry.Box, entry.Position, point);
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>The normal flow of a box: later content paints over earlier content, the deepest hit wins.</summary>
    private static Node? HitBox(BoxFragment box, Point position, Point point)
    {
        var inside = Contains(position, box.Size, point);
        if ((inside || !box.ClipsOverflow) && HitChildren(box.Children, ParentOf(box), box.Size, position, point) is { } node)
        {
            return node;
        }

        return inside ? box.Node : null;
    }

    private static Node? HitChildren(IReadOnlyList<Fragment> children, BoxFragment? parent, Size containingBlock, Point origin, Point point)
    {
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var node = children[i] switch
            {
                LineFragment line => HitChildren(line.Children, null, line.Size, Add(origin, line.Offset), point),
                // Positioned boxes and stacking contexts are hit through the layers of their stacking context.
                BoxFragment box when Classify(box, parent) is StackingKind.StackingContext or StackingKind.Positioned => null,
                BoxFragment box => HitBox(box, Add(Add(origin, box.Offset), PaintPhase.RelativeOffset(box.Style, containingBlock)), point),
                var leaf => Contains(Add(origin, leaf.Offset), leaf.Size, point) ? leaf.Node : null,
            };
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>The children of an inline box are inline-level: they have no parent box for <see cref="Classify"/>.</summary>
    private static BoxFragment? ParentOf(BoxFragment box) => box.Box is InlineBox ? null : box;

    private static bool Contains(Point position, Size size, Point point) =>
        point.X >= position.X && point.Y >= position.Y && point.X < position.X + size.Width && point.Y < position.Y + size.Height;

    private static Point Add(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
}
