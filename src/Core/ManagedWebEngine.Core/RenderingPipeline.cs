using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// One rendering update, wired against the contracts: UpdateStyles → Layout → BuildDisplayList → Render → read pixels.
/// Frame delivery is the page's (<see cref="Page"/>); scrolling is not in this step.
/// </summary>
internal sealed class RenderingPipeline(IStyleEngine styleEngine, ILayoutEngine layoutEngine, IPaintPhase paintPhase,
    IPaintBackend paintBackend, IPaintResources resources)
{
    /// <summary>True if the document needs a rendering update.</summary>
    public static bool NeedsUpdate(Document document) =>
        (document.Flags & (NodeFlags.LayoutDirty | NodeFlags.StyleDirty | NodeFlags.ChildStyleDirty | NodeFlags.SubtreeStyleDirty)) != 0;

    /// <summary>
    /// Renders the document into the surface and copies its pixels (BGRA8 premultiplied) into <paramref name="destination"/>.
    /// Returns the document's scrollable size in CSS px.
    /// </summary>
    public Size Update(Document document, IRenderSurface surface, float devicePixelRatio, Span<byte> destination, int stride)
    {
        var size = surface.Size;
        var viewport = new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio);

        styleEngine.UpdateStyles(document, new StyleEnvironment(viewport, devicePixelRatio));
        var fragments = layoutEngine.Layout(document, new LayoutEnvironment(viewport, devicePixelRatio));
        document.ClearLayoutDirty();

        var displayList = paintPhase.BuildDisplayList(fragments, new Rect(0, 0, viewport.Width, viewport.Height));
        paintBackend.Render(displayList, surface, devicePixelRatio, resources);
        surface.ReadPixels(destination, stride);
        return fragments.DocumentSize;
    }
}
