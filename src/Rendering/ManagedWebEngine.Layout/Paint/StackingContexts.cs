using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Positioned;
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
/// fixed descendants, so they behave like absolute ones. <see cref="View"/> is the scrollport of the nearest scroll container
/// around the box (in the same space as <see cref="Position"/>), the view its sticky descendants stick to.
/// </summary>
internal sealed record StackingEntry(BoxFragment Box, Point Position, PushClip[] Clips, Decoration[] Decorations, bool IsStackingContext,
    Point? Scroll, Rect View)
{
    /// <summary>A box of the top layer (#1236): painted after every layer of the root stacking context, in top-layer order.</summary>
    public bool TopLayer { get; init; }

    /// <summary>For a ::backdrop box, the element it belongs to: a hit on a modal dialog's backdrop hits that dialog.</summary>
    public Node? BackdropOf { get; init; }

    public int ZIndex => TopLayer ? int.MaxValue : IsStackingContext ? Box.Style.ZIndex ?? 0 : 0;

    /// <summary>
    /// With scroll layers (#1343): <see cref="Clips"/> interleaved with the keys (int) of the shifts of the
    /// <see cref="ScrollPlan"/> that move the box inside its stacking context, in the order the paint pushes them.
    /// </summary>
    public object[] Steps { get; init; } = [];

    /// <summary>With scroll layers: the shifts that move <see cref="View"/>.</summary>
    public int[] ViewChain { get; init; } = [];
}

/// <summary>
/// A plane of a 3D rendering context (transform-style: preserve-3d, CSS Transforms 2, §5): a box drawn through
/// <see cref="Matrix"/>, the accumulated 3D matrix from its box's coordinates to those around the context. <see cref="Own"/>:
/// the plane of a preserve-3d box itself (its backgrounds, borders and normal flow, without its stacking entries);
/// otherwise the plane of <see cref="Entry"/>. <see cref="Depth"/> is the z of the box's centre, for the back to front order.
/// </summary>
internal sealed record Plane3D(BoxFragment Box, Point Position, Decoration[] Decorations, StackingEntry? Entry, bool Own, Matrix3D Matrix,
    float Depth);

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
    /// item with a z-index other than auto, an opacity below 1, a transform, a perspective or transform-style: preserve-3d
    /// (not on a non-atomic inline box), a filter, a backdrop-filter, a mix-blend-mode other than normal, isolation: isolate,
    /// a clip-path and a mask image (CSS Masking 1, §5.1 and §7.1).
    /// </summary>
    public static bool CreatesStackingContext(BoxFragment box, BoxFragment? parent) =>
        IsTopLayer(box, parent)
        || box.Style.Opacity < 1
        || box.Style.Filter.Count > 0
        || box.Style.BackdropFilter.Count > 0
        || box.Style.MixBlendMode != BlendMode.Normal
        || box.Style.Isolation == Isolation.Isolate
        || box.Style.ClipPath is not null
        || box.Style.HasMask
        || ((box.Style.HasTransform || box.Style.Perspective is not null || box.Style.TransformStyle == TransformStyle.Preserve3D)
            && box.Box is not InlineBox)
        || (box.Style.ZIndex is not null
            && (box.Style.Position != Position.Static || parent?.Box is FlexContainerBox or GridContainerBox));

    /// <summary>
    /// A box of the top layer (#1236): the box of an element of the document's top layer, or a ::backdrop box. Each one is
    /// a stacking context above all others.
    /// </summary>
    public static bool IsTopLayer(BoxFragment box, BoxFragment? parent) =>
        box.Node is Element element
            ? element.NodeDocument.TopLayer.Count > 0 && element.NodeDocument.TopLayer.Contains(element)
            : box.Node is null && box.Box is { } anonymous && BoxTreeBuilder.Backdrops.TryGetValue(anonymous, out _);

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
    /// context (<paramref name="scroll"/> null) fixed boxes are treated like absolute ones. A sticky box is moved by its
    /// sticky offset (<see cref="StickyPosition"/>) against <paramref name="view"/>, the scrollport of the nearest scroll
    /// container around the context (the viewport at the root), or against a scroll container in between.
    /// With a <paramref name="plan"/> (scroll layers, #1343) the positions are painted with every scroll at zero: the scroll
    /// containers and sticky boxes the walk passes become shifts of the plan in each entry's <see cref="StackingEntry.Steps"/>;
    /// <paramref name="chain"/> are the shifts of the context, <paramref name="viewChain"/> those of <paramref name="view"/>.
    /// </summary>
    public static StackingLayers Collect(BoxFragment context, Point position, Decoration[] decorations, Point? scroll,
        IReadOnlyDictionary<Node, Point>? offsets, Rect view, ScrollPlan? plan = null, int[]? chain = null, int[]? viewChain = null)
    {
        var entries = new List<StackingEntry>();
        var clips = new List<PushClip>();
        var steps = new List<object>();
        if (PaintPhase.OverflowClip(context, position) is { } clip)
        {
            clips.Add(clip);
            steps.Add(clip);
        }

        var scrolls = new Scrolls(plan, chain ?? [], viewChain ?? [], []);
        if (plan is not null)
        {
            var contextChain = chain ?? [];
            if (context.IsScrollContainer)
            {
                steps.Add(plan.Container(context));
            }

            scrolls = scrolls with
            {
                ViewChain = context.IsScrollContainer ? contextChain : scrolls.ViewChain,
                BlockChain = ScrollPlan.Chain(contextChain, steps),
            };
        }

        // A transformed context is the containing block of its absolute and fixed descendants.
        var transformed = Transforms.Of(context, default) is not null;
        if (transformed)
        {
            scroll = null;
        }

        var containingBlockClips = context.Style.Position != Position.Static || transformed ? clips.Count : 0;
        Walk(context.Children, ParentOf(context), Scrolled(context, position, offsets), clips, containingBlockClips, scroll,
            decorations, entries, offsets, ViewOf(context, position, view), ContentBlock(context, position, offsets), steps, scrolls);
        return new StackingLayers(
            [.. entries.Where(e => e.ZIndex < 0).OrderBy(e => e.ZIndex)],
            [.. entries.Where(e => e.ZIndex == 0)],
            [.. entries.Where(e => e.ZIndex > 0).OrderBy(e => e.ZIndex)]);
    }

    /// <summary>
    /// The node painted on top at <paramref name="point"/> (document space): the painting order walked back to front.
    /// <paramref name="scroll"/> moves the fixed boxes to where they are painted; the viewport there (the initial containing
    /// block's size at <paramref name="scroll"/>) is the view of the sticky boxes outside inner scroll containers.
    /// </summary>
    public static Node? HitTest(FragmentTree fragments, Point point, Point scroll, IReadOnlyDictionary<Node, Point>? offsets = null)
    {
        var root = fragments.Root;
        return HitStackingContext(root, root.Offset, point, scroll, offsets,
            new Rect(scroll.X, scroll.Y, root.Size.Width, root.Size.Height));
    }

    /// <summary>
    /// The planes of the 3D rendering context that the preserve-3d box <paramref name="box"/> starts or extends, in painting
    /// order: its own plane, then each of its stacking entries, those of preserve-3d entries joining the same context.
    /// <paramref name="matrix"/> is the box's accumulated 3D matrix; each entry adds its own transform and the box's
    /// perspective (for its children). The clips around entries do not apply inside a 3D rendering context.
    /// </summary>
    public static void CollectPlanes(BoxFragment box, Point position, Decoration[] decorations, StackingEntry? entry, Point? scroll,
        IReadOnlyDictionary<Node, Point>? offsets, Rect view, Matrix3D matrix, List<Plane3D> planes)
    {
        planes.Add(new Plane3D(box, position, decorations, entry, true, matrix, Depth(box, position, matrix)));
        var layers = Collect(box, position, PaintPhase.WithOwnDecoration(decorations, box.Style), scroll, offsets, view);
        var perspective = TransformMatrices.PerspectiveOf(box.Style, BorderBox(box, position));
        foreach (var child in (IEnumerable<StackingEntry>)[.. layers.Negative, .. layers.Zero, .. layers.Positive])
        {
            var own = child.IsStackingContext ? Transforms.Of(child.Box, BorderBox(child.Box, child.Position)) : null;
            var inner = own ?? Matrix3D.Identity;
            if (perspective is { } childPerspective && Transforms.IsChild(box, child.Box))
            {
                inner = Matrix3D.Then(inner, childPerspective);
            }

            var accumulated = Matrix3D.Then(inner, matrix);
            if (child.IsStackingContext && Transforms.Preserves3D(child.Box))
            {
                CollectPlanes(child.Box, child.Position, child.Decorations, child, child.Scroll, offsets, child.View, accumulated, planes);
            }
            else
            {
                planes.Add(new Plane3D(child.Box, child.Position, child.Decorations, child, false, accumulated,
                    Depth(child.Box, child.Position, accumulated)));
            }
        }
    }

    /// <summary>The planes back to front: by the depth of their centres, coplanar ones (to 1/1000 px) in painting order.</summary>
    public static IEnumerable<Plane3D> BackToFront(List<Plane3D> planes) => planes.OrderBy(plane => MathF.Round(plane.Depth, 3));

    private static float Depth(BoxFragment box, Point position, Matrix3D matrix)
    {
        var (_, _, z, w) = matrix.Map4(new Point(position.X + box.Size.Width / 2, position.Y + box.Size.Height / 2));
        return w > 0 ? z / w : z;
    }

    internal static Rect BorderBox(BoxFragment box, Point position) => new(position.X, position.Y, box.Size.Width, box.Size.Height);

    /// <summary>
    /// The scroll layers' state of a walk (#1343): the plan (null without scroll layers), the shifts of the stacking context,
    /// and those of the view and of the containing block of the sticky boxes.
    /// </summary>
    private sealed record Scrolls(ScrollPlan? Plan, int[] Chain, int[] ViewChain, int[] BlockChain);

    // The steps of an absolutely positioned box: the first clips (those at and above its containing block) and every shift.
    private static List<object> Trim(List<object> steps, int clipCount)
    {
        var result = new List<object>(steps.Count);
        var clips = 0;
        foreach (var step in steps)
        {
            if (step is int || clips++ < clipCount)
            {
                result.Add(step);
            }
        }

        return result;
    }

    private static void Walk(IReadOnlyList<Fragment> children, BoxFragment? parent, Point origin, List<PushClip> clips,
        int containingBlockClips, Point? scroll, Decoration[] decorations, List<StackingEntry> entries,
        IReadOnlyDictionary<Node, Point>? offsets, Rect view, Rect block, List<object> steps, Scrolls scrolls)
    {
        var plan = scrolls.Plan;
        foreach (var child in children)
        {
            switch (child)
            {
                case LineFragment line:
                    Walk(line.Children, null, Add(origin, line.Offset), clips, containingBlockClips, scroll, decorations, entries, offsets,
                        view, block, steps, scrolls);
                    break;
                case BoxFragment box:
                    var position = Add(origin, box.Offset);
                    var stepCount = steps.Count;
                    if (box.Style.Position == Position.Sticky)
                    {
                        var borderBox = new Rect(position.X, position.Y, box.Size.Width, box.Size.Height);
                        if (plan is null)
                        {
                            position = Add(position, StickyPosition.Offset(box.Style, borderBox, block, view));
                        }
                        else
                        {
                            // Scroll layers: the sticky offset is the shift of a layer, recomputed for each scroll.
                            steps.Add(plan.Sticky(box.Style, borderBox, block, view, ScrollPlan.Chain(scrolls.Chain, steps), scrolls.BlockChain,
                                scrolls.ViewChain));
                        }
                    }

                    var kind = Classify(box, parent);
                    var boxScroll = scroll;
                    var boxDecorations = decorations;

                    // The steps that move the box itself (and its content, before its own clip and scroll).
                    var boxSteps = steps;
                    if (plan is not null)
                    {
                        boxSteps = box.Style.Position switch
                        {
                            Position.Fixed when scroll is not null => plan.FixedSteps(scrolls.Chain, steps),
                            Position.Absolute or Position.Fixed => Trim(steps, containingBlockClips),
                            _ => steps,
                        };
                    }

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

                        var topLayer = IsTopLayer(box, parent);
                        entries.Add(new StackingEntry(box, position, boxClips, boxDecorations, kind == StackingKind.StackingContext, boxScroll,
                            view)
                        {
                            TopLayer = topLayer,
                            BackdropOf = topLayer && box.Box is { } anonymous && BoxTreeBuilder.Backdrops.TryGetValue(anonymous, out var owner)
                                ? owner
                                : null,
                            Steps = plan is null ? [] : [.. boxSteps],
                            ViewChain = scrolls.ViewChain,
                        });
                    }

                    if (kind == StackingKind.StackingContext)
                    {
                        steps.RemoveRange(stepCount, steps.Count - stepCount);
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
                    var innerStepCount = boxSteps.Count;
                    var innerScrolls = scrolls;
                    var clip = PaintPhase.OverflowClip(box, position);
                    if (clip is not null)
                    {
                        innerClips.Add(clip);
                    }

                    if (plan is not null)
                    {
                        var boxChain = ScrollPlan.Chain(scrolls.Chain, boxSteps);
                        if (clip is not null)
                        {
                            boxSteps.Add(clip);
                        }

                        if (box.IsScrollContainer)
                        {
                            boxSteps.Add(plan.Container(box));
                        }

                        innerScrolls = scrolls with
                        {
                            ViewChain = box.IsScrollContainer ? boxChain : scrolls.ViewChain,
                            BlockChain = ContainsBlocks(box) ? ScrollPlan.Chain(scrolls.Chain, boxSteps) : scrolls.BlockChain,
                        };
                    }

                    var innerContainingBlockClips = box.Style.Position != Position.Static ? innerClips.Count : containingBlockClips;
                    Walk(box.Children, ParentOf(box), Scrolled(box, position, offsets), innerClips, innerContainingBlockClips, boxScroll, inner,
                        entries, offsets, ViewOf(box, position, view), ContainsBlocks(box) ? ContentBlock(box, position, offsets) : block,
                        boxSteps, innerScrolls);
                    if (clip is not null)
                    {
                        innerClips.RemoveAt(clipCount);
                    }

                    boxSteps.RemoveRange(innerStepCount, boxSteps.Count - innerStepCount);
                    steps.RemoveRange(stepCount, steps.Count - stepCount);
                    break;
            }
        }
    }

    // Inert nodes (#1236) are not hit: the hit test goes on to what is painted below them.
    private static Node? Hittable(Node? node) => node is not null && Document.IsInert(node) ? null : node;

    // parentPerspective: the perspective of the parent box, if it has one. inPlane: the box is a plane of a 3D rendering
    // context and the point is in its own coordinates already.
    private static Node? HitStackingContext(BoxFragment box, Point position, Point point, Point? scroll,
        IReadOnlyDictionary<Node, Point>? offsets, Rect view, Matrix3D? parentPerspective = null, bool inPlane = false)
    {
        var borderBox = BorderBox(box, position);
        if (!inPlane)
        {
            var matrix = Transforms.Of(box, borderBox);
            if (parentPerspective is { } perspective)
            {
                matrix = Matrix3D.Then(matrix ?? Matrix3D.Identity, perspective);
            }

            // A hidden back face is not hit, as it is not painted.
            if (Transforms.HidesBackFace(box, matrix))
            {
                return null;
            }

            if (Transforms.Preserves3D(box))
            {
                return Hit3DContext(box, position, point, scroll, offsets, view, matrix ?? Matrix3D.Identity);
            }

            // A transformed box is hit where it is painted: the point is mapped back onto its plane.
            if (matrix is { } transform)
            {
                if (Transforms.Unproject(transform, point) is not { } local)
                {
                    return null;
                }

                point = local;
            }
        }

        // clip-path clips hit testing too: outside its outline nothing of the box or its descendants is hit (CSS Masking 1, §5.1).
        if (ClipPaths.Of(box, new Rect(position.X, position.Y, box.Size.Width, box.Size.Height)) is { } clip && !ClipPaths.Contains(clip, point))
        {
            return null;
        }

        var childPerspective = TransformMatrices.PerspectiveOf(box.Style, borderBox);
        var layers = Collect(box, position, [], scroll, offsets, view);
        if ((HitEntries(layers.Positive, point, offsets, box, childPerspective) ?? HitEntries(layers.Zero, point, offsets, box, childPerspective)) is { } top)
        {
            return top;
        }

        if (InsideClip(box, position, point) && HitChildren(box.Children, ParentOf(box), Scrolled(box, position, offsets), point, offsets) is { } flow)
        {
            return flow;
        }

        if (HitEntries(layers.Negative, point, offsets, box, childPerspective) is { } below)
        {
            return below;
        }

        return Contains(position, box.Size, point) && box.Style.PointerEvents != PointerEvents.None ? Hittable(box.Node) : null;
    }

    // The flow of a box and the box itself, without its stacking entries.
    private static Node? HitOwn(BoxFragment box, Point position, Point point, IReadOnlyDictionary<Node, Point>? offsets)
    {
        if (InsideClip(box, position, point) && HitChildren(box.Children, ParentOf(box), Scrolled(box, position, offsets), point, offsets) is { } flow)
        {
            return flow;
        }

        return Contains(position, box.Size, point) && box.Style.PointerEvents != PointerEvents.None ? Hittable(box.Node) : null;
    }

    // A 3D rendering context: its planes front to back, each hit where it is painted; hidden back faces are not hit.
    private static Node? Hit3DContext(BoxFragment box, Point position, Point point, Point? scroll, IReadOnlyDictionary<Node, Point>? offsets,
        Rect view, Matrix3D matrix)
    {
        var planes = new List<Plane3D>();
        CollectPlanes(box, position, [], null, scroll, offsets, view, matrix, planes);
        foreach (var plane in BackToFront(planes).Reverse())
        {
            if (Transforms.HidesBackFace(plane.Box, plane.Matrix) || Transforms.Unproject(plane.Matrix, point) is not { } local)
            {
                continue;
            }

            var node = plane.Own ? HitOwn(plane.Box, plane.Position, local, offsets)
                : plane.Entry!.IsStackingContext
                    ? HitStackingContext(plane.Box, plane.Position, local, plane.Entry.Scroll, offsets, plane.Entry.View, inPlane: true)
                    : HitBox(plane.Box, plane.Position, local, offsets);
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    private static Node? HitEntries(IReadOnlyList<StackingEntry> entries, Point point, IReadOnlyDictionary<Node, Point>? offsets,
        BoxFragment? context = null, Matrix3D? perspective = null)
    {
        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var entry = entries[i];
            if (!entry.Clips.All(c => Contains(new Point(c.Rect.X, c.Rect.Y), new Size(c.Rect.Width, c.Rect.Height), point)))
            {
                continue;
            }

            // Only the ::backdrop of a modal dialog takes the hit (for its dialog); a popover's backdrop lets every hit
            // through (the HTML style sheet's pointer-events: none), so a click outside the popover reaches the page.
            if (entry.BackdropOf is { } owner)
            {
                if (owner is Element { State: var state } && (state & ElementState.Modal) != 0
                    && Contains(entry.Position, entry.Box.Size, point))
                {
                    return owner;
                }

                continue;
            }

            var node = entry.IsStackingContext
                ? HitStackingContext(entry.Box, entry.Position, point, entry.Scroll, offsets, entry.View,
                    perspective is not null && context is not null && Transforms.IsChild(context, entry.Box) ? perspective : null)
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

        return inside && box.Style.PointerEvents != PointerEvents.None ? Hittable(box.Node) : null;
    }

    private static Node? HitChildren(IReadOnlyList<Fragment> children, BoxFragment? parent, Point origin, Point point,
        IReadOnlyDictionary<Node, Point>? offsets)
    {
        for (var i = children.Count - 1; i >= 0; i--)
        {
            var node = children[i] switch
            {
                // A line cut by text-overflow: ellipsis is hit over its whole text, as it shows when scrolled or focused (#1607).
                LineFragment line => HitChildren((line.Unellipsized ?? line).Children, null, Add(origin, line.Offset), point, offsets),
                // Positioned boxes and stacking contexts are hit through the layers of their stacking context.
                BoxFragment box when Classify(box, parent) is StackingKind.StackingContext or StackingKind.Positioned => null,
                BoxFragment box => HitBox(box, Add(origin, box.Offset), point, offsets),
                var leaf => Contains(Add(origin, leaf.Offset), leaf.Size, point) && Hittable(leaf) ? Hittable(leaf.Node) : null,
            };
            if (node is not null)
            {
                return node;
            }
        }

        return null;
    }

    /// <summary>A leaf (text, image, frame, media) is hit unless its style has pointer-events: none.</summary>
    private static bool Hittable(Fragment leaf) => leaf switch
    {
        TextFragment text => text.Style.PointerEvents != PointerEvents.None,
        ImageFragment image => image.Style.PointerEvents != PointerEvents.None,
        FrameFragment frame => frame.Style.PointerEvents != PointerEvents.None,
        MediaFragment media => media.Style.PointerEvents != PointerEvents.None,
        _ => true,
    };

    /// <summary>
    /// The origin of a box's children: its border box origin, moved back by its scroll offset if it is a scrolled scroll
    /// container (its content scrolls inside its clip).
    /// </summary>
    internal static Point Scrolled(BoxFragment box, Point position, IReadOnlyDictionary<Node, Point>? offsets) =>
        box.IsScrollContainer && box.Node is { } node && offsets is not null && offsets.TryGetValue(node, out var offset)
            ? new Point(position.X - offset.X, position.Y - offset.Y)
            : position;

    /// <summary>The view of the sticky boxes inside <paramref name="box"/>: its scrollport if it is a scroll container.</summary>
    private static Rect ViewOf(BoxFragment box, Point position, Rect view)
    {
        if (!box.IsScrollContainer)
        {
            return view;
        }

        var port = box.Scrollport;
        return new Rect(position.X + port.X, position.Y + port.Y, port.Width, port.Height);
    }

    /// <summary>
    /// The containing block of the sticky boxes inside <paramref name="box"/>: its content box, of a scroll container the
    /// scrolled content box grown by the scroll range (its content scrolls with it).
    /// </summary>
    private static Rect ContentBlock(BoxFragment box, Point position, IReadOnlyDictionary<Node, Point>? offsets)
    {
        var origin = Scrolled(box, position, offsets);
        var grow = box.IsScrollContainer ? box.MaxScrollOffset : default;
        return new Rect(origin.X + box.Border.Left + box.Padding.Left, origin.Y + box.Border.Top + box.Padding.Top,
            Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right) + grow.X,
            Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom) + grow.Y);
    }

    /// <summary>
    /// Whether <paramref name="box"/> is the containing block of its sticky descendants: not an inline box, and not a row or
    /// row group (the cells and row groups of a table stick inside the table).
    /// </summary>
    private static bool ContainsBlocks(BoxFragment box) => box.Box is not (InlineBox or TableRowBox or TableRowGroupBox);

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
