using System.Diagnostics;
using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// One rendering update, wired against the contracts: UpdateStyles → Layout → BuildDisplayList → Composite → read pixels.
/// Frame delivery and input are the page's (<see cref="Page"/>); the pipeline paints the viewport at the scroll position.
/// </summary>
internal sealed class RenderingPipeline(IStyleEngine styleEngine, ILayoutEngine layoutEngine, IPaintPhase paintPhase,
    ICompositor compositor, IPaintResources resources, ImageCache? images = null, Action<Document>? beforeStyle = null,
    Action<StyleUpdateStats>? afterStyle = null)
{
    // Every style update of the pipeline, with what it did handed to afterStyle (the page's counters, #1613).
    private void UpdateStyles(Document document, in StyleEnvironment environment)
    {
        styleEngine.UpdateStyles(document, environment);
        afterStyle?.Invoke(styleEngine.LastUpdate);
    }

    // The compositor layers (#1201): the elements whose transform or opacity alone changed since the last frame get a layer
    // of their own in the next paint, so the following frames that change only these values composite the last display list
    // with new layer properties instead of painting again. What the layouts since the last frame changed is collected over
    // all of them (a script that reads layout lays out between two frames): one change that is not a layer property blocks
    // compositing until the next frame is painted.
    private Dictionary<Node, LayerId> _layerIds = [];
    private int _nextLayerId;
    private readonly Dictionary<Node, LayerId> _wantedLayers = [];
    private readonly Dictionary<LayerId, ComputedStyle> _layerStyles = [];
    private bool _paintNeeded = true;

    // The last painted display list (before vector images were rasterised) and what it was painted for.
    private DisplayList? _lastList;
    private PaintInputs _lastInputs;

    // The last layout, reused when the document is not dirty and only paint-only animated values changed (opacity,
    // transforms, colours of boxes), or nothing at all (#1341), at the same viewport and device pixel ratio.
    private FragmentTree? _lastFragments;
    private Document? _lastDocument;
    private Size _lastViewport;
    private float _lastDevicePixelRatio;

    /// <summary>True if the document needs a rendering update.</summary>
    public static bool NeedsUpdate(Document document) =>
        (document.Flags & (NodeFlags.LayoutDirty | NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0;

    /// <summary>
    /// Renders the document into the surface, with the viewport's top left corner at <paramref name="scroll"/> (CSS px,
    /// clamped to the document's scrollable size after layout) with <paramref name="selection"/> highlighted and the inspector's
    /// overlay over <paramref name="highlight"/>, and copies its pixels (BGRA8 premultiplied) into
    /// <paramref name="destination"/>. Returns the fragments, the scroll position used and how long each phase took.
    /// </summary>
    public RenderedFrame Update(Document document, IRenderSurface surface, float devicePixelRatio, Span<byte> destination, int stride,
        Point scroll = default, TextRange? selection = null, Dictionary<Node, Point>? scrollOffsets = null,
        AnimationTimeline? animations = null, Node? highlight = null)
    {
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);
        scrollOffsets ??= [];
        var laidOut = LayOut(document, viewport, devicePixelRatio, scrollOffsets, animations);
        scroll = ClampScroll(scroll, laidOut.Fragments.DocumentSize, viewport);
        var painted = PaintFrame(laidOut.Fragments, surface, devicePixelRatio, destination, stride, scroll, selection, scrollOffsets,
            highlight);
        return new RenderedFrame(laidOut.Fragments, scroll, laidOut.ScrollContainers, laidOut.Style, laidOut.Layout, painted.Paint,
            painted.Raster)
        {
            LaidOut = laidOut.LaidOut,
            Composited = painted.Composited,
        };
    }

    /// <summary>
    /// Styles and lays out the document for a viewport of <paramref name="viewport"/> CSS px (a nested document's viewport
    /// is its iframe's content box), with the animated values of <paramref name="animations"/>; clamps
    /// <paramref name="scrollOffsets"/> to the scroll containers of the new fragments. Returns the fragments, the scroll
    /// containers, how long style and layout took, and whether layout ran (false: only paint-only values changed).
    /// </summary>
    /// <remarks>
    /// <paramref name="reuseLayout"/>: a document that is not dirty keeps its last fragments when the viewport and the device
    /// pixel ratio are those of its last layout (#1341): a frame asked for by a scroll, a requestAnimationFrame callback that
    /// changed nothing, the frame clock or drawn canvases (#1200, whose new pixels the last fragments paint). The scroll
    /// containers are collected again from those fragments with the current <paramref name="scrollOffsets"/>.
    /// </remarks>
    public LaidOutDocument LayOut(Document document, Size viewport, float devicePixelRatio, Dictionary<Node, Point> scrollOffsets,
        AnimationTimeline? animations = null, bool reuseLayout = false)
    {
        var start = Stopwatch.GetTimestamp();
        var dirty = NeedsUpdate(document);
        var environment = new StyleEnvironment(viewport, devicePixelRatio);
        animations?.RestoreBaseStyles();
        beforeStyle?.Invoke(document);
        UpdateStyles(document, environment);
        var animated = TimelineUpdate.None;
        if (animations is not null)
        {
            animated = animations.Update(document);
            if (animated.NeedsRestyle)
            {
                // An animated inherited value: the children inherit it in a second style pass.
                UpdateStyles(document, environment);
                var second = animations.Update(document, restylePass: true);
                animated = animated with { NeedsLayout = true, Changed = animated.Changed || second.Changed };
            }
        }

        var styled = Stopwatch.GetTimestamp();
        FragmentTree fragments;
        var boxTree = TimeSpan.Zero;
        var laidOutAgain = dirty || (!animated.Changed && !reuseLayout) || animated.NeedsLayout || _lastFragments is null || _lastDocument != document || _lastViewport != viewport
            || _lastDevicePixelRatio != devicePixelRatio;
        if (laidOutAgain)
        {
            fragments = layoutEngine.Layout(document, new LayoutEnvironment(viewport, devicePixelRatio));
            boxTree = layoutEngine.LastBoxTreeTime;
            fragments = ApplyContainerQueries(document, environment, devicePixelRatio, fragments, ref boxTree);
        }
        else if (animated.PaintChanged.Count == 0)
        {
            // Nothing changed (#1341): the last fragments as they are, so a parent's layout sees an iframe's content unchanged.
            fragments = _lastFragments!;
        }
        else
        {
            // Opacity and transforms skip layout: the last fragments with the animated styles (until the compositor of #1201).
            // The document's scrollable size stays the one of the last layout, also where a transform moves a box beyond it;
            // a transform from or to none (which changes the containing block of fixed descendants) is laid out again.
            fragments = new FragmentTree((BoxFragment)Restyle(_lastFragments!.Root, animated.PaintChanged), _lastFragments.DocumentSize);
        }

        NoteLayerChanges(animated, laidOutAgain);
        document.ClearLayoutDirty();
        _lastFragments = fragments;
        _lastDocument = document;
        _lastViewport = viewport;
        _lastDevicePixelRatio = devicePixelRatio;
        var laidOut = Stopwatch.GetTimestamp();

        var containers = ScrollContainers.Collect(fragments, scrollOffsets);
        if (ScrollContainers.Clamp(scrollOffsets, containers) && scrollOffsets.Count > 0)
        {
            // The clamped offsets move the containers inside scrolled containers (unchanged offsets moved them already).
            containers = ScrollContainers.Collect(fragments, scrollOffsets);
        }

        return new LaidOutDocument(fragments, containers, Stopwatch.GetElapsedTime(start, styled), Stopwatch.GetElapsedTime(styled, laidOut),
            laidOutAgain, boxTree);
    }

    /// <summary>
    /// Styles the document without laying it out (getComputedStyle, #1620): the style engine and the animation timeline, as
    /// the style phase of <see cref="LayOut"/> does. A changed style marks the document layout-dirty, so the next
    /// <see cref="LayOut"/> lays it out; so does an animated value the timeline wrote, whose change that layout then no longer
    /// sees. Returns how long it took.
    /// </summary>
    public TimeSpan UpdateStyle(Document document, Size viewport, float devicePixelRatio, AnimationTimeline? animations)
    {
        var start = Stopwatch.GetTimestamp();
        var environment = new StyleEnvironment(viewport, devicePixelRatio);
        animations?.RestoreBaseStyles();
        beforeStyle?.Invoke(document);
        styleEngine.UpdateStyles(document, environment);
        if (animations is not null)
        {
            var animated = animations.Update(document);
            if (animated.NeedsRestyle)
            {
                styleEngine.UpdateStyles(document, environment);
                animations.Update(document, restylePass: true);
            }

            if (animated.Changed || animated.NeedsLayout || animated.NeedsRestyle)
            {
                document.MarkLayoutDirty();
            }
        }

        return Stopwatch.GetElapsedTime(start);
    }

    /// <summary>True if the document has query containers (container queries, #1242) after its last style update.</summary>
    public bool HasQueryContainers(Document document) => styleEngine.GetQueryContainers(document).Count > 0;

    /// <summary>
    /// The print layout (#1301): styles the document for print (media type print) and lays it out at the pages' content size
    /// (CSS px), apart from the screen layout, which runs again after <see cref="EndPrint"/>.
    /// </summary>
    public FragmentTree LayOutForPrint(Document document, Size content)
    {
        var environment = PrintEnvironment(content);
        beforeStyle?.Invoke(document);
        UpdateStyles(document, environment);
        var fragments = layoutEngine.Layout(document, new LayoutEnvironment(content, 1));
        var printBoxTree = TimeSpan.Zero;
        fragments = ApplyContainerQueries(document, environment, 1, fragments, ref printBoxTree);
        _lastFragments = null;
        _lastList = null;
        _paintNeeded = true;
        return fragments;
    }

    /// <summary>The @page box of page <paramref name="index"/> for a print layout at <paramref name="content"/> on <paramref name="paper"/>.</summary>
    public PageStyle PageStyle(Document document, Size content, int index, Size paper) =>
        styleEngine.GetPageStyle(document, PrintEnvironment(content), index, paper);

    /// <summary>The page tops of a print layout, each page at most <paramref name="pageHeight"/>(index) high.</summary>
    public IReadOnlyList<float> Paginate(FragmentTree fragments, Func<int, float> pageHeight) => layoutEngine.Paginate(fragments, pageHeight);

    /// <summary>
    /// Paints the slice of the print layout from <paramref name="top"/> to <paramref name="bottom"/> onto a PDF page's surface:
    /// the viewport (<paramref name="content"/>, fixed boxes in it on every page) scrolled to the slice's top, clipped to the
    /// slice (never beyond the page's content height) and mapped onto the page by <paramref name="toPage"/>. The
    /// <paramref name="marginItems"/> (the margin boxes and the headers and footers, #1455) are drawn on top, in page
    /// coordinates (CSS px).
    /// </summary>
    public void PaintPrintedPage(FragmentTree fragments, IRenderSurface surface, Size content, float top, float bottom, Matrix2D toPage,
        bool backgrounds, float devicePixelRatio = 1, IReadOnlyList<DisplayItem>? marginItems = null)
    {
        var list = paintPhase.BuildPrintDisplayList(fragments, new Rect(0, top, content.Width, content.Height), backgrounds);
        list = list with
        {
            Items = [new PushTransform(toPage), new PushClip(new Rect(0, 0, content.Width, Math.Min(bottom - top, content.Height)), default), .. list.Items, new PopClip(), new PopTransform(),
                .. marginItems ?? []],
        };
        if (images is not null)
        {
            // Vector images at print resolution.
            list = images.RasterizeVectorImages(list, Math.Max(3, devicePixelRatio));
        }

        // Above 1 for the system print dialog's pages at the printer's resolution (#1304).
        compositor.Composite(list, surface, devicePixelRatio, resources);
    }

    /// <summary>Ends a print layout: styles the document for the screen again, and its next frame lays it out again.</summary>
    public void EndPrint(Document document, Size viewport, float devicePixelRatio)
    {
        beforeStyle?.Invoke(document);
        UpdateStyles(document, new StyleEnvironment(viewport, devicePixelRatio));
        document.MarkLayoutDirty();
        _lastFragments = null;
    }

    private static StyleEnvironment PrintEnvironment(Size content) => new(content, 1) { MediaType = CssMediaType.Print };

    // A container's size can depend on the container queries of the containers around it: one more pass per nesting level.
    private const int MaxContainerPasses = 4;

    // Container queries (#1242): the descendants of a query container are styled once its size is known. After a layout the
    // containers' content-box sizes go to the cascade; where one changed and styles depend on it, the containers' subtrees are
    // styled and the document laid out again, until the sizes settle. A page without containers pays one empty lookup.
    private FragmentTree ApplyContainerQueries(Document document, StyleEnvironment environment, float devicePixelRatio, FragmentTree fragments,
        ref TimeSpan boxTree)
    {
        for (var pass = 0; pass < MaxContainerPasses; pass++)
        {
            var containers = styleEngine.GetQueryContainers(document);
            if (containers.Count == 0)
            {
                break;
            }

            var set = containers as IReadOnlySet<Element> ?? containers.ToHashSet();
            var sizes = new Dictionary<Element, Size>();
            CollectContainerSizes(fragments.Root, set, sizes);
            if (!styleEngine.SetContainerSizes(document, sizes))
            {
                break;
            }

            UpdateStyles(document, environment);
            fragments = layoutEngine.Layout(document, new LayoutEnvironment(environment.ViewportCssPx, devicePixelRatio));
            boxTree += layoutEngine.LastBoxTreeTime;
        }

        return fragments;
    }

    // The content-box size of the first box fragment of every container.
    private static void CollectContainerSizes(Fragment fragment, IReadOnlySet<Element> containers, Dictionary<Element, Size> sizes)
    {
        if (!fragment.ContainsQueryContainer)
        {
            // No query container below (#1620).
            return;
        }

        switch (fragment)
        {
            case BoxFragment box:
                if (box.Node is Element element && containers.Contains(element) && !sizes.ContainsKey(element))
                {
                    sizes[element] = new Size(
                        Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right - box.VerticalScrollbarWidth),
                        Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom - box.HorizontalScrollbarHeight));
                }

                foreach (var child in box.Children)
                {
                    CollectContainerSizes(child, containers, sizes);
                }

                break;
            case LineFragment line:
                foreach (var child in line.Children)
                {
                    CollectContainerSizes(child, containers, sizes);
                }

                break;
        }
    }

    /// <summary>
    /// Paints laid-out fragments into the surface with the viewport's top left corner at <paramref name="scroll"/> (already
    /// clamped) and the scroll containers at <paramref name="scrollOffsets"/>, with the inspector's overlay over
    /// <paramref name="highlight"/>, and copies the pixels into <paramref name="destination"/>. Returns how long the paint
    /// phase and the raster took.
    /// </summary>
    public (TimeSpan Paint, TimeSpan Raster) Paint(FragmentTree fragments, IRenderSurface surface, float devicePixelRatio,
        Span<byte> destination, int stride, Point scroll, TextRange? selection = null,
        IReadOnlyDictionary<Node, Point>? scrollOffsets = null, Node? highlight = null)
    {
        var frame = PaintFrame(fragments, surface, devicePixelRatio, destination, stride, scroll, selection, scrollOffsets, highlight);
        return (frame.Paint, frame.Raster);
    }

    /// <summary>
    /// <see cref="Paint(FragmentTree, IRenderSurface, float, Span{byte}, int, Point, TextRange?, IReadOnlyDictionary{Node, Point}?, Node?)"/>;
    /// <see cref="PaintedFrame.Composited"/> is true when the frame was composited from the last display list with new layer
    /// properties, without the paint phase (#1201). <paramref name="allowCompositing"/> false always paints (the page's
    /// nested documents are painted into its display list, so their changes need a new paint).
    /// </summary>
    public PaintedFrame PaintFrame(FragmentTree fragments, IRenderSurface surface, float devicePixelRatio,
        Span<byte> destination, int stride, Point scroll, TextRange? selection, IReadOnlyDictionary<Node, Point>? scrollOffsets,
        Node? highlight, bool allowCompositing = true, ISurfaceProvider? surfaces = null,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? findHighlights = null, (Rect Box, Point At)? dragImage = null)
    {
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);
        var start = Stopwatch.GetTimestamp();
        var inputs = new PaintInputs(viewport, devicePixelRatio, scroll, selection, highlight, Snapshot(scrollOffsets), findHighlights);
        // The inspector's overlay follows the highlighted box, so a frame with it always paints.
        DisplayList? displayList = null;
        if (allowCompositing && highlight is null && dragImage is null && !_paintNeeded && _lastList is { } last)
        {
            if (inputs.SameFrameAs(_lastInputs))
            {
                displayList = _layerStyles.Count > 0 ? paintPhase.UpdateLayers(last, _layerStyles) : null;
            }
            else if (inputs.SameFrameButScrollAs(_lastInputs))
            {
                // Only the page or a scroll container scrolled (#1343): the last list with new scroll layer offsets, and the
                // new layer properties of this frame's animations on top.
                displayList = paintPhase.UpdateScroll(last, scroll, scrollOffsets);
                if (displayList is not null && _layerStyles.Count > 0)
                {
                    displayList = paintPhase.UpdateLayers(displayList, _layerStyles);
                }
            }
        }

        var composited = displayList is not null;
        if (displayList is null)
        {
            _layerIds = new Dictionary<Node, LayerId>(_wantedLayers);
            // The nested documents of a page with iframes are painted into its list with their scroll: no scroll layers.
            displayList = paintPhase.BuildDisplayList(fragments, new Rect(scroll.X, scroll.Y, viewport.Width, viewport.Height),
                selection, scrollOffsets, _layerIds, findHighlights, scrollLayers: allowCompositing);
            if (highlight is not null)
            {
                // The inspector's overlay over the highlighted node, on top of the page.
                displayList = displayList with { Items = [.. displayList.Items, .. InspectorData.Overlay(fragments, highlight, scroll)] };
            }

            if (dragImage is { } drag)
            {
                // The drag image (#1424): the page's picture of the dragged element's box, translucent, where the pointer
                // carries it, on top of the page.
                // A picture of its own without compositor layers: each layer of the page's list is drawn once only.
                var source = new Rect(drag.Box.X - scroll.X, drag.Box.Y - scroll.Y, drag.Box.Width, drag.Box.Height);
                var picture = paintPhase.BuildDisplayList(fragments, new Rect(scroll.X, scroll.Y, viewport.Width, viewport.Height), null, scrollOffsets);
                displayList = displayList with
                {
                    Items =
                    [
                        .. displayList.Items, new PushTransform(Matrix2D.Translation(drag.At.X - source.X, drag.At.Y - source.Y)),
                        new PushClip(source, default), new PushOpacity(0.6f), .. picture.Items, new PopOpacity(), new PopClip(), new PopTransform(),
                    ],
                };
            }
        }

        _lastList = displayList.Layers.Count > 0 ? displayList : null;
        _lastInputs = inputs;
        _wantedLayers.Clear();
        _layerStyles.Clear();
        // A frame with the drag image (#1424) is not the page's picture: the next frame paints anew.
        _paintNeeded = dragImage is not null;
        var painted = Stopwatch.GetTimestamp();
        if (images is not null)
        {
            displayList = images.RasterizeVectorImages(displayList, devicePixelRatio);
        }

        var frame = compositor.Composite(displayList, surface, devicePixelRatio, resources, surfaces);
        surface.ReadPixels(destination, stride);
        return new PaintedFrame(composited ? TimeSpan.Zero : Stopwatch.GetElapsedTime(start, painted), Stopwatch.GetElapsedTime(painted),
            composited, frame.Holes);
    }

    // Which elements get a layer in the next paint, and whether the next frame can be composited: when no layout since the
    // last frame ran (it was skipped each time) and every paint-only change touched only the transform, opacity or filter of an
    // element that already has a layer. The new styles of the layers add up over the layouts, the latest wins.
    private void NoteLayerChanges(TimelineUpdate animated, bool laidOutAgain)
    {
        _paintNeeded |= laidOutAgain;
        foreach (var (element, (old, now)) in animated.PaintChanged)
        {
            if (!LayerPropertiesOnly(old, now))
            {
                _paintNeeded = true;
                continue;
            }

            if (_layerIds.TryGetValue(element, out var id))
            {
                _layerStyles[id] = now;
            }
            else if (!_wantedLayers.TryGetValue(element, out id))
            {
                id = new LayerId(++_nextLayerId);
                _paintNeeded = true;
            }

            _wantedLayers[element] = id;
        }
    }

    // True if the two styles differ at most in the values a layer's properties come from.
    private static bool LayerPropertiesOnly(ComputedStyle old, ComputedStyle now) =>
        Equals(now with
        {
            Opacity = old.Opacity,
            Filter = old.Filter,
            Transform = old.Transform,
            Translate = old.Translate,
            Rotate = old.Rotate,
            Scale = old.Scale,
            TransformOriginX = old.TransformOriginX,
            TransformOriginY = old.TransformOriginY,
            TransformOriginZ = old.TransformOriginZ,
        }, old);

    private static KeyValuePair<Node, Point>[] Snapshot(IReadOnlyDictionary<Node, Point>? offsets) =>
        offsets is null || offsets.Count == 0 ? [] : [.. offsets];

    /// <summary>What a display list was painted for; a frame for the same inputs may reuse it with new layer properties.</summary>
    private readonly record struct PaintInputs(Size Viewport, float DevicePixelRatio, Point Scroll,
        TextRange? Selection, Node? Highlight, KeyValuePair<Node, Point>[] ScrollOffsets,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? FindHighlights)
    {
        public bool SameFrameAs(PaintInputs last) =>
            Viewport == last.Viewport && DevicePixelRatio == last.DevicePixelRatio && Scroll == last.Scroll && Selection == last.Selection
            && Highlight == last.Highlight && ScrollOffsets.AsSpan().SequenceEqual(last.ScrollOffsets)
            && ReferenceEquals(FindHighlights, last.FindHighlights);

        /// <summary>The same inputs but the page scroll and the scroll containers' offsets, which scroll layers follow (#1343).</summary>
        public bool SameFrameButScrollAs(PaintInputs last) =>
            (this with { Scroll = last.Scroll, ScrollOffsets = last.ScrollOffsets }).SameFrameAs(last);
    }

    // The fragment with the box fragments of the changed elements carrying their new style; unchanged subtrees are shared.
    private static Fragment Restyle(Fragment fragment, IReadOnlyDictionary<Element, (ComputedStyle Old, ComputedStyle New)> changed)
    {
        switch (fragment)
        {
            case BoxFragment box:
                var children = RestyleChildren(box.Children, changed);
                var style = box.Node is Element element && changed.TryGetValue(element, out var change) && Equals(box.Style, change.Old)
                    ? change.New
                    : box.Style;
                return children is null && ReferenceEquals(style, box.Style)
                    ? box
                    : new BoxFragment(box.Offset, box.Size, box.Box, style, box.Border, box.Padding, children ?? box.Children, box.ClipsOverflow,
                        box.Background)
                    {
                        IsScrollContainer = box.IsScrollContainer,
                        ScrollableOverflow = box.ScrollableOverflow,
                        VerticalScrollbarWidth = box.VerticalScrollbarWidth,
                        HorizontalScrollbarHeight = box.HorizontalScrollbarHeight,
                    };
            case LineFragment line when RestyleChildren(line.Children, changed) is { } lineChildren:
                return new LineFragment(line.Offset, line.Size, lineChildren, line.Baseline) { EndsWithForcedBreak = line.EndsWithForcedBreak };
            default:
                return fragment;
        }
    }

    private static Fragment[]? RestyleChildren(IReadOnlyList<Fragment> children, IReadOnlyDictionary<Element, (ComputedStyle Old, ComputedStyle New)> changed)
    {
        Fragment[]? result = null;
        for (var i = 0; i < children.Count; i++)
        {
            var child = Restyle(children[i], changed);
            if (!ReferenceEquals(child, children[i]))
            {
                result ??= [.. children];
                result[i] = child;
            }
        }

        return result;
    }

    /// <summary>The node under a point of the document in CSS px (the layout's hit test), at the scroll position the frame used.</summary>
    public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scroll, IReadOnlyDictionary<Node, Point>? scrollOffsets = null) =>
        layoutEngine.HitTest(fragments, pointCssPx, scroll, scrollOffsets);

    /// <summary>The text position nearest to a point of the document in CSS px (the layout's text hit test).</summary>
    public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => layoutEngine.HitTestText(fragments, pointCssPx);

    /// <summary>The rectangles of the text of a range, document coordinates in CSS px (see <see cref="ILayoutEngine.GetSelectionRects"/>).</summary>
    public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range) => layoutEngine.GetSelectionRects(fragments, range);

    /// <summary>A scroll position kept inside the document: from 0 to the document's size minus the viewport.</summary>
    public static Point ClampScroll(Point scroll, Size documentSize, Size viewport) => new(
        Math.Clamp(scroll.X, 0, Math.Max(0, documentSize.Width - viewport.Width)),
        Math.Clamp(scroll.Y, 0, Math.Max(0, documentSize.Height - viewport.Height)));
}

/// <summary>
/// The outcome of one rendering update: the fragments (for hit testing), the clamped scroll position, the scroll containers and the durations of
/// its phases (style, layout, paint phase, raster: paint backend plus reading the pixels).
/// </summary>
internal readonly record struct RenderedFrame(FragmentTree Fragments, Point Scroll, IReadOnlyList<ScrollContainer> ScrollContainers, TimeSpan Style, TimeSpan Layout, TimeSpan Paint,
    TimeSpan Raster)
{
    /// <summary>False when layout was skipped because only paint-only animated values changed (#1184).</summary>
    public bool LaidOut { get; init; } = true;

    /// <summary>True when the frame was composited from the last display list with new layer properties, without the paint phase (#1201).</summary>
    public bool Composited { get; init; }
}

/// <summary>
/// A styled and laid-out document: its fragments, its scroll containers (moved by the clamped scroll offsets), how long style
/// and layout took, and whether layout ran (false when only paint-only animated values changed, #1184).
/// </summary>
internal readonly record struct LaidOutDocument(FragmentTree Fragments, IReadOnlyList<ScrollContainer> ScrollContainers, TimeSpan Style,
    TimeSpan Layout, bool LaidOut, TimeSpan BoxTree = default);

/// <summary>
/// One painted frame: how long the paint phase and the raster (compositor, paint backend and reading the pixels) took, whether
/// it was composited from the last display list without the paint phase (#1201), and the holes of its protected surfaces.
/// </summary>
internal readonly record struct PaintedFrame(TimeSpan Paint, TimeSpan Raster, bool Composited, IReadOnlyList<SurfaceHole> Holes);
