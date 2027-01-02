using ManagedWebEngine.Css;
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
    /// Requires IStyleEngine.UpdateStyles to have run. Incremental per document (#1478): the boxes of the subtrees whose nodes
    /// carry no SelfLayoutDirty or ChildLayoutDirty are kept from the last call (in Node.LayoutData) and only the others are
    /// built again; the call clears the layout flags of the nodes it built.
    /// </summary>
    FragmentTree Layout(Document document, in LayoutEnvironment environment);

    /// <summary>How long building the box tree took in the last <see cref="Layout"/> call (#1648); zero where the engine does not say.</summary>
    TimeSpan LastBoxTreeTime => TimeSpan.Zero;

    /// <summary>
    /// The node under <paramref name="pointCssPx"/> (document coordinates in CSS px): the node of the topmost, deepest
    /// fragment that contains the point, or of its nearest ancestor fragment with a node. Null outside every fragment.
    /// Content clipped away by an overflow-clipping box is not hit. A transformed box is hit where it is painted: the point is
    /// mapped through the inverse of its transform.
    /// </summary>
    Node? HitTest(FragmentTree fragments, Point pointCssPx);

    /// <summary>
    /// <see cref="HitTest(FragmentTree, Point)"/> with the viewport scrolled to <paramref name="scrollCssPx"/>: fixed boxes
    /// (laid out against the viewport at scroll position 0) are found where they are painted, moved by the scroll position.
    /// Positioned boxes are found above in-flow content. The default ignores the scroll position.
    /// </summary>
    Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx) => HitTest(fragments, pointCssPx);

    /// <summary>
    /// <see cref="HitTest(FragmentTree, Point, Point)"/> with the scroll containers scrolled by
    /// <paramref name="scrollOffsets"/> (per element, CSS px): the content of a scrolled container is found where it is
    /// painted, moved by its offset. The default ignores the offsets.
    /// </summary>
    Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx, IReadOnlyDictionary<Node, Point>? scrollOffsets) =>
        HitTest(fragments, pointCssPx, scrollCssPx);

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

    /// <summary>
    /// Splits fragments laid out for print at the page's width into pages (#1301): the top of each page in document
    /// coordinates (CSS px), the first at 0. Page <c>i</c> holds the content from its top to the next page's top and is at most
    /// <paramref name="pageHeight"/>(i) high. Pages break between block-level boxes and between lines, never inside a line, an
    /// image, a table row or another monolithic box that fits a page; forced breaks (break-before and break-after: page,
    /// left, right) start a new page; break-inside, break-before and break-after: avoid (avoid-page) are kept where another
    /// break fits. The default cuts the document into slices of the page height.
    /// </summary>
    IReadOnlyList<float> Paginate(FragmentTree fragments, Func<int, float> pageHeight)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        ArgumentNullException.ThrowIfNull(pageHeight);
        var tops = new List<float> { 0 };
        while (tops[^1] + pageHeight(tops.Count - 1) < fragments.DocumentSize.Height)
        {
            tops.Add(tops[^1] + Math.Max(1, pageHeight(tops.Count - 1)));
        }

        return tops;
    }
}

public readonly record struct LayoutEnvironment(Size ViewportCssPx, float DevicePixelRatio);

/// <summary>Implemented by Core's image cache: what layout needs to know about images.</summary>
public interface IImageLookup
{
    /// <summary>Image of a replaced element (&lt;img&gt;): natural size in CSS px and the handle, if decoded. False while loading or broken.</summary>
    bool TryGetImage(Element element, out Size naturalSize, out ImageId image);

    /// <summary>Image of a CSS url() (background-image); the Url in ComputedStyle is already absolute.</summary>
    bool TryGetImage(Url url, out Size naturalSize, out ImageId image);

    /// <summary>
    /// The natural aspect ratio (width / height) of an image found by TryGetImage whose natural size has no width or no
    /// height (an SVG with only a viewBox; TryGetImage reports such a size as 0 by 0). Null if it has none, or if the
    /// natural size is complete (its own ratio applies).
    /// </summary>
    float? GetNaturalRatio(ImageId image);
}

/// <summary>
/// Implemented by Core: the nested document of an &lt;iframe&gt; (a nested browsing context), laid out by Core with its own
/// viewport, the iframe's content box from the previous layout (an iframe's size never depends on its document).
/// </summary>
public interface IFrameLookup
{
    /// <summary>The laid-out document of the iframe <paramref name="element"/>; false while it has none (loading, no context).</summary>
    bool TryGetFrame(Element element, out FrameContent content);

    /// <summary>
    /// Whether <paramref name="element"/> has a nested context, laid out or not yet: an object showing a document is a
    /// replaced element from then on, so its document gets a viewport to be laid out in (#1483).
    /// </summary>
    bool HasFrame(Element element) => TryGetFrame(element, out _);
}

/// <summary>
/// The fragments of a nested document, the scroll position of its viewport (CSS px of the nested document), its text
/// selection, the scroll offsets of its scroll containers and its find in page highlights (#1297), painted as by
/// <see cref="IPaintPhase.BuildDisplayList"/>.
/// </summary>
public sealed record FrameContent(FragmentTree Fragments, Point Scroll, TextRange? Selection = null,
    IReadOnlyDictionary<Node, Point>? ScrollOffsets = null, IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? Highlights = null);

/// <summary>The services <see cref="ILayoutEngine"/>'s implementation receives in its constructor.</summary>
public sealed record LayoutServices(IFontSystem Fonts, ITextShaper Shaper, ILineBreaker LineBreaker, IImageLookup Images,
    FormattingContextSet FormattingContexts)
{
    /// <summary>The UAX #9 resolver for inline layout; null lays text out without bidi reordering.</summary>
    public IBidiResolver? BidiResolver { get; init; }

    /// <summary>The nested documents of iframes; null lays every iframe out as an empty 300×150 box.</summary>
    public IFrameLookup? Frames { get; init; }

    /// <summary>The state of video and audio elements (#1202); null lays them out with their poster and initial controls.</summary>
    public IMediaLookup? Media { get; init; }
}

/// <summary>Walks the fragment tree in CSS painting order (CSS 2.2 Appendix E) and produces the display list for the viewport.</summary>
public interface IPaintPhase
{
    /// <summary>
    /// Needs nothing but the fragments: images are already resolved to ImageIds. The selected text of
    /// <paramref name="selection"/> (except user-select: none) gets the Highlight background under its glyphs, and its glyphs
    /// the HighlightText colour.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection = null);

    /// <summary>
    /// <see cref="BuildDisplayList(FragmentTree, in Rect, TextRange?)"/> with the scroll containers scrolled by
    /// <paramref name="scrollOffsets"/> (per element, CSS px): their content moves by the offset inside their clip, and the
    /// scrollbars of overflow auto and scroll are drawn inside the box. The default ignores the offsets.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets) => BuildDisplayList(fragments, viewportCssPx, selection);

    /// <summary>
    /// <see cref="BuildDisplayList(FragmentTree, in Rect, TextRange?, IReadOnlyDictionary{Node, Point}?)"/> with a compositor
    /// layer (#1201) for every stacking context whose element is in <paramref name="layers"/>: its items go into
    /// <see cref="DisplayList.Layers"/> with its transform and opacity as layer properties, and a <see cref="DrawLayer"/>
    /// takes its place. Composited, the list draws the same pixels as without layers. The default paints no layers.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers) =>
        BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets);

    /// <summary>
    /// <see cref="BuildDisplayList(FragmentTree, in Rect, TextRange?, IReadOnlyDictionary{Node, Point}?, IReadOnlyDictionary{Node, LayerId}?)"/>
    /// with the matches of find in page (#1297): per DOM text node the highlights that touch it, each painted under the
    /// glyphs of its characters (<see cref="TextHighlight"/>). The default paints no highlights.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights) =>
        BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, layers);

    /// <summary>
    /// The list <paramref name="previous"/> (built with layers) with the layer properties the new styles of
    /// <paramref name="styles"/> give, without a new paint. The caller guarantees that only transform and opacity changed in
    /// these styles. Null when a change needs a new paint (a layer missing from the list, or a change that starts or ends the
    /// opacity group or the transform). The default always returns null.
    /// </summary>
    DisplayList? UpdateLayers(DisplayList previous, IReadOnlyDictionary<LayerId, ComputedStyle> styles) => null;

    /// <summary>
    /// <see cref="BuildDisplayList(FragmentTree, in Rect, TextRange?, IReadOnlyDictionary{Node, Point}?, IReadOnlyDictionary{Node, LayerId}?, IReadOnlyDictionary{Node, IReadOnlyList{TextHighlight}}?)"/>,
    /// with <paramref name="scrollLayers"/> in scroll layers (#1343): the document's content in a root scroll layer, the
    /// content of each scroll container, each fixed and sticky box and each scrollbar thumb in a layer whose
    /// <see cref="CompositorLayer.ScrollOffset"/> follows the scroll, so <see cref="UpdateScroll"/> can move them without a
    /// paint. Where the paint depends on the scroll in another way the list has no scroll layers. Composited, the list draws
    /// the same pixels as without them. The default paints no scroll layers.
    /// </summary>
    DisplayList BuildDisplayList(FragmentTree fragments, in Rect viewportCssPx, TextRange? selection,
        IReadOnlyDictionary<Node, Point>? scrollOffsets, IReadOnlyDictionary<Node, LayerId>? layers,
        IReadOnlyDictionary<Node, IReadOnlyList<TextHighlight>>? highlights, bool scrollLayers) =>
        BuildDisplayList(fragments, viewportCssPx, selection, scrollOffsets, layers, highlights);

    /// <summary>
    /// The list <paramref name="previous"/> (built with scroll layers, or updated by this method or by
    /// <see cref="UpdateLayers"/>) for the page scroll <paramref name="scroll"/> and the scroll containers' offsets
    /// <paramref name="scrollOffsets"/>, without a new paint: the offsets of its scroll layers, the sticky offsets
    /// recomputed. The caller guarantees that nothing else changed (fragments, viewport, selection, highlights). Null when the
    /// list cannot be updated (it has no scroll layers). The default always returns null.
    /// </summary>
    DisplayList? UpdateScroll(DisplayList previous, Point scroll, IReadOnlyDictionary<Node, Point>? scrollOffsets) => null;

    /// <summary>
    /// The display list of a printed page (#1301): <see cref="BuildDisplayList(FragmentTree, in Rect, TextRange?)"/> of the
    /// page's slice of fragments laid out for print, without background colours and images unless
    /// <paramref name="backgrounds"/> (as Chrome prints by default). The default always paints the backgrounds.
    /// </summary>
    DisplayList BuildPrintDisplayList(FragmentTree fragments, in Rect viewportCssPx, bool backgrounds) =>
        BuildDisplayList(fragments, viewportCssPx);
}
