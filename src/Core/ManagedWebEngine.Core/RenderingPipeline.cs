using System.Diagnostics;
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
    /// <summary>True if the document needs a rendering update.</summary>
    public static bool NeedsUpdate(Document document) =>
        (document.Flags & (NodeFlags.LayoutDirty | NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0;

    /// <summary>
    /// Renders the document into the surface, with the viewport's top left corner at <paramref name="scroll"/> (CSS px,
    /// clamped to the document's scrollable size after layout) with <paramref name="selection"/> highlighted, and copies its pixels (BGRA8 premultiplied) into
    /// <paramref name="destination"/>. Returns the fragments, the scroll position used and how long each phase took.
    /// </summary>
    public RenderedFrame Update(Document document, IRenderSurface surface, float devicePixelRatio, Span<byte> destination, int stride,
        Point scroll = default, TextRange? selection = null, Dictionary<Node, Point>? scrollOffsets = null)
    {
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);

        var start = Stopwatch.GetTimestamp();
        styleEngine.UpdateStyles(document, new StyleEnvironment(viewport, devicePixelRatio));
        var styled = Stopwatch.GetTimestamp();
        var fragments = layoutEngine.Layout(document, new LayoutEnvironment(viewport, devicePixelRatio));
        document.ClearLayoutDirty();
        var laidOut = Stopwatch.GetTimestamp();

        scroll = ClampScroll(scroll, fragments.DocumentSize, viewport);
        scrollOffsets ??= [];
        var containers = ScrollContainers.Collect(fragments, scrollOffsets);
        ScrollContainers.Clamp(scrollOffsets, containers);
        if (scrollOffsets.Count > 0)
        {
            // The clamped offsets move the containers inside scrolled containers.
            containers = ScrollContainers.Collect(fragments, scrollOffsets);
        }

        var displayList = paintPhase.BuildDisplayList(fragments, new Rect(scroll.X, scroll.Y, viewport.Width, viewport.Height),
            selection, scrollOffsets);
        var painted = Stopwatch.GetTimestamp();
        if (images is not null)
        {
            displayList = images.RasterizeVectorImages(displayList, devicePixelRatio);
        }

        paintBackend.Render(displayList, surface, devicePixelRatio, resources);
        surface.ReadPixels(destination, stride);
        var rasterized = Stopwatch.GetTimestamp();
        return new RenderedFrame(fragments, scroll, containers, Stopwatch.GetElapsedTime(start, styled), Stopwatch.GetElapsedTime(styled, laidOut),
            Stopwatch.GetElapsedTime(laidOut, painted), Stopwatch.GetElapsedTime(painted, rasterized));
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
    TimeSpan Raster);
