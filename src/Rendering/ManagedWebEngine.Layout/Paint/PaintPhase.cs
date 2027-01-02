using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// Builds the display list from the fragment tree in the painting order of CSS 2.2 Appendix E. Each stacking context paints:
/// <list type="number">
/// <item>its own background and border;</item>
/// <item>its child stacking contexts with a negative z-index, lowest first;</item>
/// <item>the backgrounds and borders of its block-level descendants, in tree order;</item>
/// <item>its floats in tree order, each painted atomically (CSS 2.2 Appendix E step 5);</item>
/// <item>its inline content in tree order: inline box backgrounds and borders, text with its decorations, replaced images,
/// list markers, and atomic inlines (inline-blocks) painted atomically;</item>
/// <item>its positioned descendants with z-index auto and its child stacking contexts with z-index 0, in tree order;</item>
/// <item>its child stacking contexts with a positive z-index, lowest first;</item>
/// <item>the outlines of its own box and of the boxes painted in it (step 10 of Appendix E), also of the atomically painted
/// ones that do not form a stacking context of their own: outside the border box plus outline-offset, following
/// border-radius, inside the overflow clips in effect where the box sits; <c>auto</c> is a 2 px focus ring.</item>
/// </list>
/// Ties go by tree order. <see cref="StackingContexts"/> decides what creates a stacking context and collects the layers.
/// An opacity below 1 groups the whole stacking context into one layer; a transform (which also creates one) wraps it in
/// its matrix around transform-origin. Overflow clipping wraps a box's descendants in a clip
/// of its padding box, also for descendants painted later in a layer; an absolutely positioned box is clipped only by the
/// clips at and above its containing block, a fixed box by none (CSS 2.2 §11.1.1). Fixed boxes are laid out against the
/// viewport at scroll position 0 and painted at that layout position in viewport space, so they stay put while the page scrolls.
/// </summary>
public sealed class PaintPhase : IPaintPhase
{
    /// <summary>The CSS system colour Highlight (the selection background), as on Windows.</summary>
    public static readonly Color Highlight = new(0x00, 0x78, 0xD7, 0xFF);

    /// <summary>The background of a find in page match (#1297), Chrome's yellow.</summary>
    public static readonly Color FindHighlight = new(0xFF, 0xFF, 0x00, 0xFF);

    /// <summary>The background of the active find in page match (#1297), Chrome's orange.</summary>
    public static readonly Color ActiveFindHighlight = new(0xFF, 0x96, 0x32, 0xFF);

    /// <summary>The CSS system colour HighlightText (selected text).</summary>
    public static readonly Color HighlightText = new(0xFF, 0xFF, 0xFF, 0xFF);

    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null) =>
        BuildDisplayList(fragments, viewportCssPx, selection, null);

    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets) => BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, null);

    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers) =>
        BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, layers, null);

    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights) =>
        Build(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights, backgrounds: true);

    public DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights, bool scrollLayers)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        if (!scrollLayers)
        {
            return Build(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights, backgrounds: true);
        }

        // The document of the tree (its root's node), so the decision holds over its layouts and restyles.
        var document = (object?)fragments.Root.Node ?? fragments;
        var mayFallBack = MayNeedPaintWithoutScrollLayers(fragments.Root, false, false);
        if (!mayFallBack)
        {
            Unscrollable.Remove(document);
        }
        else if (Unscrollable.TryGetValue(document, out _))
        {
            // The document fell back before and still holds what can make it fall back: painted once, without scroll layers.
            return Build(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights, backgrounds: true);
        }

        var plan = new ScrollPlan();
        var list = Build(fragments, new Rect(0, 0, viewportCssPx.Width, viewportCssPx.Height), selection, null, layers, highlights,
            backgrounds: true, plan);
        if (!plan.Supported)
        {
            // Something on the page moves against its content when it scrolls: painted again without scroll layers. This
            // happens once until a tree of the document comes without anything that can make it fall back.
            Unscrollable.AddOrUpdate(document, plan);
            return Build(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights, backgrounds: true);
        }

        if (plan.ScrollsAnEllipsis(scrollOffsets))
        {
            // A cut line's container is scrolled sideways (#1607): this frame is painted without scroll layers, the next
            // with them again once it is back at 0.
            return Build(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights, backgrounds: true);
        }

        return plan.Apply(list, new Point(viewportCssPx.X, viewportCssPx.Y), scrollOffsets);
    }

    // The documents whose last paint with scroll layers fell back (#1343).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ScrollPlan> Unscrollable = new();

    // True when the paint of the fragment can mark a scroll plan unsupported: a sound over-approximation of every
    // ScrollPlan.Unsupported in the paint (a cheap walk without painting). A fixed background (any fragment's style), a 3D
    // rendering context, a float inside a scroll container, a fixed box inside a scroll container, a sticky or a fixed box,
    // an outline on or inside a scroll container, a fixed or a sticky box, and a nested document.
    private static bool MayNeedPaintWithoutScrollLayers(Fragment fragment, bool inScroller, bool inFixedOrSticky)
    {
        var style = fragment switch
        {
            BoxFragment box => box.Style,
            TextFragment text => text.Style,
            ImageFragment image => image.Style,
            MediaFragment media => media.Style,
            _ => null,
        };
        if (fragment is FrameFragment)
        {
            return true;
        }

        if (style is not null)
        {
            var fixedOrSticky = style.Position is Position.Fixed or Position.Sticky;
            if (style.BackgroundLayers.Any(layer => layer.Attachment == BackgroundAttachment.Fixed)
                || (style.OutlineStyle != OutlineStyle.None && (inScroller || inFixedOrSticky || fixedOrSticky
                    || fragment is BoxFragment { IsScrollContainer: true })))
            {
                return true;
            }

            if (fragment is BoxFragment box)
            {
                if (Transforms.Preserves3D(box) || (style.Float != Float.None && inScroller)
                    || (style.Position == Position.Fixed && (inScroller || inFixedOrSticky)))
                {
                    return true;
                }

                inScroller |= box.IsScrollContainer;
                inFixedOrSticky |= fixedOrSticky;
            }
        }

        var children = fragment switch
        {
            BoxFragment box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (MayNeedPaintWithoutScrollLayers(child, inScroller, inFixedOrSticky))
            {
                return true;
            }
        }

        return false;
    }

    public DisplayList? UpdateScroll(DisplayList previous, Point scroll, IReadOnlyDictionary<Node, Point>? scrollOffsets)
    {
        ArgumentNullException.ThrowIfNull(previous);
        // A scrolled container with a line cut by text-overflow: ellipsis needs a new paint (#1607): null, as without a plan.
        return ScrollPlan.Of(previous) is { } plan && !plan.ScrollsAnEllipsis(scrollOffsets) ? plan.Apply(previous, scroll, scrollOffsets) : null;
    }

    public DisplayList BuildPrintDisplayList(FragmentTree fragments, in Rect viewportCssPx, bool backgrounds) =>
        Build(fragments, viewportCssPx, null, null, null, null, backgrounds);

    /// <summary>How many times this thread painted a fragment tree into a list; a test hook of the scroll layer tests (#1343).</summary>
    [ThreadStatic]
    internal static int PaintPasses;

    // With a plan (scroll layers, #1343) the viewport must be at scroll position 0 and there must be no scroll offsets: the
    // document is painted unscrolled into the root scroll layer, and every scroll becomes a shift of the plan.
    private static DisplayList Build(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights, bool backgrounds, ScrollPlan? plan = null)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        PaintPasses++;
        var builder = new Builder(new Rect(0, 0, viewportCssPx.Width, viewportCssPx.Height), selection is { IsCollapsed: false } ? selection : null,
            scrollOffsets, layers is { Count: > 0 } ? layers : null, highlights is { Count: > 0 } ? highlights : null, plan) { PaintBackgrounds = backgrounds };
        var root = fragments.Root;
        var rootElement = root.Children.OfType<BoxFragment>().FirstOrDefault(child => child.Node is Element { ParentNode: Document });
        // The canvas background (CSS Backgrounds 3, §2.11.2; #1332): the root element's background colour covers the whole
        // canvas, so the viewport too where the document is shorter than it; the root element's box does not paint it again.
        if (backgrounds && rootElement is { Style.BackgroundColor.A: > 0 })
        {
            builder.CanvasColorOwner = rootElement;
            builder.Items.Add(new FillRect(new Rect(0, 0, viewportCssPx.Width, viewportCssPx.Height), rootElement.Style.BackgroundColor));
        }

        var origin = new Point(root.Offset.X - viewportCssPx.X, root.Offset.Y - viewportCssPx.Y);

        // The canvas's image layers (#1606): the root element's, or the body's when the root element has no background
        // (HTML), painted under everything as the colour is, positioned in the root element's box and untouched by the
        // transforms and clips of the root and the body (as Chrome); their own boxes do not paint them again.
        if (backgrounds && rootElement is not null && CanvasImageOwner(rootElement) is { } canvasOwner)
        {
            // The body's whole background goes to the canvas: its colour too, under its image layers.
            if (canvasOwner != rootElement && canvasOwner.Style.BackgroundColor.A > 0)
            {
                builder.CanvasColorOwner = canvasOwner;
                builder.Items.Add(new FillRect(new Rect(0, 0, viewportCssPx.Width, viewportCssPx.Height), canvasOwner.Style.BackgroundColor));
            }

            builder.CanvasImageOwner = canvasOwner;
            builder.PaintCanvasImages(canvasOwner, rootElement,
                new Point(origin.X + rootElement.Offset.X, origin.Y + rootElement.Offset.Y));
        }
        if (plan is not null)
        {
            builder.EnterShift(ScrollPlan.Page);
        }

        builder.PaintStackingContext(root, origin, [], new Point(viewportCssPx.X, viewportCssPx.Y),
            new Rect(0, 0, viewportCssPx.Width, viewportCssPx.Height));
        if (plan is not null)
        {
            builder.LeaveShift();
        }

        var size = new Size(viewportCssPx.Width, viewportCssPx.Height);
        if (builder.SharedLayers.Count == 0)
        {
            return new DisplayList(builder.Items, size) { Layers = builder.Layers };
        }

        // An element with more than one stacking context fragment (a table: its wrapper and its grid) cannot be moved by one
        // layer's properties: its layer is drawn inline again, as without layers, and every change of it paints.
        var inline = builder.Layers.Where(layer => builder.SharedLayers.Contains(layer.Id)).ToDictionary(layer => layer.Id);
        return new DisplayList(Inline(builder.Items, inline), size)
        {
            Layers = [.. builder.Layers.Where(layer => !inline.ContainsKey(layer.Id)).Select(layer => layer with { Items = Inline(layer.Items, inline) })],
        };
    }

    // The box whose background image layers are the canvas's: the root element's, else the body's if the root element has
    // no background at all; null without image layers, and for a root element with a filter, which filters the canvas too:
    // its box paints them then, inside the filter.
    private static BoxFragment? CanvasImageOwner(BoxFragment rootElement)
    {
        var style = rootElement.Style;
        if (style.Filter.Count > 0)
        {
            return null;
        }

        var owner = style.BackgroundColor.A == 0 && style.BackgroundLayers.All(layer => layer.Image is null)
            ? rootElement.Children.OfType<BoxFragment>().FirstOrDefault(child => child.Node is Element { IsHtml: true, LocalName: HtmlNames.Body })
            : rootElement;
        return owner is not null && owner.Style.BackgroundLayers.Any(layer => layer.Image is not null) ? owner : null;
    }

    // The items with the DrawLayer of each of the given layers replaced by its items around its transform and opacity, the
    // items PaintStackingContext emits without a layer.
    private static List<DisplayItem> Inline(IReadOnlyList<DisplayItem> items, Dictionary<LayerId, CompositorLayer> layers)
    {
        var result = new List<DisplayItem>(items.Count);
        foreach (var item in items)
        {
            if (item is not DrawLayer draw || !layers.TryGetValue(draw.Layer, out var layer))
            {
                result.Add(item);
                continue;
            }

            if (layer.Transform3D is { } matrix3D)
            {
                result.Add(new PushTransform3D(matrix3D));
            }
            else if (layer.Transform is { } matrix)
            {
                result.Add(new PushTransform(matrix));
            }

            if (layer.Backdrop is { } backdrop)
            {
                result.Add(backdrop);
            }

            var groups = Groups(layer.BlendMode, layer.Opacity, layer.Filter, layer.Isolated);
            result.AddRange(groups);
            result.AddRange(Inline(layer.Items, layers));
            result.AddRange(Pops(groups));
            if (layer.Transform3D is not null || layer.Transform is not null)
            {
                result.Add(new PopTransform());
            }
        }

        return result;
    }

    /// <summary>
    /// The groups of a stacking context, outermost first (#1238): its blend mode, its opacity, its filter (applied first,
    /// so opacity and blending take the filtered result), or an isolated group when <paramref name="isolated"/> and there
    /// is none of them.
    /// </summary>
    internal static List<DisplayItem> Groups(PaintBlendMode blend, float opacity, IReadOnlyList<FilterOperation> filters, bool isolated)
    {
        var groups = new List<DisplayItem>(3);
        if (blend != PaintBlendMode.Normal)
        {
            groups.Add(new PushBlend(blend));
        }

        if (opacity < 1)
        {
            groups.Add(new PushOpacity(opacity));
        }

        if (filters.Count > 0)
        {
            groups.Add(new PushFilter(filters));
        }

        if (isolated && groups.Count == 0)
        {
            groups.Add(new PushBlend(PaintBlendMode.Normal));
        }

        return groups;
    }

    /// <summary>The pops of <paramref name="groups"/>, innermost first.</summary>
    internal static IEnumerable<DisplayItem> Pops(List<DisplayItem> groups)
    {
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            yield return groups[i] switch
            {
                PushBlend => new PopBlend(),
                PushOpacity => new PopOpacity(),
                _ => new PopFilter(),
            };
        }
    }

    public DisplayList? UpdateLayers(DisplayList previous, IReadOnlyDictionary<LayerId, ComputedStyle> styles)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(styles);
        var layers = previous.Layers.ToArray();
        var updated = 0;
        for (var i = 0; i < layers.Length; i++)
        {
            if (!styles.TryGetValue(layers[i].Id, out var style))
            {
                continue;
            }

            // The properties as PaintStackingContext computes them; a change that adds or removes the transform, the opacity
            // or the filter group changes the painted items (and maybe the stacking), so it needs a new paint.
            var layer = layers[i];
            var transform = Transforms.Of(style, layer.Bounds);
            var opacity = Math.Clamp(style.Opacity, 0, 1);
            var filter = Effects.Filters(style.Filter);
            if (transform.HasValue != (layer.Transform.HasValue || layer.Transform3D.HasValue) || opacity < 1 != layer.Opacity < 1
                || filter.Count > 0 != layer.Filter.Count > 0
                || style.TransformStyle == TransformStyle.Preserve3D || style.BackfaceVisibility == BackfaceVisibility.Hidden)
            {
                return null;
            }

            layers[i] = layer with
            {
                Transform = transform is { Is2D: true } flat ? flat.ToMatrix2D() : null,
                Transform3D = transform is { Is2D: false } deep ? deep : null,
                Opacity = opacity,
                Filter = filter,
            };
            updated++;
        }

        // The scroll layers stay as they are, so the list can still scroll without a paint (#1343).
        return updated == styles.Count ? ScrollPlan.Keep(previous, previous with { Layers = layers }) : null;
    }

    /// <summary>How a stacking context paints in a 3D rendering context: not as a plane, as its own plane, as an entry's plane.</summary>
    private enum Plane { None, Own, Entry }

    /// <summary>A text decoration propagated from a decorating box to the text inside it.</summary>
    internal readonly record struct Decoration(TextDecorationLine Line, Color Color, LineStyle Style);

    /// <summary>A float painted in step 4, with the clips and decorations in effect where it sits in the tree.</summary>
    private sealed record Deferred(BoxFragment Box, Point Position, PushClip[] Clips, Decoration[] Decorations);

    /// <summary>
    /// An outline painted at the end of its stacking context, with the clips in effect where its box sits (relative to that
    /// stacking context).
    /// </summary>
    private sealed record Outline(ComputedStyle Style, Rect BorderBox, CornerRadii Radii, PushClip[] Clips);

    /// <summary>The track colour of the scrollbars of scroll containers.</summary>
    internal static readonly Color ScrollbarTrack = new(0xF0, 0xF0, 0xF0, 0xFF);

    /// <summary>The thumb colour of the scrollbars of scroll containers.</summary>
    internal static readonly Color ScrollbarThumb = new(0x8A, 0x8A, 0x8A, 0xFF);

    /// <summary>The width of <c>outline-style: auto</c>.</summary>
    internal const float FocusRingWidth = 2;

    /// <summary>The colour of <c>outline-style: auto</c>.</summary>
    internal static readonly Color FocusRingColor = new(0, 95, 204, 255);

    private sealed class Builder(Rect viewport, TextRange? selection, IReadOnlyDictionary<Node, Point>? offsets,
        IReadOnlyDictionary<Node, LayerId>? layerIds = null, IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights = null,
        ScrollPlan? plan = null)
    {
        // Scroll layers (#1343): the shifts open around the items being painted, the lists and layers they interrupted, the
        // number of shifts open where the current stacking context and the current flow started, and the last layer id.
        private readonly List<int> _chain = [];
        private readonly Stack<(List<DisplayItem> Items, LayerId Id, int Key)> _shifts = new();
        private int _contextChain;
        private int _flowChain;
        private int _lastScrollLayer;

        /// <summary>False for a printed page without background graphics (#1301): no background colours and images.</summary>
        public bool PaintBackgrounds { get; init; } = true;

        /// <summary>The box whose background colour the canvas painted already (#1332): the root element's, or the body's with its image layers (#1606); null if none.</summary>
        public BoxFragment? CanvasColorOwner { get; set; }

        /// <summary>The box whose background image layers the canvas painted already (#1606): the root element's or the body's.</summary>
        public BoxFragment? CanvasImageOwner { get; set; }

        /// <summary>
        /// The canvas's image layers (#1606): <paramref name="owner"/>'s layers over the whole viewport, positioned in the root
        /// element's box at <paramref name="position"/>. Scroll layers cannot hold them: they move with the page.
        /// </summary>
        public void PaintCanvasImages(BoxFragment owner, BoxFragment rootElement, Point position)
        {
            plan?.Unsupported();
            PaintBackground(owner.Style, owner.Background, new Rect(position.X, position.Y, rootElement.Size.Width, rootElement.Size.Height),
                rootElement.Border, rootElement.Padding, default, null, position, canvas: true);
        }

        private List<PushClip> _clips = [];

        // The stacking context being painted with its perspective, which its child boxes take into their transforms.
        private (BoxFragment Box, Matrix3D Matrix)? _perspective;

        // The outlines of the stacking context being painted; null until the root stacking context starts.
        private List<Outline>? _outlines;

        // The clips around the atomically painted box being painted, relative to the stacking context that owns _outlines.
        private PushClip[] _outerClips = [];

        public List<DisplayItem> Items { get; private set; } = [];

        /// <summary>The compositor layers painted so far (#1201).</summary>
        public List<CompositorLayer> Layers { get; } = [];

        /// <summary>The layers whose element has another stacking context fragment, painted inline (a table's grid in its wrapper).</summary>
        public HashSet<LayerId> SharedLayers { get; } = [];

        private readonly HashSet<LayerId> _usedLayers = [];

        // The focused text control whose decorations were painted last; its text follows them.
        private FormControlPainter.FocusedField? _field;

        /// <summary>
        /// Starts a scroll layer of the shift <paramref name="key"/> (#1343): a <see cref="DrawLayer"/> takes its place, and the
        /// items until <see cref="LeaveShift"/> go into the layer. Its ids count down from -1, below Core's layer ids.
        /// </summary>
        public void EnterShift(int key)
        {
            var id = new LayerId(--_lastScrollLayer);
            Items.Add(new DrawLayer(id));
            _shifts.Push((Items, id, key));
            _chain.Add(key);
            Items = [];
        }

        /// <summary>Ends the scroll layer <see cref="EnterShift"/> started last.</summary>
        public void LeaveShift()
        {
            var (outer, id, key) = _shifts.Pop();
            Layers.Add(new CompositorLayer(id, Items));
            plan!.Layers[id] = key;
            _chain.RemoveAt(_chain.Count - 1);
            Items = outer;
        }

        // The content of a scroll container goes into a scroll layer of its own; true if one was started.
        private bool EnterScroller(BoxFragment box)
        {
            if (plan is null || !box.IsScrollContainer)
            {
                return false;
            }

            EnterShift(plan.Container(box));
            return true;
        }

        /// <summary>
        /// Paints a stacking context and its layers; <paramref name="position"/> is its border box origin in viewport space,
        /// <paramref name="scroll"/> the scroll position that moves the fixed boxes inside it, <paramref name="view"/> the
        /// scrollport its sticky boxes stick to (viewport space).
        /// </summary>
        public void PaintStackingContext(BoxFragment box, Point position, Decoration[] decorations, Point? scroll, Rect view,
            Plane plane = Plane.None, int[]? viewChain = null)
        {
            var borderBox = new Rect(position.X, position.Y, box.Size.Width, box.Size.Height);
            var transform = plane == Plane.None ? Transforms.Of(box, borderBox) : null;
            var opacity = Math.Clamp(box.Style.Opacity, 0, 1);
            var filter = Effects.Filters(box.Style.Filter);
            var blend = Effects.Blend(box.Style.MixBlendMode);
            var backdrop = box.Style.BackdropFilter.Count > 0
                ? new DrawBackdrop(borderBox, Radii(box.Style, box.Size), Effects.Filters(box.Style.BackdropFilter))
                : null;
            var inner = WithOwnDecoration(decorations, box.Style);

            // The own plane of a preserve-3d box in its 3D rendering context: its stacking entries are planes of their own.
            var layers = plane == Plane.Own
                ? new StackingLayers([], [], [])
                : StackingContexts.Collect(box, position, inner, scroll, offsets, view, plan, plan is null ? null : [.. _chain], viewChain);

            // An isolated group (Compositing and Blending 1, §3.2): every stacking context with a blended child, and isolation:
            // isolate. The root stacking context (painted before any outline list exists) is the root group already.
            var isolated = _outlines is not null
                && (box.Style.Isolation == Isolation.Isolate
                    || ((IEnumerable<StackingEntry>)[.. layers.Negative, .. layers.Zero, .. layers.Positive])
                        .Any(entry => entry.IsStackingContext && entry.Box.Style.MixBlendMode != BlendMode.Normal));

            // The perspective of the parent box is part of a child's transform (CSS Transforms 2, §6).
            var inPerspective = false;
            if (plane == Plane.None && _perspective is { } parent && Transforms.IsChild(parent.Box, box))
            {
                transform = Matrix3D.Then(transform ?? Matrix3D.Identity, parent.Matrix);
                inPerspective = true;
            }

            // backface-visibility: hidden leaves out a box whose back faces the viewer, also outside a 3D rendering context
            // (its own transform and its parent's perspective).
            if (plane == Plane.None && Transforms.HidesBackFace(box, transform))
            {
                return;
            }

            // A 3D rendering context: its planes are drawn back to front, each through its accumulated matrix.
            if (plane == Plane.None && Transforms.Preserves3D(box))
            {
                // Its planes' matrices and sticky boxes are not shifts of scroll layers.
                plan?.Unsupported();
                Paint3DContext(box, position, decorations, scroll, view, transform ?? Matrix3D.Identity);
                return;
            }

            // A layer of its own: its items go into the layer, its transform and opacity become the layer's properties, and
            // the compositor draws them around its items in the place of the DrawLayer. A box in its parent's perspective or
            // in a 3D rendering context paints inline: its matrix depends on more than its own style. So does a box with a hidden
            // back face, which a new transform can hide or show.
            var layer = plane == Plane.None && !inPerspective && box.Style.BackfaceVisibility != BackfaceVisibility.Hidden && layerIds is not null && box.Box is not InlineBox && box.Node is { } node
                && layerIds.TryGetValue(node, out var id)
                ? id
                : (LayerId?)null;
            if (layer is { } taken && !_usedLayers.Add(taken))
            {
                // The element's second stacking context fragment (inside the first): painted inline, the first one too.
                SharedLayers.Add(taken);
                layer = null;
            }
            var outerItems = Items;
            List<DisplayItem> groups = [];
            List<DisplayItem> filterGroups = [];
            if (layer is not null)
            {
                Items = [];
            }
            else
            {
                if (transform is { } matrix)
                {
                    PushMatrix(matrix);
                }

                if (backdrop is not null)
                {
                    Items.Add(backdrop);
                }

                groups = Groups(blend, opacity, filter, isolated);
                var filterAt = groups.FindIndex(group => group is PushFilter);
                if (filterAt >= 0)
                {
                    filterGroups = groups[filterAt..];
                    groups = groups[..filterAt];
                }

                Items.AddRange(groups);
            }

            // clip-path and mask apply to the whole stacking context: after its filter, before its opacity and blending
            // (Filter Effects 1, §2; CSS Masking 1, §1.1), so a blurred box is clipped as well.
            var clipPath = ClipPaths.Of(box, borderBox);
            if (clipPath is not null)
            {
                Items.Add(new PushPathClip(clipPath));
            }

            var mask = box.Style.HasMask ? Mask(box, borderBox) : null;
            if (mask is not null)
            {
                Items.Add(mask);
            }

            Items.AddRange(filterGroups);

            var savedClips = _clips;
            var savedOutlines = _outlines;
            var savedOuterClips = _outerClips;
            var savedPerspective = _perspective;
            var savedContextChain = _contextChain;
            _contextChain = _chain.Count;
            _clips = [];
            _outlines = [];
            _outerClips = [];
            _perspective = TransformMatrices.PerspectiveOf(box.Style, borderBox) is { } perspective ? (box, perspective) : null;

            PaintBoxDecorations(box, position);
            PaintScrollbars(box, position);
            PaintEntries(layers.Negative);
            PaintFlow(box, position, inner);
            PaintEntries(layers.Zero);
            PaintEntries(layers.Positive);

            foreach (var outline in _outlines)
            {
                Items.AddRange(outline.Clips);
                PaintOutline(outline.Style, outline.BorderBox, outline.Radii);
                for (var i = 0; i < outline.Clips.Length; i++)
                {
                    Items.Add(new PopClip());
                }
            }

            _clips = savedClips;
            _outlines = savedOutlines;
            _outerClips = savedOuterClips;
            _contextChain = savedContextChain;
            Items.AddRange(Pops(filterGroups));
            if (mask is not null)
            {
                Items.Add(new PopMask());
            }

            if (clipPath is not null)
            {
                Items.Add(new PopClip());
            }

            _perspective = savedPerspective;
            if (layer is { } layerId)
            {
                Layers.Add(new CompositorLayer(layerId, Items)
                {
                    Bounds = borderBox,
                    Transform = transform is { Is2D: true } flat ? flat.ToMatrix2D() : null,
                    Transform3D = transform is { Is2D: false } deep ? deep : null,
                    Opacity = opacity,
                    Filter = filter,
                    BlendMode = blend,
                    Backdrop = backdrop,
                    Isolated = isolated,
                });
                Items = outerItems;
                Items.Add(new DrawLayer(layerId));
                return;
            }

            Items.AddRange(Pops(groups));
            if (transform is not null)
            {
                Items.Add(new PopTransform());
            }
        }

        /// <summary>A transform: the 2D item where the matrix is affine, the 3D one otherwise.</summary>
        private void PushMatrix(Matrix3D matrix) =>
            Items.Add(matrix.Is2D ? new PushTransform(matrix.ToMatrix2D()) : new PushTransform3D(matrix));

        /// <summary>
        /// Paints the 3D rendering context of the preserve-3d box <paramref name="box"/> whose accumulated matrix is
        /// <paramref name="matrix"/>: its planes back to front by the depth of their centres (no plane splitting), each through
        /// its own accumulated matrix; a plane with backface-visibility: hidden is left out where its back faces the viewer.
        /// </summary>
        private void Paint3DContext(BoxFragment box, Point position, Decoration[] decorations, Point? scroll, Rect view, Matrix3D matrix)
        {
            var planes = new List<Plane3D>();
            StackingContexts.CollectPlanes(box, position, decorations, null, scroll, offsets, view, matrix, planes);
            var savedPerspective = _perspective;
            _perspective = null;
            foreach (var plane in StackingContexts.BackToFront(planes))
            {
                if (Transforms.HidesBackFace(plane.Box, plane.Matrix))
                {
                    continue;
                }

                PushMatrix(plane.Matrix);
                if (plane.Own)
                {
                    PaintStackingContext(plane.Box, plane.Position, plane.Decorations, plane.Entry?.Scroll ?? scroll, plane.Entry?.View ?? view,
                        Plane.Own);
                }
                else if (plane.Entry!.IsStackingContext)
                {
                    PaintStackingContext(plane.Box, plane.Position, plane.Decorations, plane.Entry.Scroll, plane.Entry.View, Plane.Entry);
                }
                else
                {
                    PaintPseudoStackingContext(plane.Box, plane.Position, plane.Decorations, []);
                }

                Items.Add(new PopTransform());
            }

            _perspective = savedPerspective;
        }

        /// <summary>
        /// Paints a box atomically as if it created a stacking context (a positioned box with z-index auto, a float, an atomic
        /// inline); its positioned descendants and stacking contexts are painted by the enclosing stacking context.
        /// <paramref name="outerClips"/> are the clips around it within that stacking context (for its outlines).
        /// </summary>
        private void PaintPseudoStackingContext(BoxFragment box, Point position, Decoration[] decorations, PushClip[] outerClips)
        {
            var savedClips = _clips;
            var savedOuterClips = _outerClips;
            _clips = [];
            _outerClips = outerClips;
            PaintBoxDecorations(box, position);
            PaintScrollbars(box, position);
            PaintFlow(box, position, WithOwnDecoration(decorations, box.Style));
            _clips = savedClips;
            _outerClips = savedOuterClips;
        }

        private void PaintEntries(IReadOnlyList<StackingEntry> entries)
        {
            foreach (var entry in entries)
            {
                // With scroll layers the clips come interleaved with the shifts that move the entry.
                IReadOnlyList<object> steps = plan is null ? entry.Clips : entry.Steps;
                foreach (var step in steps)
                {
                    if (step is PushClip clip)
                    {
                        Items.Add(clip);
                    }
                    else
                    {
                        EnterShift((int)step);
                    }
                }

                if (entry.IsStackingContext)
                {
                    PaintStackingContext(entry.Box, entry.Position, entry.Decorations, entry.Scroll, entry.View, viewChain: entry.ViewChain);
                }
                else
                {
                    PaintPseudoStackingContext(entry.Box, entry.Position, entry.Decorations, entry.Clips);
                }

                for (var i = steps.Count - 1; i >= 0; i--)
                {
                    if (steps[i] is PushClip)
                    {
                        Items.Add(new PopClip());
                    }
                    else
                    {
                        LeaveShift();
                    }
                }
            }
        }

        /// <summary>Steps 3 to 5: block backgrounds, floats and inline content of the normal flow inside <paramref name="box"/>.</summary>
        private void PaintFlow(BoxFragment box, Point position, Decoration[] decorations)
        {
            var savedClips = _clips;
            var savedFlowChain = _flowChain;
            _flowChain = _chain.Count;
            _clips = [];
            var floats = new List<Deferred>();

            PushOverflowClip(box, position);
            var scrolled = EnterScroller(box);
            PaintBlockBackgrounds(box, StackingContexts.Scrolled(box, position, offsets), floats, decorations);
            if (scrolled)
            {
                LeaveShift();
            }

            PopOverflowClip(box);
            foreach (var entry in floats)
            {
                Items.AddRange(entry.Clips);
                PaintPseudoStackingContext(entry.Box, entry.Position, entry.Decorations, [.. _outerClips, .. entry.Clips]);
                for (var i = 0; i < entry.Clips.Length; i++)
                {
                    Items.Add(new PopClip());
                }
            }

            PushOverflowClip(box, position);
            scrolled = EnterScroller(box);
            PaintForeground(box, StackingContexts.Scrolled(box, position, offsets), decorations);
            if (scrolled)
            {
                LeaveShift();
            }

            PopOverflowClip(box);
            _clips = savedClips;
            _flowChain = savedFlowChain;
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

                var position = PositionOf(box, parentPosition);
                switch (StackingContexts.Classify(box, parent))
                {
                    case StackingKind.Float:
                        // Text decorations do not propagate into floats (CSS Text Decoration 3 §2.1). A float inside a scroll
                        // container is painted after its scroll layer ended: no shift moves it.
                        if (_chain.Count != _flowChain)
                        {
                            plan?.Unsupported();
                        }

                        floats.Add(new Deferred(box, position, [.. _clips], []));
                        continue;
                    case StackingKind.Positioned or StackingKind.StackingContext:
                        continue;
                }

                PaintBoxDecorations(box, position);
                PaintScrollbars(box, position);
                PushOverflowClip(box, position);
                var scrolled = EnterScroller(box);
                PaintBlockBackgrounds(box, StackingContexts.Scrolled(box, position, offsets), floats, WithOwnDecoration(decorations, box.Style));
                if (scrolled)
                {
                    LeaveShift();
                }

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

                        var position = PositionOf(box, parentPosition);
                        PushOverflowClip(box, position);
                        var scrolled = EnterScroller(box);
                        PaintForeground(box, StackingContexts.Scrolled(box, position, offsets), WithOwnDecoration(decorations, box.Style));
                        if (scrolled)
                        {
                            LeaveShift();
                        }

                        PopOverflowClip(box);
                        break;
                    case LineFragment line:
                        var linePosition = Add(parentPosition, line.Offset);
                        foreach (var item in VisibleChildren(parent, line))
                        {
                            PaintInline(item, linePosition, decorations);
                        }

                        break;
                    default:
                        PaintInline(child, parentPosition, decorations);
                        break;
                }
            }
        }

        // A line cut by text-overflow: ellipsis in a scrolled container is cut again at the end of its visible part (CSS
        // Overflow 4, 4.1; #1607): scrolled to its end, the line shows its whole text. A focused text control shows its whole
        // line, as in Chrome, so its caret and selection can reach every character. With scroll layers the container is at 0
        // here; the plan notes it, so a sideways scroll paints again (ScrollPlan.ScrollsAnEllipsis).
        private IReadOnlyList<Fragment> VisibleChildren(BoxFragment parent, LineFragment line)
        {
            if (line is not { Unellipsized: { } full, Ellipsis: { } ellipsis } || !parent.IsScrollContainer || parent.Node is not { } node)
            {
                return line.Children;
            }

            if (node is Element { State: var state } && state.HasFlag(ElementState.Focus)
                && FormControls.KindOf((Element)node) is FormControlKind.TextField or FormControlKind.TextArea)
            {
                return full.Children;
            }

            plan?.Ellipsis(node);
            var scrollX = offsets is not null && offsets.TryGetValue(node, out var offset) ? offset.X : 0;
            return scrollX == 0 ? line.Children : InlineFormattingContext.EllipsizeAt(full, ellipsis, scrollX + line.Size.Width).Children;
        }

        private void PaintInline(Fragment fragment, Point parentPosition, Decoration[] decorations)
        {
            switch (fragment)
            {
                case TextFragment text:
                    PaintText(text, Add(parentPosition, text.Offset), decorations);
                    break;
                case ImageFragment image:
                    PaintImage(image, Add(parentPosition, image.Offset));
                    break;
                case FrameFragment frame:
                    PaintFrame(frame, Add(parentPosition, frame.Offset));
                    break;
                case MediaFragment media:
                    PaintMedia(media, Add(parentPosition, media.Offset));
                    break;
                case LineFragment line:
                    foreach (var item in line.Children)
                    {
                        PaintInline(item, Add(parentPosition, line.Offset), decorations);
                    }

                    break;
                // Positioned boxes and stacking contexts are painted in a layer of their stacking context.
                case BoxFragment box when StackingContexts.Classify(box, null) is not (StackingKind.Positioned or StackingKind.StackingContext):
                    var position = PositionOf(box, parentPosition);
                    if (box.Box is InlineBox)
                    {
                        PaintBoxDecorations(box, position);
                        var inner = WithOwnDecoration(decorations, box.Style);
                        PushOverflowClip(box, position);
                        foreach (var item in box.Children)
                        {
                            PaintInline(item, position, inner);
                        }

                        PopOverflowClip(box);
                    }
                    else
                    {
                        // Atomic inline (inline-block, inline table, list marker box): painted as if it were a stacking context;
                        // decorations do not propagate into it.
                        PaintPseudoStackingContext(box, position, [], [.. _outerClips, .. _clips]);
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
            if (FormControlPainter.RenderedLegend(box) is { } legend)
            {
                PaintFieldset(box, position, borderBox, radii, legend);
                AddOutline(box.Style, borderBox, radii);
                return;
            }

            PaintShadows(box.Style, borderBox, box.Border, radii, inset: false);
            PaintBackground(box.Style, box.Background, borderBox, box.Border, box.Padding, radii, box, position);
            PaintShadows(box.Style, borderBox, box.Border, radii, inset: true);
            PaintBorder(box.Style, borderBox, box.Border, radii);
            PaintColumnRules(box, borderBox);
            FormControlPainter.PaintMarks(box, borderBox, Items);
            // A focused text control: its text is painted after its decorations, with its selection and caret.
            if (FormControlPainter.FocusedFieldOf(box, borderBox) is { } field)
            {
                _field = field;
                if (field.ShowCaret && field.FallbackCaret is { } caret)
                {
                    Items.Add(new FillRect(caret, field.CaretColor));
                }
            }

            // The caret of a focused editing host in an element without text (an empty block, #1385): at its content start.
            if (box.Node is Dom.Element caretElement && caretElement.OwnerDocument?.Editing is { CaretVisible: true } marks
                && marks.CaretNode == caretElement)
            {
                Items.Add(new FillRect(new Rect(borderBox.X + box.Border.Left + box.Padding.Left, borderBox.Y + box.Border.Top + box.Padding.Top,
                    BoxTreeBuilder.CaretWidth, box.Style.FontSize * 1.2f), box.Style.Color));
            }
            AddOutline(box.Style, borderBox, radii);
        }

        // A fieldset with a rendered legend: shadows, background and border start at the middle of the legend, and the top
        // border leaves a gap behind the legend.
        private void PaintFieldset(BoxFragment box, Point position, Rect borderBox, CornerRadii radii, BoxFragment legend)
        {
            var shift = Math.Max(0, (legend.Size.Height - box.Border.Top) / 2);
            var rect = new Rect(borderBox.X, borderBox.Y + shift, borderBox.Width, Math.Max(0, borderBox.Height - shift));
            PaintShadows(box.Style, rect, box.Border, radii, inset: false);
            PaintBackground(box.Style, box.Background, rect, box.Border, box.Padding, radii, box, position);
            PaintShadows(box.Style, rect, box.Border, radii, inset: true);
            PaintBorder(box.Style, rect, box.Border with { Top = 0 }, radii);
            var gapStart = borderBox.X + legend.Offset.X;
            var gapEnd = gapStart + legend.Size.Width;
            var top = box.Border with { Right = 0, Bottom = 0, Left = 0 };
            PaintBorder(box.Style, new Rect(rect.X, rect.Y, Math.Max(0, gapStart - rect.X), box.Border.Top), top, default);
            PaintBorder(box.Style, new Rect(gapEnd, rect.Y, Math.Max(0, rect.X + rect.Width - gapEnd), box.Border.Top), top, default);
        }

        private void AddOutline(ComputedStyle style, Rect borderBox, CornerRadii radii)
        {
            if (style.OutlineStyle != OutlineStyle.None)
            {
                // Outlines are painted at the end of the stacking context, outside the scroll layers open here.
                if (_chain.Count != _contextChain)
                {
                    plan?.Unsupported();
                }

                _outlines!.Add(new Outline(style, borderBox, radii, [.. _outerClips, .. _clips]));
            }
        }

        /// <summary>CSS UI 4, §5: the outline's inner edge is the border box grown by outline-offset; corners follow border-radius.</summary>
        private void PaintOutline(ComputedStyle style, Rect borderBox, CornerRadii radii)
        {
            var auto = style.OutlineStyle == OutlineStyle.Auto;
            var width = auto ? FocusRingWidth : style.OutlineWidth;
            if (width <= 0)
            {
                return;
            }

            var grow = style.OutlineOffset + width;
            var rect = new Rect(borderBox.X - grow, borderBox.Y - grow, borderBox.Width + 2 * grow, borderBox.Height + 2 * grow);
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            var side = auto ? new BorderSide(FocusRingColor, BorderLineStyle.Solid) : new BorderSide(style.OutlineColor, style.OutlineStyle switch
            {
                OutlineStyle.Dashed => BorderLineStyle.Dashed,
                OutlineStyle.Dotted => BorderLineStyle.Dotted,
                OutlineStyle.Double => BorderLineStyle.Double,
                OutlineStyle.Groove => BorderLineStyle.Groove,
                OutlineStyle.Ridge => BorderLineStyle.Ridge,
                OutlineStyle.Inset => BorderLineStyle.Inset,
                OutlineStyle.Outset => BorderLineStyle.Outset,
                _ => BorderLineStyle.Solid,
            });
            Items.Add(new DrawBorder(rect, new Edges(width, width, width, width), side, side, side, side, new CornerRadii(
                Grow(radii.TopLeft, grow), Grow(radii.TopRight, grow), Grow(radii.BottomRight, grow), Grow(radii.BottomLeft, grow))));
        }

        /// <summary>
        /// box-shadow (CSS Backgrounds 3, §7.1): outer shadows below the background, inset shadows above it and below the
        /// border; the first shadow is on top, so the list is painted from the last one.
        /// </summary>
        private void PaintShadows(ComputedStyle style, Rect borderBox, Edges border, CornerRadii radii, bool inset)
        {
            var shadows = style.BoxShadow;
            for (var i = shadows.Count - 1; i >= 0; i--)
            {
                var shadow = shadows[i];
                if (shadow.Inset != inset || shadow.Color.A == 0)
                {
                    continue;
                }

                var offset = new Point(shadow.OffsetX, shadow.OffsetY);
                Items.Add(inset
                    ? new DrawBoxShadow(Deflate(borderBox, border), InnerRadii(radii, border), offset, shadow.Blur, shadow.Spread, shadow.Color, true)
                    : new DrawBoxShadow(borderBox, radii, offset, shadow.Blur, shadow.Spread, shadow.Color, false));
            }
        }

        /// <summary>
        /// The background colour, then one draw per layer from the bottom (last) layer to the top (first). The colour is
        /// clipped like the bottom layer (CSS Backgrounds 3, §3.2). <paramref name="textBox"/> provides the glyphs of
        /// background-clip: text.
        /// </summary>
        private void PaintBackground(ComputedStyle style, IReadOnlyList<BackgroundImage?> images, Rect borderBox, Edges border, Edges padding,
            CornerRadii radii, BoxFragment? textBox, Point position, bool canvas = false)
        {
            if (!PaintBackgrounds)
            {
                return;
            }

            var layers = style.BackgroundLayers;
            List<DrawGlyphs>? glyphs = null;
            if (!canvas && style.BackgroundColor.A > 0 && (textBox is null || textBox != CanvasColorOwner))
            {
                var clip = layers[^1].Clip;
                if (PushLayerClip(clip, borderBox, border, padding, textBox, position, ref glyphs) is { } area)
                {
                    var areaRadii = LayerRadii(clip, radii, border, padding);
                    Items.Add(IsZero(areaRadii) || clip == BackgroundBox.Text
                        ? new FillRect(area, style.BackgroundColor)
                        : new FillRoundedRect(area, areaRadii, style.BackgroundColor));
                    if (clip == BackgroundBox.Text)
                    {
                        Items.Add(new PopClip());
                    }
                }
            }

            // The canvas painted this box's image layers already.
            if (!canvas && textBox is not null && textBox == CanvasImageOwner)
            {
                return;
            }

            for (var i = layers.Count - 1; i >= 0; i--)
            {
                var layer = layers[i];
                var image = i < images.Count ? images[i] : null;
                // An image without a complete natural size (an SVG) is sized from its ratio or the positioning area.
                if (layer.Image is null || (layer.Image is UrlImage && image is null))
                {
                    continue;
                }

                // background-origin gives the positioning area; fixed layers are positioned in the viewport.
                if (layer.Attachment == BackgroundAttachment.Fixed)
                {
                    // Positioned in the viewport: it moves against the content when the page scrolls.
                    plan?.Unsupported();
                }

                var origin = layer.Attachment == BackgroundAttachment.Fixed ? viewport : BoxOf(layer.Origin, borderBox, border, padding);
                var areaSize = new Size(origin.Width, origin.Height);
                var tileSize = image is not null ? TileSize(layer.Size, image, areaSize) : GradientTileSize(layer.Size, areaSize);
                if (tileSize.Width <= 0 || tileSize.Height <= 0)
                {
                    continue;
                }

                var tile = new Rect(
                    origin.X + layer.PositionX.Resolve(origin.Width - tileSize.Width),
                    origin.Y + layer.PositionY.Resolve(origin.Height - tileSize.Height),
                    tileSize.Width, tileSize.Height);
                var repeat = layer.Repeat switch
                {
                    BackgroundRepeat.NoRepeat => TileRepeat.None,
                    BackgroundRepeat.RepeatX => TileRepeat.X,
                    BackgroundRepeat.RepeatY => TileRepeat.Y,
                    _ => TileRepeat.Both,
                };

                var clipRadii = LayerRadii(layer.Clip, radii, border, padding);
                var rounded = layer.Clip != BackgroundBox.Text && !IsZero(clipRadii);
                if (PushLayerClip(layer.Clip, borderBox, border, padding, textBox, position, ref glyphs) is not { } paintArea)
                {
                    continue;
                }

                // A canvas layer paints the whole viewport.
                if (canvas)
                {
                    paintArea = viewport;
                }

                if (rounded)
                {
                    Items.Add(new PushClip(paintArea, clipRadii));
                }

                Items.Add(layer.Image is Gradient gradient
                    ? new DrawGradient(paintArea, tile, repeat, GradientResolver.Resolve(gradient, tileSize))
                    : new DrawImageTiled(image!.Image, paintArea, tile, repeat));
                if (rounded || layer.Clip == BackgroundBox.Text)
                {
                    Items.Add(new PopClip());
                }
            }
        }

        /// <summary>
        /// The mask layers of a box (CSS Masking 1, §7), sized and positioned like background layers in their mask-origin box and
        /// clipped to their mask-clip box. A url() image still loading or broken is a transparent black layer.
        /// </summary>
        private static PushMask Mask(BoxFragment box, Rect borderBox)
        {
            var layers = box.Style.MaskLayers;
            var images = box.Box.Mask;
            var result = new MaskLayerPaint[layers.Count];
            for (var i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                var image = i < images.Count ? images[i] : null;
                var mode = layer.Mode == MaskMode.Luminance ? MaskLayerMode.Luminance : MaskLayerMode.Alpha;
                var composite = (MaskCompositeMode)layer.Composite;
                result[i] = new MaskLayerPaint(MaskImage(layer, image, borderBox, box.Border, box.Padding), mode, composite);
            }

            return new PushMask(result);
        }

        private static DisplayItem? MaskImage(MaskLayer layer, BackgroundImage? image, Rect borderBox, Edges border, Edges padding)
        {
            if (layer.Image is null || (layer.Image is UrlImage && image is null))
            {
                return null;
            }

            var origin = BoxOf(MaskBoxOf(layer.Origin), borderBox, border, padding);
            var areaSize = new Size(origin.Width, origin.Height);
            var tileSize = image is not null ? TileSize(layer.Size, image, areaSize) : GradientTileSize(layer.Size, areaSize);
            if (tileSize.Width <= 0 || tileSize.Height <= 0)
            {
                return null;
            }

            var tile = new Rect(
                origin.X + layer.PositionX.Resolve(origin.Width - tileSize.Width),
                origin.Y + layer.PositionY.Resolve(origin.Height - tileSize.Height),
                tileSize.Width, tileSize.Height);
            var repeat = layer.Repeat switch
            {
                BackgroundRepeat.NoRepeat => TileRepeat.None,
                BackgroundRepeat.RepeatX => TileRepeat.X,
                BackgroundRepeat.RepeatY => TileRepeat.Y,
                _ => TileRepeat.Both,
            };

            // no-clip: the layer is not clipped; a large area stands for "everywhere".
            var area = layer.Clip == MaskBox.NoClip
                ? new Rect(borderBox.X - 1e5f, borderBox.Y - 1e5f, borderBox.Width + 2e5f, borderBox.Height + 2e5f)
                : BoxOf(MaskBoxOf(layer.Clip), borderBox, border, padding);
            return layer.Image is Gradient gradient
                ? new DrawGradient(area, tile, repeat, GradientResolver.Resolve(gradient, tileSize))
                : new DrawImageTiled(image!.Image, area, tile, repeat);
        }

        private static BackgroundBox MaskBoxOf(MaskBox box) => box switch
        {
            MaskBox.PaddingBox => BackgroundBox.PaddingBox,
            MaskBox.ContentBox => BackgroundBox.ContentBox,
            _ => BackgroundBox.BorderBox,
        };

        /// <summary>The painting area of a layer; for background-clip: text also pushes the glyph clip. Null if there is nothing to paint.</summary>
        private Rect? PushLayerClip(BackgroundBox clip, Rect borderBox, Edges border, Edges padding, BoxFragment? textBox,
            Point position, ref List<DrawGlyphs>? glyphs)
        {
            if (clip != BackgroundBox.Text)
            {
                return BoxOf(clip, borderBox, border, padding);
            }

            if (textBox is null)
            {
                return null;
            }

            if (glyphs is null)
            {
                glyphs = [];
                CollectGlyphs(textBox, position, glyphs);
            }

            if (glyphs.Count == 0)
            {
                return null;
            }

            Items.Add(new PushGlyphClip(glyphs));
            return borderBox;
        }

        // The column rules of a multi-column container (CSS Multicol 1, 4.2): above its border, below its content; each a
        // border line as wide as the rule, in the rule's style and color.
        private void PaintColumnRules(BoxFragment box, Rect borderBox)
        {
            var style = box.Style;
            if (box.ColumnRules.Count == 0 || !HasLine(style.ColumnRuleStyle))
            {
                return;
            }

            var side = Side(style.ColumnRuleColor, style.ColumnRuleStyle);
            foreach (var rule in box.ColumnRules)
            {
                if (rule.Width <= 0 || rule.Height <= 0)
                {
                    continue;
                }

                Items.Add(new DrawBorder(new Rect(borderBox.X + rule.X, borderBox.Y + rule.Y, rule.Width, rule.Height),
                    new Edges(0, 0, 0, rule.Width), side, side, side, side, default));
            }
        }

        private void PaintBorder(ComputedStyle style, Rect borderBox, Edges widths, CornerRadii radii)
        {
            var used = new Edges(
                HasLine(style.BorderTopStyle) ? widths.Top : 0,
                HasLine(style.BorderRightStyle) ? widths.Right : 0,
                HasLine(style.BorderBottomStyle) ? widths.Bottom : 0,
                HasLine(style.BorderLeftStyle) ? widths.Left : 0);
            if ((used.Top <= 0 && used.Right <= 0 && used.Bottom <= 0 && used.Left <= 0) || borderBox.Width <= 0)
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
            if (!text.IsInVerticalLine)
            {
                PaintTextRun(text, position, text.Size, decorations, null);
                return;
            }

            // A run of a vertical line (ticket #1294): painted in the line's own horizontal coordinates, turned clockwise into
            // the fragment; the characters text-orientation keeps upright are painted afterwards, standing in their cells.
            var style = text.Style;
            var upright = new bool[text.Text.Length];
            var anyUpright = false;
            for (var i = 0; i < upright.Length; i++)
            {
                upright[i] = VerticalOrientation.IsUpright(style, text.Text, i);
                anyUpright |= upright[i];
            }

            Items.Add(new PushTransform(new Matrix2D(0, 1, -1, 0, position.X + text.Size.Width, position.Y)));
            PaintTextRun(text, default, new Size(text.Size.Height, text.Size.Width), decorations,
                anyUpright ? cluster => (uint)cluster >= (uint)upright.Length || !upright[cluster] : null);
            Items.Add(new PopTransform());
            if (anyUpright && style.Visibility == Visibility.Visible)
            {
                PaintUprightGlyphs(text, position, upright);
            }
        }

        // The upright glyphs of a vertical run: each centred on the line's central baseline (the middle of the em box, about
        // 0.38em above the alphabetic baseline), in the cell of 1em layout gave it along the line.
        private void PaintUprightGlyphs(TextFragment text, Point position, bool[] upright)
        {
            var run = text.Glyphs;
            var central = run.SizePx * 0.38f;
            var columnCenter = text.Size.Width - (text.Baseline - central);
            var glyphs = new List<ushort>();
            var placed = new List<Point>();
            var pen = 0f;
            for (var i = 0; i < run.GlyphIds.Length; i++)
            {
                var advance = i < run.Advances.Length ? run.Advances[i] : 0;
                var cluster = i < run.Clusters.Length ? run.Clusters[i] : run.TextStart;
                if ((uint)cluster < (uint)upright.Length && upright[cluster])
                {
                    // Layout gave the glyph a cell of 1em and centred it in the cell by its horizontal offset.
                    var offset = i < run.Offsets.Length ? run.Offsets[i].X : 0;
                    glyphs.Add(run.GlyphIds[i]);
                    placed.Add(new Point(columnCenter - run.SizePx / 2 + offset, pen + advance / 2 + central));
                }

                pen += advance;
            }

            if (glyphs.Count > 0)
            {
                Items.Add(new DrawGlyphs(run.Font, run.SizePx, position, [.. glyphs], [.. placed], text.Style.Color) { Synthesis = run.Synthesis });
            }
        }

        // The glyphs of a run whose cluster passes includeCluster (all when null), its decorations, shadows and selection,
        // in a box of the given size at position.
        private void PaintTextRun(TextFragment text, Point position, Size size, Decoration[] decorations, Func<int, bool>? includeCluster)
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

            var count = run.GlyphIds.Length;
            var positions = new Point[count];
            var pen = 0f;
            for (var i = 0; i < count; i++)
            {
                var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                positions[i] = new Point(pen + offset.X, offset.Y);
                pen += i < run.Advances.Length ? run.Advances[i] : 0;
            }

            var underlineY = baseline.Y + Math.Max(1, run.SizePx / 10);
            var overlineY = position.Y + thickness / 2;
            var lineThroughY = baseline.Y - run.SizePx * 0.3f;

            // The find in page highlights (#1297) go under the selection, the shadows, the decorations and the glyphs.
            if (highlights is not null && text.Node is { } textNode && highlights.TryGetValue(textNode, out var found))
            {
                foreach (var highlight in found)
                {
                    if (text.TryGetSelectedCharacters(highlight.Range, out var matchFrom, out var matchTo))
                    {
                        var (left, right) = SelectionGeometry.SpanX(text, matchFrom, matchTo);
                        Items.Add(new FillRect(new Rect(position.X + left, position.Y, right - left, text.Size.Height),
                            highlight.Active ? ActiveFindHighlight : FindHighlight));
                    }
                }
            }

            // The selection background goes under the shadows, the decorations and the glyphs.
            var selectedColor = HighlightText;
            var field = _field is { } focused && focused.Texts.Contains(text) ? focused : null;
            (int From, int To)? selected = selection is not null && style.UserSelect != UserSelect.None
                && text.TryGetSelectedCharacters(selection, out var from, out var to) ? (from, to)
                : field is not null && FormControlPainter.TryGetSelectedCharacters(text, field.State, out var fieldFrom, out var fieldTo)
                    ? (fieldFrom, fieldTo)
                    : null;
            if (selected is { } span)
            {
                var (left, right) = SelectionGeometry.SpanX(text, span.From, span.To);
                var (background, foreground) = SelectionColors(text.Node, style.Color);
                Items.Add(new FillRect(new Rect(position.X + left, position.Y, right - left, size.Height), background));
                selectedColor = foreground;
            }

            // Text shadows of the text and its decorations below all of them, the first shadow on top (CSS Text Decoration 3, §4).
            var shadows = style.TextShadow;
            for (var i = shadows.Count - 1; i >= 0; i--)
            {
                var shadow = shadows[i];
                if (shadow.Color.A == 0)
                {
                    continue;
                }

                foreach (var decoration in all)
                {
                    if (decoration.Line.HasFlag(TextDecorationLine.Underline))
                    {
                        AddLineShadow(position.X, size.Width, underlineY, thickness, decoration, shadow);
                    }

                    if (decoration.Line.HasFlag(TextDecorationLine.Overline))
                    {
                        AddLineShadow(position.X, size.Width, overlineY, thickness, decoration, shadow);
                    }
                }

                if (count > 0)
                {
                    Items.Add(new DrawTextShadow(run.Font, run.SizePx, new Point(baseline.X + shadow.OffsetX, baseline.Y + shadow.OffsetY),
                        run.GlyphIds, positions, shadow.Color, shadow.Blur) { Synthesis = run.Synthesis });
                }

                foreach (var decoration in all)
                {
                    if (decoration.Line.HasFlag(TextDecorationLine.LineThrough))
                    {
                        AddLineShadow(position.X, size.Width, lineThroughY, thickness, decoration, shadow);
                    }
                }
            }

            // Underline and overline are painted below the text, line-through above it (CSS Text Decoration 3, §2.4).
            foreach (var decoration in all)
            {
                if (decoration.Line.HasFlag(TextDecorationLine.Underline))
                {
                    AddLine(position.X, size.Width, underlineY, thickness, decoration);
                }

                if (decoration.Line.HasFlag(TextDecorationLine.Overline))
                {
                    AddLine(position.X, size.Width, overlineY, thickness, decoration);
                }
            }

            if (count > 0)
            {
                if (selected is { From: var first, To: var last })
                {
                    AddGlyphs(run, baseline, positions, style.Color,
                        cluster => (cluster < first || cluster >= last) && includeCluster?.Invoke(cluster) != false);
                    AddGlyphs(run, baseline, positions, selectedColor,
                        cluster => cluster >= first && cluster < last && includeCluster?.Invoke(cluster) != false);
                }
                else if (includeCluster is not null)
                {
                    AddGlyphs(run, baseline, positions, style.Color, includeCluster);
                }
                else
                {
                    Items.Add(new DrawGlyphs(run.Font, run.SizePx, baseline, run.GlyphIds, positions, style.Color) { Synthesis = run.Synthesis });
                }
            }

            // The IME composition in a focused text control (#1384): a thin underline in the text colour below its characters.
            if (field is not null && FormControlPainter.TryGetCompositionCharacters(text, field.State, out var composedFrom, out var composedTo))
            {
                var (left, right) = SelectionGeometry.SpanX(text, composedFrom, composedTo);
                if (right > left)
                {
                    Items.Add(new DrawLine(new Point(position.X + left, underlineY), new Point(position.X + right, underlineY), thickness,
                        style.Color, LineStyle.Solid));
                }
            }

            // The IME composition and the caret of a focused editing host (#1385), as in a text control.
            if (text.Node is { } editedNode && editedNode.OwnerDocument?.Editing is { } editing)
            {
                if (editing.CompositionNode == editedNode && editing.CompositionEnd > editing.CompositionStart
                    && EditingIndex(text, editing.CompositionStart) is { } composedStart && EditingIndex(text, editing.CompositionEnd) is { } composedEnd
                    && composedEnd > composedStart)
                {
                    var (left, right) = SelectionGeometry.SpanX(text, composedStart, composedEnd);
                    Items.Add(new DrawLine(new Point(position.X + left, underlineY), new Point(position.X + right, underlineY), thickness,
                        style.Color, LineStyle.Solid));
                }

                if (editing.CaretVisible && editing.CaretNode == editedNode && EditingIndex(text, editing.CaretOffset) is { } caretIndex)
                {
                    var caretPen = 0f;
                    for (var g = 0; g < run.GlyphIds.Length && run.Clusters[g] < caretIndex; g++)
                    {
                        caretPen += run.Advances[g];
                    }

                    Items.Add(new FillRect(new Rect(position.X + caretPen, position.Y, BoxTreeBuilder.CaretWidth, size.Height), style.Color));
                }
            }

            // The caret of a focused text control, on top of its glyphs.
            if (field is { ShowCaret: true, CaretText: { } caretText } && caretText == text)
            {
                Items.Add(new FillRect(new Rect(position.X + field.CaretX, position.Y, BoxTreeBuilder.CaretWidth, size.Height),
                    field.CaretColor));
            }

            foreach (var decoration in all)
            {
                if (decoration.Line.HasFlag(TextDecorationLine.LineThrough))
                {
                    AddLine(position.X, size.Width, lineThroughY, thickness, decoration);
                }
            }
        }

        // The character index of a DOM offset in a text fragment's text; null if the fragment does not show it. An offset at the
        // end of a fragment that wrapped at a space belongs to the next line.
        private static int? EditingIndex(TextFragment text, int offset)
        {
            if (text.SourceOffsets.Count != text.Text.Length + 1)
            {
                return null;
            }

            var first = Math.Clamp(text.Glyphs.TextStart, 0, text.Text.Length);
            var last = Math.Clamp(text.Glyphs.TextStart + text.Glyphs.TextLength, first, text.Text.Length);
            if (offset < text.SourceOffsets[first] || offset > text.SourceOffsets[last]
                || offset == text.SourceOffsets[last] && last > first && last < text.Text.Length && text.Text[last - 1] == ' ')
            {
                return null;
            }

            var index = first;
            while (index < last && text.SourceOffsets[index] < offset)
            {
                index++;
            }

            return index;
        }

        /// <summary>
        /// The background and the text colour of selected text: the nearest ancestor element's ::selection that sets each
        /// (highlight inheritance), else the system colours Highlight and HighlightText (the text keeps its own colour when only
        /// the background is set).
        /// </summary>
        private static (Color Background, Color Foreground) SelectionColors(Node? node, Color textColor)
        {
            Color? background = null;
            Color? foreground = null;
            for (var element = node?.ParentNode as Element; element is not null && (background is null || foreground is null); element = element.ParentNode as Element)
            {
                if (ElementStyle.Of(element)?.Selection is { } selection)
                {
                    background ??= selection.BackgroundColor;
                    foreground ??= selection.Color;
                }
            }

            // A page that sets only the background keeps the text colour, as browsers do; with no ::selection the system pair applies.
            return (background ?? Highlight, foreground ?? (background is null ? HighlightText : textColor));
        }

        /// <summary>The glyph runs of the text inside a box (for background-clip: text), positioned as PaintForeground paints them.</summary>
        private static void CollectGlyphs(BoxFragment box, Point position, List<DrawGlyphs> output)
        {
            foreach (var child in box.Children)
            {
                CollectGlyphs(child, position, output);
            }
        }

        private static void CollectGlyphs(Fragment fragment, Point parentPosition, List<DrawGlyphs> output)
        {
            switch (fragment)
            {
                case TextFragment text when text.Style.Visibility == Visibility.Visible && Glyphs(text, Add(parentPosition, text.Offset)) is { } glyphs:
                    output.Add(glyphs);
                    break;
                case LineFragment line:
                    foreach (var item in line.Children)
                    {
                        CollectGlyphs(item, Add(parentPosition, line.Offset), output);
                    }

                    break;
                case BoxFragment child:
                    CollectGlyphs(child, PositionOf(child, parentPosition), output);
                    break;
            }
        }

        private static DrawGlyphs? Glyphs(TextFragment text, Point position)
        {
            var run = text.Glyphs;
            var count = run.GlyphIds.Length;
            if (count == 0)
            {
                return null;
            }

            var positions = new Point[count];
            var pen = 0f;
            for (var i = 0; i < count; i++)
            {
                var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                positions[i] = new Point(pen + offset.X, offset.Y);
                pen += i < run.Advances.Length ? run.Advances[i] : 0;
            }

            return new DrawGlyphs(run.Font, run.SizePx, new Point(position.X, position.Y + text.Baseline), run.GlyphIds, positions, text.Style.Color)
            {
                Synthesis = run.Synthesis,
            };
        }

        /// <summary>The glyphs whose cluster passes <paramref name="include"/>, in one colour; nothing if none does.</summary>
        private void AddGlyphs(GlyphRun run, Point baseline, Point[] positions, Color color, Func<int, bool> include)
        {
            var glyphs = new List<ushort>();
            var placed = new List<Point>();
            for (var i = 0; i < run.GlyphIds.Length; i++)
            {
                if (include(i < run.Clusters.Length ? run.Clusters[i] : run.TextStart))
                {
                    glyphs.Add(run.GlyphIds[i]);
                    placed.Add(positions[i]);
                }
            }

            if (glyphs.Count > 0)
            {
                Items.Add(new DrawGlyphs(run.Font, run.SizePx, baseline, [.. glyphs], [.. placed], color) { Synthesis = run.Synthesis });
            }
        }

        private void AddLine(float x, float width, float y, float thickness, Decoration decoration)
        {
            if (width > 0)
            {
                Items.Add(new DrawLine(new Point(x, y), new Point(x + width, y), thickness, decoration.Color, decoration.Style));
            }
        }

        private void AddLineShadow(float x, float width, float y, float thickness, Decoration decoration, Shadow shadow)
        {
            if (width > 0)
            {
                Items.Add(new DrawLineShadow(new Point(x + shadow.OffsetX, y + shadow.OffsetY), new Point(x + width + shadow.OffsetX, y + shadow.OffsetY),
                    thickness, shadow.Color, decoration.Style, shadow.Blur));
            }
        }

        // The nested document of an iframe: its own display list (its viewport is the content box, scrolled by the frame's
        // scroll position), moved to the content box and clipped to it.
        private void PaintFrame(FrameFragment frame, Point position)
        {
            if (frame.Style.Visibility != Visibility.Visible || frame.Size.Width <= 0 || frame.Size.Height <= 0)
            {
                return;
            }

            var scroll = frame.Content.Scroll;
            var nested = new PaintPhase().BuildDisplayList(frame.Content.Fragments,
                new Rect(scroll.X, scroll.Y, frame.Size.Width, frame.Size.Height), frame.Content.Selection, frame.Content.ScrollOffsets, null,
                frame.Content.Highlights);
            Items.Add(new PushClip(new Rect(position.X, position.Y, frame.Size.Width, frame.Size.Height), default));
            Items.Add(new PushTransform(new Matrix2D(1, 0, 0, 1, position.X, position.Y)));
            Items.AddRange(nested.Items);
            Items.Add(new PopTransform());
            Items.Add(new PopClip());
        }

        // A media element (#1202): the current frame from its external surface (object-fit resolved by layout, clipped to the
        // content box), then the engine-drawn controls (MediaControlsLayout's parts).
        private void PaintMedia(MediaFragment media, Point position)
        {
            if (media.Style.Visibility != Visibility.Visible || media.Size.Width <= 0 || media.Size.Height <= 0)
            {
                return;
            }

            var box = new Rect(position.X, position.Y, media.Size.Width, media.Size.Height);
            if (media.ShowsVideo && media.Content?.Surface is { } surface)
            {
                var fit = media.VideoRect;
                Items.Add(new PushClip(box, default));
                Items.Add(new DrawSurface(surface, new Rect(position.X + fit.X, position.Y + fit.Y, fit.Width, fit.Height))
                {
                    Protected = media.Content.Protected,
                });
                Items.Add(new PopClip());
            }

            if (media.HasControls)
            {
                PaintMediaControls(media, position);
            }

            if (media.NoticeLines.Count > 0)
            {
                PaintMediaNotice(media, position);
            }
        }

        // The notice of a media element (#1203): a dark panel with the message in white and the link, if any, in light blue
        // and underlined, each line centred, clipped to the panel.
        private void PaintMediaNotice(MediaFragment media, Point position)
        {
            var panel = Move(MediaControlsLayout.Notice(media.Size, media.IsVideo, media.NoticeLines.Count), position);
            var radius = new Size(4, 4);
            Items.Add(new PushClip(panel, default));
            Items.Add(new FillRoundedRect(panel, new CornerRadii(radius, radius, radius, radius), new Color(0, 0, 0, 200)));
            var top = panel.Y + (panel.Height - media.NoticeLines.Count * MediaControlsLayout.NoticeLineHeight) / 2;
            for (var line = 0; line < media.NoticeLines.Count; line++)
            {
                var text = media.NoticeLines[line];
                var isLink = line > 0 && media.Content?.Notice?.Link is not null;
                var color = isLink ? new Color(138, 180, 248, 255) : new Color(255, 255, 255, 255);
                var x = panel.X + Math.Max(4, (panel.Width - text.Width) / 2);
                var baseline = top + line * MediaControlsLayout.NoticeLineHeight + 2 + media.TimeLabelAscent;
                foreach (var run in text.Runs)
                {
                    var positions = new Point[run.GlyphIds.Length];
                    var pen = 0f;
                    for (var i = 0; i < positions.Length; i++)
                    {
                        var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                        positions[i] = new Point(pen + offset.X, offset.Y);
                        pen += i < run.Advances.Length ? run.Advances[i] : 0;
                    }

                    Items.Add(new DrawGlyphs(run.Font, run.SizePx, new Point(x, baseline), run.GlyphIds, positions, color)
                    {
                        Synthesis = run.Synthesis,
                    });
                    x += run.Width;
                }

                if (isLink)
                {
                    var start = panel.X + Math.Max(4, (panel.Width - text.Width) / 2);
                    Items.Add(new FillRect(new Rect(start, baseline + 2, Math.Min(text.Width, panel.Width - 8), 1), color));
                }
            }

            Items.Add(new PopClip());
        }

        private void PaintMediaControls(MediaFragment media, Point position)
        {
            var state = media.Content?.Controls ?? new MediaControlsState(true, 0, double.NaN, [], false, 1);
            var white = new Color(255, 255, 255, 255);
            var bar = MediaControlsLayout.Bar(media.Size, media.IsVideo);
            Items.Add(new PushClip(new Rect(position.X, position.Y, media.Size.Width, media.Size.Height), default));
            Items.Add(new FillRect(Move(bar, position), media.IsVideo ? new Color(0, 0, 0, 150) : new Color(48, 48, 48, 255)));
            // On an audio element a notice takes the place of the time and the timeline (MediaControlsLayout.Notice).
            var noticeReplaces = !media.IsVideo && media.NoticeLines.Count > 0;
            foreach (var (part, local) in MediaControlsLayout.Parts(media.Size, media.IsVideo))
            {
                if (noticeReplaces && part is MediaControlPart.Time or MediaControlPart.Timeline)
                {
                    continue;
                }

                var r = Move(local, position);
                var cx = r.X + r.Width / 2;
                var cy = r.Y + r.Height / 2;
                switch (part)
                {
                    case MediaControlPart.PlayPause when state.Paused:
                        // A triangle pointing right, drawn as vertical lines that shrink towards its tip.
                        for (var i = 0; i < 12; i++)
                        {
                            var half = 7 * (1 - i / 12f);
                            Items.Add(new FillRect(new Rect(cx - 5 + i, cy - half, 1, half * 2), white));
                        }

                        break;
                    case MediaControlPart.PlayPause:
                        Items.Add(new FillRect(new Rect(cx - 6, cy - 7, 4, 14), white));
                        Items.Add(new FillRect(new Rect(cx + 2, cy - 7, 4, 14), white));
                        break;
                    case MediaControlPart.Time when media.TimeLabel is { } label:
                        var x = r.X;
                        var baseline = cy - 6 + media.TimeLabelAscent;
                        foreach (var run in label.Runs)
                        {
                            var positions = new Point[run.GlyphIds.Length];
                            var pen = 0f;
                            for (var i = 0; i < positions.Length; i++)
                            {
                                var offset = i < run.Offsets.Length ? run.Offsets[i] : default;
                                positions[i] = new Point(pen + offset.X, offset.Y);
                                pen += i < run.Advances.Length ? run.Advances[i] : 0;
                            }

                            Items.Add(new DrawGlyphs(run.Font, run.SizePx, new Point(x, baseline), run.GlyphIds, positions, white)
                            {
                                Synthesis = run.Synthesis,
                            });
                            x += run.Width;
                        }

                        break;
                    case MediaControlPart.Timeline:
                        var track = new Rect(r.X, cy - 2, r.Width, 4);
                        Items.Add(new FillRect(track, new Color(255, 255, 255, 70)));
                        var duration = state.Duration;
                        if (duration > 0 && !double.IsInfinity(duration))
                        {
                            foreach (var (start, end) in state.Buffered)
                            {
                                var from = (float)Math.Clamp(start / duration, 0, 1);
                                var to = (float)Math.Clamp(end / duration, 0, 1);
                                Items.Add(new FillRect(new Rect(track.X + from * track.Width, track.Y, (to - from) * track.Width, track.Height),
                                    new Color(255, 255, 255, 130)));
                            }

                            var played = (float)Math.Clamp(state.CurrentTime / duration, 0, 1) * track.Width;
                            Items.Add(new FillRect(new Rect(track.X, track.Y, played, track.Height), white));
                            var knob = new Size(6, 6);
                            Items.Add(new FillRoundedRect(new Rect(track.X + played - 6, cy - 6, 12, 12), new CornerRadii(knob, knob, knob, knob), white));
                        }

                        break;
                    case MediaControlPart.Mute:
                        // A speaker: a small box and a cone, crossed out when muted.
                        Items.Add(new FillRect(new Rect(cx - 8, cy - 3, 4, 6), white));
                        for (var i = 0; i < 6; i++)
                        {
                            var half = 3 + i;
                            Items.Add(new FillRect(new Rect(cx - 4 + i, cy - half, 1, half * 2), white));
                        }

                        if (state.Muted || state.Volume == 0)
                        {
                            Items.Add(new DrawLine(new Point(cx + 4, cy - 5), new Point(cx + 10, cy + 5), 2, white, LineStyle.Solid));
                            Items.Add(new DrawLine(new Point(cx + 10, cy - 5), new Point(cx + 4, cy + 5), 2, white, LineStyle.Solid));
                        }

                        break;
                    case MediaControlPart.Volume:
                        var level = state.Muted ? 0 : (float)Math.Clamp(state.Volume, 0, 1);
                        Items.Add(new FillRect(new Rect(r.X, cy - 2, r.Width, 4), new Color(255, 255, 255, 70)));
                        Items.Add(new FillRect(new Rect(r.X, cy - 2, r.Width * level, 4), white));
                        break;
                    case MediaControlPart.Fullscreen:
                        // Four corners.
                        const float s = 14, t = 2, l = 5;
                        var left = cx - s / 2;
                        var top = cy - s / 2;
                        Items.Add(new FillRect(new Rect(left, top, l, t), white));
                        Items.Add(new FillRect(new Rect(left, top, t, l), white));
                        Items.Add(new FillRect(new Rect(left + s - l, top, l, t), white));
                        Items.Add(new FillRect(new Rect(left + s - t, top, t, l), white));
                        Items.Add(new FillRect(new Rect(left, top + s - t, l, t), white));
                        Items.Add(new FillRect(new Rect(left, top + s - l, t, l), white));
                        Items.Add(new FillRect(new Rect(left + s - l, top + s - t, l, t), white));
                        Items.Add(new FillRect(new Rect(left + s - t, top + s - l, t, l), white));
                        break;
                }
            }

            Items.Add(new PopClip());
        }

        private static Rect Move(Rect rect, Point by) => new(rect.X + by.X, rect.Y + by.Y, rect.Width, rect.Height);

        private void PaintImage(ImageFragment image, Point position)
        {
            var style = image.Style;
            if (style.Visibility != Visibility.Visible)
            {
                return;
            }

            // The fragment is the content box of its replaced box (LayoutDispatcher): that box's fragment paints the shadows,
            // background, border and outline over its border box; painted here again they would land on the content box (#1483).
            var content = image.ContentRect;
            if (content.Width <= 0 || content.Height <= 0)
            {
                return;
            }

            // The fragment does not carry the image's natural size, so Source stays empty: the backend reads an empty
            // Source as "the whole image" (object-fit is already resolved into ContentRect by layout).
            var destination = new Rect(position.X + content.X, position.Y + content.Y, content.Width, content.Height);

            // object-fit cover/none and object-position can move the image past its box: replaced content is clipped there.
            var overflows = content.X < 0 || content.Y < 0 || content.X + content.Width > image.Size.Width
                || content.Y + content.Height > image.Size.Height;
            if (overflows)
            {
                Items.Add(new PushClip(new Rect(position.X, position.Y, image.Size.Width, image.Size.Height), default));
            }

            Items.Add(new DrawImage(image.Image, new Rect(0, 0, 0, 0), destination, ImageSampling.Smooth));
            if (overflows)
            {
                Items.Add(new PopClip());
            }
        }

        // The thin scrollbars of an overflow auto or scroll container, inside its border box over the gutter: a light track and a
        // rounded grey thumb, like the viewport scrollbar of the Avalonia WebView. Painted right after the box's background and
        // border (the content is clipped to the scrollport, which leaves the bars out), so later siblings cover them.
        private void PaintScrollbars(BoxFragment box, Point position)
        {
            if (!box.IsScrollContainer || box.Style.Visibility != Visibility.Visible || (box.VerticalScrollbarWidth <= 0 && box.HorizontalScrollbarHeight <= 0))
            {
                return;
            }

            var offset = box.Node is { } node && offsets is not null && offsets.TryGetValue(node, out var o) ? o : default;
            PaintScrollbar(Scrollbars.VerticalTrack(box), Scrollbars.VerticalThumb(box, offset.Y), position, box, vertical: true);
            PaintScrollbar(Scrollbars.HorizontalTrack(box), Scrollbars.HorizontalThumb(box, offset.X), position, box, vertical: false);
        }

        // With scroll layers the thumb is painted at offset 0 in a layer of its own, which the scroll offset moves along the track.
        private void PaintScrollbar(Rect? track, Rect? thumb, Point position, BoxFragment box, bool vertical)
        {
            if (track is not { } t)
            {
                return;
            }

            Items.Add(new FillRect(new Rect(position.X + t.X, position.Y + t.Y, t.Width, t.Height), ScrollbarTrack));
            if (thumb is { } th)
            {
                const float inset = 2;
                var rect = new Rect(position.X + th.X + inset, position.Y + th.Y + inset, Math.Max(0, th.Width - 2 * inset),
                    Math.Max(0, th.Height - 2 * inset));
                var radius = Math.Min(rect.Width, rect.Height) / 2;
                var corner = new Size(radius, radius);
                if (plan is not null)
                {
                    EnterShift(plan.Thumb(box, vertical));
                }

                Items.Add(new FillRoundedRect(rect, new CornerRadii(corner, corner, corner, corner), ScrollbarThumb));
                if (plan is not null)
                {
                    LeaveShift();
                }
            }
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
        // A scroll container's scrollbars are not part of its scrollport.
        var paddingBox = Deflate(borderBox, b);
        paddingBox = paddingBox with
        {
            Width = Math.Max(0, paddingBox.Width - box.VerticalScrollbarWidth),
            Height = Math.Max(0, paddingBox.Height - box.HorizontalScrollbarHeight),
        };
        return new PushClip(paddingBox, new CornerRadii(
            Shrink(outer.TopLeft, b.Left, b.Top),
            Shrink(outer.TopRight, b.Right, b.Top),
            Shrink(outer.BottomRight, b.Right, b.Bottom),
            Shrink(outer.BottomLeft, b.Left, b.Bottom)));
    }

    /// <summary>Fragment offsets are final: layout already applied relative positioning to them.</summary>
    private static Point PositionOf(BoxFragment box, Point parentPosition) => Add(parentPosition, box.Offset);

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
    internal static CornerRadii Radii(ComputedStyle style, Size size)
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
        var corner = new Size(radius.Horizontal.Resolve(size.Width), radius.Vertical.Resolve(size.Height));
        return corner.Width > 0 && corner.Height > 0 ? corner : default;
    }

    private static float Ratio(float length, float sum) => sum > 0 ? length / sum : 1;

    private static Size Scale(Size size, float f) => new(size.Width * f, size.Height * f);

    private static Size Shrink(Size radius, float horizontal, float vertical)
    {
        var shrunk = new Size(Math.Max(0, radius.Width - horizontal), Math.Max(0, radius.Height - vertical));
        return shrunk.Width > 0 && shrunk.Height > 0 ? shrunk : default;
    }

    /// <summary>The radii of the padding box edge: the border box radii shrunk by the border widths.</summary>
    private static CornerRadii InnerRadii(CornerRadii outer, Edges b) => new(
        Shrink(outer.TopLeft, b.Left, b.Top),
        Shrink(outer.TopRight, b.Right, b.Top),
        Shrink(outer.BottomRight, b.Right, b.Bottom),
        Shrink(outer.BottomLeft, b.Left, b.Bottom));

    /// <summary>A rounded corner grown (or, for a negative amount, shrunk) by the outline; square corners stay square.</summary>
    private static Size Grow(Size radius, float amount)
    {
        if (radius == default)
        {
            return default;
        }

        var grown = new Size(Math.Max(0, radius.Width + amount), Math.Max(0, radius.Height + amount));
        return grown.Width > 0 && grown.Height > 0 ? grown : default;
    }

    private static bool IsZero(CornerRadii radii) => radii == default;

    /// <summary>The border, padding or content box (background-clip and background-origin).</summary>
    internal static Rect BoxOf(BackgroundBox box, Rect borderBox, Edges border, Edges padding) => box switch
    {
        BackgroundBox.PaddingBox => Deflate(borderBox, border),
        BackgroundBox.ContentBox => Deflate(Deflate(borderBox, border), padding),
        _ => borderBox,
    };

    /// <summary>The corner radii of the clip box: the border radii reduced by the border (and padding) widths (CSS Backgrounds 3, §5.3).</summary>
    internal static CornerRadii LayerRadii(BackgroundBox box, CornerRadii outer, Edges border, Edges padding)
    {
        if (box is BackgroundBox.BorderBox or BackgroundBox.Text || IsZero(outer))
        {
            return outer;
        }

        var inset = box == BackgroundBox.ContentBox
            ? new Edges(border.Top + padding.Top, border.Right + padding.Right, border.Bottom + padding.Bottom, border.Left + padding.Left)
            : border;
        return new CornerRadii(
            Shrink(outer.TopLeft, inset.Left, inset.Top),
            Shrink(outer.TopRight, inset.Right, inset.Top),
            Shrink(outer.BottomRight, inset.Right, inset.Bottom),
            Shrink(outer.BottomLeft, inset.Left, inset.Bottom));
    }

    /// <summary>background-size for an image without natural size (a gradient): auto, cover and contain fill the positioning area.</summary>
    private static Size GradientTileSize(BackgroundSize size, Size area) => size.Kind == BackgroundSizeKind.Explicit
        ? new Size(size.Width.Kind == LengthKind.Auto ? area.Width : size.Width.Resolve(area.Width),
            size.Height.Kind == LengthKind.Auto ? area.Height : size.Height.Resolve(area.Height))
        : area;

    /// <summary>
    /// background-size (CSS Backgrounds 3, §3.9): auto keeps the natural size and aspect ratio; a missing natural dimension
    /// (an SVG) follows from the ratio, or from the positioning area without one; a ratio alone sizes as contain.
    /// </summary>
    private static Size TileSize(BackgroundSize size, BackgroundImage image, Size area)
    {
        float? naturalWidth = image.NaturalSize.Width > 0 ? image.NaturalSize.Width : null;
        float? naturalHeight = image.NaturalSize.Height > 0 ? image.NaturalSize.Height : null;
        var ratio = naturalWidth is { } w0 && naturalHeight is { } h0 ? w0 / h0 : image.NaturalRatio;
        switch (size.Kind)
        {
            case BackgroundSizeKind.Cover:
            case BackgroundSizeKind.Contain:
                return Fit(size.Kind == BackgroundSizeKind.Cover, ratio, area);
            case BackgroundSizeKind.Explicit:
                var autoWidth = size.Width.Kind == LengthKind.Auto;
                var autoHeight = size.Height.Kind == LengthKind.Auto;
                var width = size.Width.Resolve(area.Width);
                var height = size.Height.Resolve(area.Height);
                return (autoWidth, autoHeight) switch
                {
                    (true, true) => AutoSize(naturalWidth, naturalHeight, ratio, area),
                    (true, false) => new Size(ratio is { } r1 ? height * r1 : naturalWidth ?? area.Width, height),
                    (false, true) => new Size(width, ratio is { } r2 ? width / r2 : naturalHeight ?? area.Height),
                    _ => new Size(width, height),
                };
            default:
                return AutoSize(naturalWidth, naturalHeight, ratio, area);
        }
    }

    private static Size AutoSize(float? naturalWidth, float? naturalHeight, float? ratio, Size area) =>
        (naturalWidth, naturalHeight, ratio) switch
        {
            ({ } w, { } h, _) => new Size(w, h),
            ({ } w, null, { } r) => new Size(w, w / r),
            (null, { } h, { } r) => new Size(h * r, h),
            (null, null, { } _) => Fit(cover: false, ratio, area),
            _ => new Size(naturalWidth ?? area.Width, naturalHeight ?? area.Height),
        };

    // The largest (contain) or smallest (cover) size of the ratio that fits into or covers the area; the area without a ratio.
    private static Size Fit(bool cover, float? ratio, Size area)
    {
        if (ratio is not { } r || r <= 0)
        {
            return area;
        }

        var width = cover ? Math.Max(area.Width, area.Height * r) : Math.Min(area.Width, area.Height * r);
        return new Size(width, width / r);
    }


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
