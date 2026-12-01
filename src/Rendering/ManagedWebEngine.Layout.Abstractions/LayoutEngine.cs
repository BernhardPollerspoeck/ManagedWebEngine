using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

public interface ILayoutEngine
{
    /// <summary>
    /// Builds the box tree from the styled DOM and lays it out into fragments. Synchronous, engine thread.
    /// Requires IStyleEngine.UpdateStyles to have run.
    /// </summary>
    FragmentTree Layout(Document document, in LayoutEnvironment environment);

    /// <summary>
    /// The node under <paramref name="pointCssPx"/> (document coordinates in CSS px): the node of the topmost, deepest
    /// fragment that contains the point, or of its nearest ancestor fragment with a node. Null outside every fragment.
    /// Content clipped away by an overflow-clipping box is not hit.
    /// </summary>
    Node? HitTest(FragmentTree fragments, Point pointCssPx);

    /// <summary>
    /// The text position nearest to <paramref name="pointCssPx"/> (document coordinates in CSS px), for selection: the
    /// character boundary closest to the point on the nearest text fragment, nearest first vertically, then horizontally.
    /// Null if the fragments hold no text of a DOM text node.
    /// </summary>
    TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx);

    /// <summary>
    /// The rectangles (document coordinates in CSS px) covered by the selected text of <paramref name="range"/>: one per text
    /// fragment with selected characters, in tree order, as high as the fragment. Text with user-select: none is left out.
    /// </summary>
    IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range);
}

public readonly record struct LayoutEnvironment(Size ViewportCssPx, float DevicePixelRatio);

/// <summary>Implemented by Core's image cache: what layout needs to know about images.</summary>
public interface IImageLookup
{
    /// <summary>Image of a replaced element (&lt;img&gt;): natural size in CSS px and the handle, if decoded. False while loading or broken.</summary>
    bool TryGetImage(Element element, out Size naturalSize, out ImageId image);

    /// <summary>Image of a CSS url() (background-image); the Url in ComputedStyle is already absolute.</summary>
    bool TryGetImage(Url url, out Size naturalSize, out ImageId image);
}

/// <summary>The services <see cref="ILayoutEngine"/>'s implementation receives in its constructor.</summary>
public sealed record LayoutServices(IFontSystem Fonts, ITextShaper Shaper, ILineBreaker LineBreaker, IImageLookup Images,
    FormattingContextSet FormattingContexts);

/// <summary>Walks the fragment tree in CSS painting order (CSS 2.2 Appendix E) and produces the display list for the viewport.</summary>
public interface IPaintPhase
{
    /// <summary>
    /// Needs nothing but the fragments: images are already resolved to ImageIds. The selected text of
    /// <paramref name="selection"/> (except user-select: none) gets the Highlight background under its glyphs, and its glyphs
    /// the HighlightText colour.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null);
}
