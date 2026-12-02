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
    /// <paramref name="destination"/>. Returns the fragments and the scroll position used.
    /// </summary>
    public RenderedFrame Update(Document document, IRenderSurface surface, float devicePixelRatio, Span<byte> destination, int stride,
        Point scroll = default, TextRange? selection = null)
    {
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);

        styleEngine.UpdateStyles(document, new StyleEnvironment(viewport, devicePixelRatio));
        var fragments = layoutEngine.Layout(document, new LayoutEnvironment(viewport, devicePixelRatio));
        document.ClearLayoutDirty();

        scroll = ClampScroll(scroll, fragments.DocumentSize, viewport);
        var displayList = paintPhase.BuildDisplayList(fragments, new Rect(scroll.X, scroll.Y, viewport.Width, viewport.Height),
            selection);
        if (images is not null)
        {
            displayList = images.RasterizeVectorImages(displayList, devicePixelRatio);
        }

        paintBackend.Render(displayList, surface, devicePixelRatio, resources);
        surface.ReadPixels(destination, stride);
        return new RenderedFrame(fragments, scroll);
    }

    /// <summary>The node under a point of the document in CSS px (the layout's hit test), at the scroll position the frame used.</summary>
    public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scroll) => layoutEngine.HitTest(fragments, pointCssPx, scroll);

    /// <summary>The text position nearest to a point of the document in CSS px (the layout's text hit test).</summary>
    public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx) => layoutEngine.HitTestText(fragments, pointCssPx);

    /// <summary>A scroll position kept inside the document: from 0 to the document's size minus the viewport.</summary>
    public static Point ClampScroll(Point scroll, Size documentSize, Size viewport) => new(
        Math.Clamp(scroll.X, 0, Math.Max(0, documentSize.Width - viewport.Width)),
        Math.Clamp(scroll.Y, 0, Math.Max(0, documentSize.Height - viewport.Height)));
}

/// <summary>The outcome of one rendering update: the fragments (for hit testing) and the clamped scroll position.</summary>
internal readonly record struct RenderedFrame(FragmentTree Fragments, Point Scroll);
