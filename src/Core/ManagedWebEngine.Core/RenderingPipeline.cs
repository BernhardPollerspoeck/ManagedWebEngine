using System.Diagnostics;
using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// One rendering update, wired against the contracts: UpdateStyles → Layout → BuildDisplayList → Render → read pixels.
/// Frame delivery and input are the page's (<see cref="Page"/>); the pipeline paints the viewport at the scroll position.
/// </summary>
internal sealed class RenderingPipeline(IStyleEngine styleEngine, ILayoutEngine layoutEngine, IPaintPhase paintPhase,
    IPaintBackend paintBackend, IPaintResources resources, ImageCache? images = null)
{
    // The last layout, reused when only paint-only animated values changed (opacity, transforms, colours of boxes).
    private FragmentTree? _lastFragments;
    private Document? _lastDocument;
    private Size _lastViewport;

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
        var (paint, raster) = Paint(laidOut.Fragments, surface, devicePixelRatio, destination, stride, scroll, selection, scrollOffsets,
            highlight);
        return new RenderedFrame(laidOut.Fragments, scroll, laidOut.ScrollContainers, laidOut.Style, laidOut.Layout, paint, raster)
        {
            LaidOut = laidOut.LaidOut,
        };
    }

    /// <summary>
    /// Styles and lays out the document for a viewport of <paramref name="viewport"/> CSS px (a nested document's viewport
    /// is its iframe's content box), with the animated values of <paramref name="animations"/>; clamps
    /// <paramref name="scrollOffsets"/> to the scroll containers of the new fragments. Returns the fragments, the scroll
    /// containers, how long style and layout took, and whether layout ran (false: only paint-only values changed).
    /// </summary>
    /// <remarks>
    /// <paramref name="reuseLayout"/>: the frame was asked for only by drawn canvases (#1200), so a document that is not dirty
    /// keeps its last fragments, which paint the canvases' new pixels.
    /// </remarks>
    public LaidOutDocument LayOut(Document document, Size viewport, float devicePixelRatio, Dictionary<Node, Point> scrollOffsets,
        AnimationTimeline? animations = null, bool reuseLayout = false)
    {
        var start = Stopwatch.GetTimestamp();
        var dirty = NeedsUpdate(document);
        var environment = new StyleEnvironment(viewport, devicePixelRatio);
        animations?.RestoreBaseStyles();
        styleEngine.UpdateStyles(document, environment);
        var animated = TimelineUpdate.None;
        if (animations is not null)
        {
            animated = animations.Update(document);
            if (animated.NeedsRestyle)
            {
                // An animated inherited value: the children inherit it in a second style pass.
                styleEngine.UpdateStyles(document, environment);
                var second = animations.Update(document, restylePass: true);
                animated = animated with { NeedsLayout = true, Changed = animated.Changed || second.Changed };
            }
        }

        var styled = Stopwatch.GetTimestamp();
        FragmentTree fragments;
        var laidOutAgain = dirty || (!animated.Changed && !reuseLayout) || animated.NeedsLayout || _lastFragments is null || _lastDocument != document || _lastViewport != viewport;
        if (laidOutAgain)
        {
            fragments = layoutEngine.Layout(document, new LayoutEnvironment(viewport, devicePixelRatio));
        }
        else
        {
            // Opacity and transforms skip layout: the last fragments with the animated styles (until the compositor of #1201).
            // The document's scrollable size stays the one of the last layout, also where a transform moves a box beyond it;
            // a transform from or to none (which changes the containing block of fixed descendants) is laid out again.
            fragments = new FragmentTree((BoxFragment)Restyle(_lastFragments!.Root, animated.PaintChanged), _lastFragments.DocumentSize);
        }

        document.ClearLayoutDirty();
        _lastFragments = fragments;
        _lastDocument = document;
        _lastViewport = viewport;
        var laidOut = Stopwatch.GetTimestamp();

        var containers = ScrollContainers.Collect(fragments, scrollOffsets);
        ScrollContainers.Clamp(scrollOffsets, containers);
        if (scrollOffsets.Count > 0)
        {
            // The clamped offsets move the containers inside scrolled containers.
            containers = ScrollContainers.Collect(fragments, scrollOffsets);
        }

        return new LaidOutDocument(fragments, containers, Stopwatch.GetElapsedTime(start, styled), Stopwatch.GetElapsedTime(styled, laidOut),
            laidOutAgain);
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
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);
        var start = Stopwatch.GetTimestamp();
        var displayList = paintPhase.BuildDisplayList(fragments, new Rect(scroll.X, scroll.Y, viewport.Width, viewport.Height),
            selection, scrollOffsets);
        if (highlight is not null)
        {
            // The inspector's overlay over the highlighted node, on top of the page.
            displayList = displayList with { Items = [.. displayList.Items, .. InspectorData.Overlay(fragments, highlight, scroll)] };
        }

        var painted = Stopwatch.GetTimestamp();
        if (images is not null)
        {
            displayList = images.RasterizeVectorImages(displayList, devicePixelRatio);
        }

        paintBackend.Render(displayList, surface, devicePixelRatio, resources);
        surface.ReadPixels(destination, stride);
        return (Stopwatch.GetElapsedTime(start, painted), Stopwatch.GetElapsedTime(painted));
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
}

/// <summary>
/// A styled and laid-out document: its fragments, its scroll containers (moved by the clamped scroll offsets), how long style
/// and layout took, and whether layout ran (false when only paint-only animated values changed, #1184).
/// </summary>
internal readonly record struct LaidOutDocument(FragmentTree Fragments, IReadOnlyList<ScrollContainer> ScrollContainers, TimeSpan Style,
    TimeSpan Layout, bool LaidOut);
