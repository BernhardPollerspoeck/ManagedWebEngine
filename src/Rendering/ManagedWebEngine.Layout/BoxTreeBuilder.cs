using System.Globalization;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Builds the box tree from a styled DOM (design section 4.5.2, "Who generates boxes"). The only owner of box generation:
/// formatting contexts receive the finished tree and never change it.
/// </summary>
public sealed partial class BoxTreeBuilder
{
    private readonly IImageLookup _images;
    private readonly IFontSystem _fonts;
    private readonly ITextShaper _shaper;
    private readonly IFrameLookup? _frames;
    private readonly IMediaLookup? _media;
    private Element? _topLayerElement;

    // Incremental box tree (#1478). Each element keeps the boxes it generated in its LayoutData slot; an element without layout
    // flags whose style and parent style are the same objects as then gets them again instead of new ones. A subtree that
    // reads state outside itself (images, nested documents, media, form controls with their state and measured text, the flat
    // tree of shadow hosts and slots) counts a volatile use and is not reused, so it and its ancestors are always built new:
    // these are the non-local cases, built as before. A subtree that uses counters or quotes is reused only where it begins
    // with the counter state it began with when it was built (#1479, CounterState). With a top layer the whole tree is built new.
    private bool _reuse;
    private int _volatileUses;

    // Counters and quotes (#1479) are not a volatile use: a subtree that uses them keeps the counter state it began and ended
    // in, and is reused where it begins in the same state (CounterState).
    private int _counterUses;

    // Reusable is false for a subtree with a volatile use: its boxes are kept only to be released on the next build. Begin
    // and End are null for a subtree that uses no counters and no quotes.
    private sealed record CachedBoxes(ElementStyle? Style, ComputedStyle ParentStyle, Box[] Boxes, bool Reusable, CounterState? Begin,
        CounterState? End);

    /// <summary>The ::backdrop boxes of the top layer and the element each belongs to (#1236).</summary>
    internal static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Box, Element> Backdrops = new();

    /// <param name="fonts">With <paramref name="shaper"/>: measures the intrinsic sizes of form controls.</param>
    /// <param name="frames">The nested documents of iframes; null leaves every iframe empty.</param>
    /// <param name="media">The state of video and audio elements; null shows them with their poster and initial controls.</param>
    public BoxTreeBuilder(IImageLookup images, IFontSystem fonts, ITextShaper shaper, IFrameLookup? frames = null, IMediaLookup? media = null)
    {
        _frames = frames;
        _media = media;
        ArgumentNullException.ThrowIfNull(images);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(shaper);
        _images = images;
        _fonts = fonts;
        _shaper = shaper;
    }

    /// <summary>
    /// The box of the initial containing block (node = the document), holding the root element's box.
    /// Tables are fixed up here (CSS Tables 3 §3.9) and laid out by the table entry of the formatting context set.
    /// </summary>
    public BlockContainerBox Build(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var icbStyle = ComputedStyle.CreateAnonymous(ComputedStyle.Initial, new Display(DisplayOutside.Block, DisplayInside.Flow, false));
        var children = new List<Box>();
        ResetCounters();
        // The top layer moves elements out of their place and changes their style: no element keeps its boxes then.
        _reuse = document.TopLayer.Count == 0;
        if (document.DocumentElement is { } root)
        {
            BuildNode(root, icbStyle, children, isRoot: true);
        }

        // The top layer (#1236): after the root, each element after its ::backdrop, laid out against the viewport.
        foreach (var element in document.TopLayer)
        {
            if (!element.IsConnected || ElementStyle.Of(element) is not { } elementStyle || elementStyle.Style.Display == Display.None)
            {
                continue;
            }

            if (elementStyle.Backdrop is { } backdrop)
            {
                var backdropBox = CreateBlockContainer(null, backdrop, [], establishesBfc: true, ResolveBackground(backdrop));
                Backdrops.AddOrUpdate(backdropBox, element);
                children.Add(backdropBox);
            }

            _topLayerElement = element;
            var parentStyle = element.ParentNode is Element parent ? ElementStyle.Of(parent)?.Style ?? icbStyle : icbStyle;
            BuildElement(element, parentStyle, children, isRoot: false);
            _topLayerElement = null;
        }

        document.ClearLayoutFlags();
        return CreateBlockContainer(document, icbStyle, children, establishesBfc: true);
    }

    // The old boxes of an element built again are dropped. The boxes of other elements still in them (those the builder did
    // not visit this time: under display: none, in a closed details, removed from the tree) keep their own boxes in their
    // LayoutData; they let go of their old parent here, so that a kept cache never holds a whole old box tree alive. Boxes
    // that moved into the new tree (another parent) and the inside of other elements' boxes are not touched.
    private static void Release(Box box, Element owner)
    {
        foreach (var child in box.Children)
        {
            if (child.Parent != box)
            {
                continue;
            }

            if (child.Node is Element other && other != owner)
            {
                child.DetachFromParent();
                continue;
            }

            Release(child, owner);
        }
    }

    // The boxes of an element that has not changed since the last build, moved into the new boxes of its parent.
    private bool TryReuse(Element element, ComputedStyle parentStyle, List<Box> output)
    {
        if (!_reuse || (element.Flags & (NodeFlags.SelfLayoutDirty | NodeFlags.ChildLayoutDirty)) != 0
            || element.LayoutData is not CachedBoxes { Reusable: true } cached || !ReferenceEquals(cached.Style, ElementStyle.Of(element))
            || !(ReferenceEquals(cached.ParentStyle, parentStyle) || cached.ParentStyle.Equals(parentStyle)))
        {
            return false;
        }

        if (cached.Begin is { } begin)
        {
            if (!CaptureCounters().SameAs(begin))
            {
                return false;
            }

            RestoreCounters(begin, cached.End!);
            // The kept subtree uses counters: so does every ancestor built around it, which must check the state it begins in too.
            _counterUses++;
        }

        foreach (var box in cached.Boxes)
        {
            box.DetachFromParent();
            output.Add(box);
        }

        return true;
    }

    /// <summary>The boxes this build gave a predecessor; the layout engine clears their links after the layout (#1479).</summary>
    internal List<Box> LinkedBoxes { get; } = [];

    // The element was built again with the same style (#1479): each of its new boxes replaces the old box at the same place,
    // where both are of the same kind. Only the element's own boxes; the old boxes lose their own links, so no chain of old
    // trees stays alive.
    private void LinkPredecessors(Element element, CachedBoxes old, List<Box> output, int first)
    {
        if (!_reuse || !ReferenceEquals(old.Style, ElementStyle.Of(element)) || old.Boxes.Length != output.Count - first)
        {
            return;
        }

        for (var i = 0; i < old.Boxes.Length; i++)
        {
            var previous = old.Boxes[i];
            var box = output[first + i];
            previous.Predecessor = null;
            if (box.Node == element && previous.Node == element && box.GetType() == previous.GetType()
                && ReferenceEquals(box.Style, previous.Style))
            {
                box.Predecessor = previous;
                LinkedBoxes.Add(box);
            }
        }
    }

    private CachedBoxes Cache(Element element, ComputedStyle parentStyle, Box[] boxes, bool reusable, CounterState? begin)
    {
        if (begin is null)
        {
            return new CachedBoxes(ElementStyle.Of(element), parentStyle, boxes, reusable, null, null);
        }

        // The counters on the stack at the begin are still there, in the same places (see CounterState).
        var end = CaptureCounters();
        var kept = end.Counters.Length >= begin.Counters.Length;
        for (var i = 0; kept && i < begin.Counters.Length; i++)
        {
            kept = ReferenceEquals(end.Counters[i].Scope, begin.Counters[i].Scope) && end.Counters[i].Name == begin.Counters[i].Name;
        }

        return new CachedBoxes(ElementStyle.Of(element), parentStyle, boxes, reusable && kept, begin, end);
    }

    private void BuildNode(Node node, ComputedStyle parentStyle, List<Box> output, bool isRoot = false)
    {
        switch (node)
        {
            case Dom.Text text:
                text.ClearLayoutFlags();
                if (text.Data.Length > 0)
                {
                    output.Add(new TextBox(text, ComputedStyle.InheritFrom(parentStyle), text.Data));
                }

                break;
            case Element element:
                if (TryReuse(element, parentStyle, output))
                {
                    break;
                }

                var first = output.Count;
                var volatileUses = _volatileUses;
                var counterUses = _counterUses;
                var begin = _reuse ? CaptureCounters() : null;
                // Dropped before the build, so a build that throws leaves nothing stale behind.
                var old = element.LayoutData as CachedBoxes;
                element.LayoutData = null;
                element.ClearLayoutFlags();
                BuildElement(element, parentStyle, output, isRoot);
                if (ElementStyle.Of(element)?.Style is { HasMask: true } masked && ResolveMask(masked) is { } mask)
                {
                    for (var i = first; i < output.Count; i++)
                    {
                        SetMask(output[i], element, mask);
                    }
                }

                // With a top layer nothing is kept: its boxes are built outside their elements' places.
                element.LayoutData = _reuse
                    ? Cache(element, parentStyle, [.. output.Skip(first)], _volatileUses == volatileUses, _counterUses == counterUses ? null : begin)
                    : null;
                if (old is not null)
                {
                    LinkPredecessors(element, old, output, first);
                    foreach (var box in old.Boxes)
                    {
                        // Only the element's own boxes: with display: contents (a slot, for example) its list holds its
                        // children's boxes, which belong to them and may be in the new tree again.
                        if (box.Node == element)
                        {
                            Release(box, element);
                        }
                    }
                }

                break;
        }
    }

    // The natural size of an outer <svg> (SVG 2 §8.2, CSS Images 3 §4.1): width and height attributes in absolute units (a
    // percentage gives none), the ratio from the viewBox. One missing dimension follows from the other and the ratio, else
    // it takes the default of 300×150; with only a ratio the size is left to layout, as for an image.
    internal static (Primitives.Size? Natural, float? Ratio) SvgNaturalSize(Element element, float fontSize)
    {
        var width = SvgLength(element.GetAttribute("width"), fontSize);
        var height = SvgLength(element.GetAttribute("height"), fontSize);
        float? ratio = null;
        var viewBox = (element.GetAttribute("viewBox") ?? string.Empty).Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (viewBox.Length == 4
            && float.TryParse(viewBox[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var boxWidth)
            && float.TryParse(viewBox[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var boxHeight)
            && boxWidth > 0 && boxHeight > 0)
        {
            ratio = boxWidth / boxHeight;
        }

        if (width is null && height is null)
        {
            return (null, ratio);
        }

        var w = width ?? (ratio is { } r1 ? height!.Value * r1 : 300);
        var h = height ?? (ratio is { } r2 ? width!.Value / r2 : 150);
        return (new Primitives.Size(w, h), ratio);
    }

    // A width or height attribute of an outer <svg>: a number with an absolute unit or em; null for a percentage, anything
    // that does not parse and a negative value.
    private static float? SvgLength(string? value, float fontSize)
    {
        var text = (value ?? string.Empty).Trim();
        var end = 0;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] is '.' or '-' or '+' or 'e' or 'E')
            && !(text[end] is 'e' or 'E' && (end + 1 >= text.Length || !(char.IsAsciiDigit(text[end + 1]) || text[end + 1] is '-' or '+'))))
        {
            end++;
        }

        if (end == 0 || !float.TryParse(text[..end], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number < 0)
        {
            return null;
        }

        float? scale = text[end..].ToLowerInvariant() switch
        {
            "" or "px" => 1,
            "em" => fontSize,
            "pt" => 96f / 72,
            "pc" => 16,
            "in" => 96,
            "cm" => 96 / 2.54f,
            "mm" => 96 / 25.4f,
            _ => null,
        };
        return number * scale;
    }

    // A canvas's width or height attribute by the rules for parsing non-negative integers, the default where it does not parse.
    private static int CanvasDimension(string? value, int fallback)
    {
        var text = (value ?? string.Empty).AsSpan().TrimStart(" \t\n\f\r");
        if (text.StartsWith("+"))
        {
            text = text[1..];
        }

        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        return digits > 0 && int.TryParse(text[..digits], out var parsed) ? parsed : fallback;
    }

    // A video is a replaced element (#1202): the natural size is the video's once a frame shows, otherwise the poster's,
    // otherwise none (300×150); its children (source, track, fallback content) are never rendered. An audio element with
    // controls (the UA sheet hides one without) is a 300×54 box with only the controls.
    private ReplacedBox BuildMedia(Element element, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background)
    {
        var video = element.LocalName == HtmlNames.Video;
        var content = _media is not null && _media.TryGetMedia(element, out var found) ? found : null;
        var showsVideo = video && content is { Surface: not null, VideoSize: { Width: > 0, Height: > 0 } };
        var controls = element.HasAttribute("controls");
        ShapedText? label = null;
        var ascent = 0f;
        if (controls)
        {
            var state = content?.Controls;
            var labelStyle = ComputedStyle.InheritFrom(style) with { FontSize = 12 };
            var options = LayoutHelpers.ShapeOptionsOf(labelStyle);
            label = _shaper.Shape(MediaControlsLayout.TimeText(state?.CurrentTime ?? 0, state?.Duration ?? double.NaN), options);
            ascent = LayoutHelpers.MetricsOf(labelStyle, _fonts).Ascent;
        }

        // A notice (#1203: "Media not available", a missing plugin and its installation page) in the same 12 px font.
        var notice = new List<ShapedText>();
        if (content?.Notice is { } text)
        {
            var noticeStyle = ComputedStyle.InheritFrom(style) with { FontSize = 12 };
            var options = LayoutHelpers.ShapeOptionsOf(noticeStyle);
            notice.Add(_shaper.Shape(text.Message, options));
            if (text.Link is { } link)
            {
                notice.Add(_shaper.Shape(link, options));
            }

            ascent = LayoutHelpers.MetricsOf(noticeStyle, _fonts).Ascent;
        }

        var media = new MediaBoxContent(content, video, showsVideo, controls)
        {
            TimeLabel = label,
            TimeLabelAscent = ascent,
            NoticeLines = notice,
        };
        if (!video)
        {
            return new ReplacedBox(element, style, null, new Primitives.Size(300, 54), background) { Media = media };
        }

        var hasPoster = _images.TryGetImage(element, out var posterSize, out var poster) && posterSize is { Width: > 0, Height: > 0 };
        var natural = showsVideo ? new Primitives.Size(content!.VideoSize!.Value.Width, content.VideoSize.Value.Height)
            : hasPoster ? posterSize : (Primitives.Size?)null;
        return new ReplacedBox(element, style, !showsVideo && hasPoster ? poster : null, natural, background) { Media = media };
    }

    private void BuildElement(Element element, ComputedStyle parentStyle, List<Box> output, bool isRoot)
    {
        // A top-layer element is built after the root, not where it is in the tree.
        if (element != _topLayerElement && element.NodeDocument.TopLayer.Count > 0 && element.NodeDocument.TopLayer.Contains(element))
        {
            return;
        }

        // An element without computed style (the style engine did not run for it) inherits and is inline.
        var style = ElementStyle.Of(element)?.Style ?? ComputedStyle.InheritFrom(parentStyle);
        if (element == _topLayerElement && style.Position is not (Position.Absolute or Position.Fixed))
        {
            // CSS Position 4, §3.2: an element in the top layer is absolutely positioned at least, fixed if it is not.
            style = style with { Position = Position.Fixed };
        }

        // noscript in a document with scripting enabled generates no box (HTML 15.3.1): its content is raw text then.
        if (style.Display.Outside == DisplayOutside.None
            || (element.IsHtml && element.LocalName == HtmlNames.Noscript && element.NodeDocument.ScriptingEnabled))
        {
            // An element that generates no box neither changes nor uses counters (CSS Lists 3, §4.5).
            return;
        }

        // Counters follow the flat tree, as the boxes do (CSS Scoping 1, §3.4): a shadow tree's top elements are scoped by the
        // host, slotted nodes by their slot. A top-layer element is built after the root and is scoped by the document.
        var scope = element == _topLayerElement ? null : element.FlatTreeParent;
        EnterCounters(element, style, scope ?? element.NodeDocument);
        try
        {
            BuildElementBoxes(element, style, parentStyle, output, isRoot);
        }
        finally
        {
            LeaveCounters(element);
        }
    }

    private void BuildElementBoxes(Element element, ComputedStyle style, ComputedStyle parentStyle, List<Box> output, bool isRoot)
    {
        var display = style.Display;

        if (display.Outside == DisplayOutside.Contents)
        {
            BuildContent(element, style, output);
            return;
        }

        var background = ResolveBackground(style);
        if (element.IsOuterSvg)
        {
            _volatileUses++;
            // Inline SVG (#1267): an outer <svg> is a replaced element, drawn as a whole from the image the image cache keeps
            // for it; its descendants generate no boxes.
            var found = _images.TryGetImage(element, out _, out var image);
            var (natural, ratio) = SvgNaturalSize(element, style.FontSize);
            output.Add(new ReplacedBox(element, style, found ? image : null, natural, background, natural is null ? ratio : null));
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Img)
        {
            _volatileUses++;
            var found = _images.TryGetImage(element, out var naturalSize, out var image);
            var complete = naturalSize is { Width: > 0, Height: > 0 };
            output.Add(new ReplacedBox(element, style, found ? image : null, found && complete ? naturalSize : null, background,
                found && !complete ? _images.GetNaturalRatio(image) : null));
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Canvas)
        {
            _volatileUses++;
            // A replaced element (#1200): the natural size is its bitmap's, from the width and height attributes (300×150 by
            // default); the bitmap is in the image cache under the element once a script drew on it. Fallback content is never rendered.
            var drawn = _images.TryGetImage(element, out _, out var bitmap);
            var size = new Primitives.Size(CanvasDimension(element.GetAttribute("width"), 300), CanvasDimension(element.GetAttribute("height"), 150));
            output.Add(new ReplacedBox(element, style, drawn ? bitmap : null, size, background));
            return;
        }

        if (element.IsHtml && element.LocalName is HtmlNames.Video or HtmlNames.Audio)
        {
            _volatileUses++;
            output.Add(BuildMedia(element, style, background));
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Iframe)
        {
            _volatileUses++;
            // A replaced element without natural size (300×150 by default); its children are never rendered.
            FrameContent? frame = _frames is not null && _frames.TryGetFrame(element, out var content) ? content : null;
            output.Add(new ReplacedBox(element, style, null, null, background) { Frame = frame });
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Object)
        {
            _volatileUses++;
            // HTML §4.8.6 (#1483): an object whose data loaded as an image is a replaced element showing it, one whose data
            // loaded as a document shows its nested document (300×150 by default, as an iframe); otherwise, while it loads and
            // when it failed or has an unsupported type, it represents its fallback content, its children.
            if (_images.TryGetImage(element, out var objectSize, out var objectImage))
            {
                var complete = objectSize is { Width: > 0, Height: > 0 };
                output.Add(new ReplacedBox(element, style, objectImage, complete ? objectSize : null, background,
                    complete ? null : _images.GetNaturalRatio(objectImage)));
                return;
            }

            if (_frames is not null && _frames.HasFrame(element))
            {
                FrameContent? objectFrame = _frames.TryGetFrame(element, out var objectContent) ? objectContent : null;
                output.Add(new ReplacedBox(element, style, null, null, background) { Frame = objectFrame });
                return;
            }
        }

        if (BuildFormControl(element, style, background, output))
        {
            // Its boxes show the control's state and text measured with the fonts (a web font may arrive later).
            _volatileUses++;
            return;
        }

        if (element.IsHtml && element.LocalName == HtmlNames.Br)
        {
            output.Add(new LineBreakBox(element, style));
            return;
        }

        var inlineLevel = display.Outside == DisplayOutside.Inline;
        if (display.Inside == DisplayInside.Flex)
        {
            var flex = new FlexContainerBox(element, style, background);
            foreach (var item in BuildFlexItems(element, style))
            {
                flex.AppendChild(item);
            }

            output.Add(flex);
            return;
        }

        if (display.Inside == DisplayInside.Grid)
        {
            var grid = new GridContainerBox(element, style, background);
            foreach (var item in BuildFlexItems(element, style))
            {
                grid.AppendChild(item);
            }

            output.Add(grid);
            return;
        }

        if (display.Inside == DisplayInside.Table)
        {
            output.Add(CreateTable(element, style, BuildContentList(element, style), background));
            return;
        }

        if (BuildTablePart(element, style, background) is { } part)
        {
            output.Add(part);
            return;
        }

        if (inlineLevel && display.Inside == DisplayInside.Flow && !display.ListItem)
        {
            BuildInline(element, style, background, output);
            return;
        }

        // Block containers: block, list-item, flow-root, inline-block.
        var children = new List<Box>();
        if (display.ListItem)
        {
            AddListMarker(element, style, children);
        }

        BuildContent(element, style, children);
        // A flex or grid item establishes an independent formatting context (CSS Flexbox 1 §4, CSS Grid 1 §6.2), and so does
        // a float (CSS 2.2 §9.4.1), and a multi-column container (CSS Multicol 1, 2).
        var establishesBfc = isRoot || inlineLevel || display.Inside != DisplayInside.Flow || style.Float != Float.None
            || parentStyle.Display.Inside is DisplayInside.Flex or DisplayInside.Grid || style.OverflowX != Overflow.Visible || style.OverflowY != Overflow.Visible
            || IsOutOfFlow(style) || style.IsMulticolContainer;
        output.Add(CreateBlockContainer(element, style, children, establishesBfc, background));
    }

    // The element's children between its ::before and ::after boxes.
    private void BuildContent(Element element, ComputedStyle style, List<Box> output)
    {
        var pseudo = ElementStyle.Of(element);
        AddGenerated(element, pseudo?.Before, output);
        BuildChildren(element, style, output);
        AddGenerated(element, pseudo?.After, output);
    }

    private List<Box> BuildContentList(Element element, ComputedStyle style)
    {
        var children = new List<Box>();
        BuildContent(element, style, children);
        return children;
    }

    // A ::before/::after box: anonymous, by its display, holding the content (strings, counters and quotes, #1237) as text.
    private void AddGenerated(Element element, ComputedStyle? style, List<Box> output)
    {
        if (style?.Content is not { Count: > 0 } items || style.Display.Outside is DisplayOutside.None or DisplayOutside.Contents)
        {
            return;
        }

        // The pseudo-element is a child of its element for the counters: its resets last to the element's end.
        EnterCounters(null, style, element);
        var content = ResolveContent(element, style, items);
        var text = new TextBox(null, ComputedStyle.InheritFrom(style), content);
        var background = ResolveBackground(style);
        if (style.Display.Outside == DisplayOutside.Inline && style.Display.Inside == DisplayInside.Flow)
        {
            var inline = new InlineBox(null, style, background);
            inline.AppendChild(text);
            output.Add(inline);
            return;
        }

        output.Add(CreateBlockContainer(null, style, [text], style.Display.Outside == DisplayOutside.Inline, background));
    }

    // The children in the flat tree (CSS Scoping 2.2): a shadow host's shadow tree, a slot's assigned nodes.
    private void BuildChildren(Node parent, ComputedStyle parentStyle, List<Box> output)
    {
        if (parent is Element { IsHtml: true, LocalName: "details" } details)
        {
            BuildDetailsChildren(details, parentStyle, output);
            return;
        }

        if (parent is SlotElement)
        {
            // A slot's assigned nodes change without a change below it (the light tree's marks go to the host).
            _volatileUses++;
        }
        else if (parent is Element { ShadowRoot: { } shadowRoot })
        {
            _volatileUses++;
            shadowRoot.ClearLayoutFlags();
        }

        foreach (var child in parent.FlatTreeChildren)
        {
            BuildNode(child, parentStyle, output);
        }
    }

    // HTML 15.5.1: the details element shows its first summary child, or a "Details" legend without one; the rest of its
    // content only while it is open.
    private void BuildDetailsChildren(Element details, ComputedStyle style, List<Box> output)
    {
        var open = details.HasAttribute("open");
        var summary = DetailsSummary(details);
        if (summary is null)
        {
            var legendStyle = ComputedStyle.CreateAnonymous(style, new Display(DisplayOutside.Block, DisplayInside.Flow, true)) with
            {
                ListStyleType = open ? ListStyleType.DisclosureOpen : ListStyleType.DisclosureClosed,
                ListStylePosition = ListStylePosition.Inside,
            };
            var legend = new List<Box>();
            AddListMarker(details, legendStyle, legend);
            legend.Add(new TextBox(null, ComputedStyle.InheritFrom(legendStyle), "Details"));
            output.Add(CreateBlockContainer(null, legendStyle, legend, false, null));
        }

        for (var child = details.FirstChild; child is not null; child = child.NextSibling)
        {
            if (open || child == summary)
            {
                BuildNode(child, style, output);
            }
        }
    }

    private static Element? DetailsSummary(Element details)
    {
        for (var child = details.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == "summary")
            {
                return child;
            }
        }

        return null;
    }

    // An inline element; block-level descendants split it (CSS 2.2 §9.2.1.1): the parts before and after are
    // inline boxes of the same element, the block-level boxes go to the parent's level.
    private void BuildInline(Element element, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background, List<Box> output)
    {
        var children = WrapTableParts(style, BuildContentList(element, style), inlineParent: true);
        var current = new InlineBox(element, style, background);
        foreach (var child in children)
        {
            if (IsBlockLevel(child))
            {
                output.Add(current);
                output.Add(child);
                current = new InlineBox(element, style, background);
                continue;
            }

            current.AppendChild(child);
        }

        // The part after the last block is kept even when empty: it carries the end edge of the inline box.
        output.Add(current);
    }

    // The items of a flex or grid container: runs of inline-level children go into anonymous block containers.
    private List<Box> BuildFlexItems(Element element, ComputedStyle style)
    {
        var children = WrapTableParts(style, BuildContentList(element, style), inlineParent: false);
        var items = new List<Box>();
        var run = new List<Box>();
        foreach (var child in children)
        {
            if (child is TextBox or InlineBox or LineBreakBox)
            {
                run.Add(child);
                continue;
            }

            FlushAnonymous(style, run, items, inline: true);
            items.Add(child);
        }

        FlushAnonymous(style, run, items, inline: true);
        return items;
    }

    private BlockContainerBox CreateBlockContainer(Node? node, ComputedStyle style, List<Box> children, bool establishesBfc,
        IReadOnlyList<BackgroundImage?>? background = null)
    {
        var marker = children.Count > 0 && children[0] is ListMarkerBox ? children[0] : null;
        var content = marker is null ? children : children.GetRange(1, children.Count - 1);
        var flow = NormalizeFlow(style, content, out var childrenAreInline);
        var box = new BlockContainerBox(node, style, childrenAreInline, establishesBfc, background);
        if (marker is not null)
        {
            box.AppendChild(marker);
        }

        AppendAll(box, flow);
        return box;
    }

    // The children of a block container (or table cell or caption): table parts without a table get one; if any child
    // is block-level, runs of inline-level boxes go into anonymous block boxes (CSS 2.2 §9.2.1.1).
    private static List<Box> NormalizeFlow(ComputedStyle style, List<Box> children, out bool childrenAreInline)
    {
        var content = WrapTableParts(style, children, inlineParent: false);
        childrenAreInline = !content.Any(IsBlockLevel);
        if (childrenAreInline)
        {
            return content;
        }

        var wrapped = new List<Box>();
        var run = new List<Box>();
        foreach (var child in content)
        {
            if (IsBlockLevel(child))
            {
                FlushAnonymous(style, run, wrapped, inline: false);
                wrapped.Add(child);
            }
            else
            {
                run.Add(child);
            }
        }

        FlushAnonymous(style, run, wrapped, inline: false);
        return wrapped;
    }

    private static void AppendAll(Box parent, IEnumerable<Box> children)
    {
        foreach (var child in children)
        {
            parent.AppendChild(child);
        }
    }

    // Table fix-up, CSS Tables 3 §3.9 / CSS 2.2 §17.2.1.

    // The box of a table-internal element, its children fixed up; null for any other display.
    private Box? BuildTablePart(Element element, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background)
    {
        switch (style.Display.Outside)
        {
            case DisplayOutside.TableRowGroup or DisplayOutside.TableHeaderGroup or DisplayOutside.TableFooterGroup:
                var group = new TableRowGroupBox(element, style, background);
                AppendAll(group, WrapRuns(BuildContentList(element, style), b => b is TableRowBox, run => CreateAnonymousRow(style, run)));
                return group;
            case DisplayOutside.TableRow:
                return CreateRow(element, style, BuildContentList(element, style), background);
            case DisplayOutside.TableCell:
                var cellFlow = NormalizeFlow(style, BuildContentList(element, style), out var cellInline);
                var cell = new TableCellBox(element, style, cellInline, background);
                AppendAll(cell, cellFlow);
                return cell;
            case DisplayOutside.TableCaption:
                var captionFlow = NormalizeFlow(style, BuildContentList(element, style), out var captionInline);
                var caption = new TableCaptionBox(element, style, captionInline, background);
                AppendAll(caption, captionFlow);
                return caption;
            case DisplayOutside.TableColumnGroup:
                // A column group keeps only its columns.
                var columnGroup = new TableColumnGroupBox(element, style, background);
                AppendAll(columnGroup, BuildContentList(element, style).OfType<TableColumnBox>());
                return columnGroup;
            case DisplayOutside.TableColumn:
                // Columns have no content.
                return new TableColumnBox(element, style, background);
            default:
                return null;
        }
    }

    // The table wrapper box (captions, then the table box) around the fixed-up children of a table. Both carry the
    // table's style; the table context takes the outer properties from the wrapper and the grid's from the table box.
    private static TableWrapperBox CreateTable(Node? node, ComputedStyle style, List<Box> children, IReadOnlyList<BackgroundImage?>? background)
    {
        var wrapper = new TableWrapperBox(node, style);
        var table = new TableBox(node, style, background);
        var parts = WrapRuns(children, IsProperTableChild, run => CreateAnonymousRow(style, run));
        AppendAll(wrapper, parts.OfType<TableCaptionBox>());
        AppendAll(table, parts.Where(part => part is not TableCaptionBox));
        wrapper.AppendChild(table);
        return wrapper;
    }

    private static TableRowBox CreateRow(Node? node, ComputedStyle style, List<Box> children, IReadOnlyList<BackgroundImage?>? background)
    {
        var row = new TableRowBox(node, style, background);
        AppendAll(row, WrapRuns(children, b => b is TableCellBox, run => CreateAnonymousCell(style, run)));
        return row;
    }

    private static TableRowBox CreateAnonymousRow(ComputedStyle parentStyle, List<Box> run) =>
        CreateRow(null, ComputedStyle.CreateAnonymous(parentStyle, new Display(DisplayOutside.TableRow, DisplayInside.Flow, false)),
            run, null);

    private static TableCellBox CreateAnonymousCell(ComputedStyle parentStyle, List<Box> run)
    {
        var style = ComputedStyle.CreateAnonymous(parentStyle, new Display(DisplayOutside.TableCell, DisplayInside.Flow, false));
        var flow = NormalizeFlow(style, run, out var childrenAreInline);
        var cell = new TableCellBox(null, style, childrenAreInline);
        AppendAll(cell, flow);
        return cell;
    }

    // Keeps the boxes that fit the parent and wraps each run of others with the given factory; a run of collapsible
    // white space only is dropped.
    private static List<Box> WrapRuns(List<Box> children, Func<Box, bool> fits, Func<List<Box>, Box> wrap)
    {
        var result = new List<Box>();
        var run = new List<Box>();
        void Flush()
        {
            if (run.Count > 0 && !run.All(IsCollapsibleWhiteSpace))
            {
                result.Add(wrap([.. run]));
            }

            run.Clear();
        }

        foreach (var child in children)
        {
            if (fits(child))
            {
                Flush();
                result.Add(child);
            }
            else
            {
                run.Add(child);
            }
        }

        Flush();
        return result;
    }

    // Table parts outside a table: each run of them (with the white space between them) gets an anonymous table,
    // inline-level inside an inline box, block-level elsewhere.
    private static List<Box> WrapTableParts(ComputedStyle parentStyle, List<Box> children, bool inlineParent)
    {
        if (!children.Any(IsTablePart))
        {
            return children;
        }

        var result = new List<Box>();
        var run = new List<Box>();
        var pendingSpace = new List<Box>();
        void Flush()
        {
            if (run.Count > 0)
            {
                var display = new Display(inlineParent ? DisplayOutside.Inline : DisplayOutside.Block, DisplayInside.Table, false);
                result.Add(CreateTable(null, ComputedStyle.CreateAnonymous(parentStyle, display), [.. run], null));
                run.Clear();
            }

            result.AddRange(pendingSpace);
            pendingSpace.Clear();
        }

        foreach (var child in children)
        {
            if (IsTablePart(child))
            {
                run.AddRange(pendingSpace);
                pendingSpace.Clear();
                run.Add(child);
            }
            else if (run.Count > 0 && IsCollapsibleWhiteSpace(child))
            {
                pendingSpace.Add(child);
            }
            else
            {
                Flush();
                result.Add(child);
            }
        }

        Flush();
        return result;
    }

    private static bool IsTablePart(Box box) =>
        box is TableRowGroupBox or TableRowBox or TableCellBox or TableCaptionBox or TableColumnGroupBox or TableColumnBox;

    private static bool IsProperTableChild(Box box) =>
        box is TableRowGroupBox or TableRowBox or TableCaptionBox or TableColumnGroupBox or TableColumnBox;

    // Wraps a run of inline-level boxes into an anonymous block; a run of collapsible white space only is dropped.
    private static void FlushAnonymous(ComputedStyle parentStyle, List<Box> run, List<Box> output, bool inline)
    {
        if (run.Count == 0)
        {
            return;
        }

        // Floats between block-level boxes stay children of the block container (they are out of flow, CSS 2.2 §9.5).
        if (!inline && run.Any(IsFloat) && run.All(box => IsFloat(box) || IsCollapsibleWhiteSpace(box)))
        {
            output.AddRange(run.Where(IsFloat));
            run.Clear();
            return;
        }

        if (!run.All(IsCollapsibleWhiteSpace))
        {
            var anonymous = new BlockContainerBox(null,
                ComputedStyle.CreateAnonymous(parentStyle, new Display(DisplayOutside.Block, DisplayInside.Flow, false)),
                childrenAreInline: true, establishesBfc: inline);
            foreach (var box in run)
            {
                anonymous.AppendChild(box);
            }

            output.Add(anonymous);
        }

        run.Clear();
    }

    // The disclosure triangle of a details element's summary (HTML 15.5.1), pointing right while closed and down while open:
    // an empty inline-block in the marker's colour whose borders meet at the tip, as the embedded fonts have no triangle
    // glyphs. It stands at the start of the summary's first line also for list-style-position: outside.
    private BlockContainerBox DisclosureTriangle(ComputedStyle style)
    {
        var open = style.ListStyleType == ListStyleType.DisclosureOpen;
        var (length, half) = (style.FontSize * 0.55f, style.FontSize * 0.3f);
        var color = style.Color;
        var clear = color with { A = 0 };
        var triangle = ComputedStyle.CreateAnonymous(style, new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false)) with
        {
            Width = new LengthPercentageAuto(0, LengthKind.Length),
            Height = new LengthPercentageAuto(0, LengthKind.Length),
            MarginRight = new LengthPercentageAuto(style.FontSize * 0.4f, LengthKind.Length),
            BorderTopWidth = open ? length : half, BorderTopStyle = BorderStyle.Solid, BorderTopColor = open ? color : clear,
            BorderBottomWidth = open ? 0 : half, BorderBottomStyle = BorderStyle.Solid, BorderBottomColor = clear,
            BorderLeftWidth = open ? half : length, BorderLeftStyle = BorderStyle.Solid, BorderLeftColor = open ? clear : color,
            BorderRightWidth = open ? half : 0, BorderRightStyle = BorderStyle.Solid, BorderRightColor = clear,
        };
        return CreateBlockContainer(null, triangle, [], establishesBfc: true);
    }

    /// <summary>The url images of the mask layers, resolved like the background's; null when none is loaded.</summary>
    private IReadOnlyList<BackgroundImage?>? ResolveMask(ComputedStyle style)
    {
        var layers = style.MaskLayers;
        BackgroundImage?[]? resolved = null;
        for (var i = 0; i < layers.Count; i++)
        {
            if (layers[i].Image is not UrlImage { Url: var url })
            {
                continue;
            }

            // The image may load (or fail) after this build.
            _volatileUses++;
            if (_images.TryGetImage(url, out var size, out var image))
            {
                resolved ??= new BackgroundImage?[layers.Count];
                resolved[i] = new BackgroundImage(image, size, size is { Width: > 0, Height: > 0 } ? null : _images.GetNaturalRatio(image));
            }
        }

        return resolved;
    }

    /// <summary>Gives the element's boxes (a table wrapper and its table, for example) their mask images.</summary>
    private static void SetMask(Box box, Element element, IReadOnlyList<BackgroundImage?> mask)
    {
        if (box.Node != element)
        {
            return;
        }

        box.Mask = mask;
        foreach (var child in box.Children)
        {
            SetMask(child, element, mask);
        }
    }

    private IReadOnlyList<BackgroundImage?>? ResolveBackground(ComputedStyle style)
    {
        var layers = style.BackgroundLayers;
        BackgroundImage?[]? resolved = null;
        for (var i = 0; i < layers.Count; i++)
        {
            if (layers[i].Image is not UrlImage { Url: var url })
            {
                continue;
            }

            // The image may load (or fail) after this build.
            _volatileUses++;
            if (_images.TryGetImage(url, out var size, out var image))
            {
                resolved ??= new BackgroundImage?[layers.Count];
                resolved[i] = new BackgroundImage(image, size, size is { Width: > 0, Height: > 0 } ? null : _images.GetNaturalRatio(image));
            }
        }

        return resolved;
    }

    // A float is blockified but out of flow: it does not make its siblings block-level, and inside inline content it stays
    // in the inline formatting context, which places it (CSS 2.2 §9.2.1.1, §9.5).
    // An absolutely positioned or fixed box is out of flow: it neither splits inline boxes nor makes its siblings
    // block-level; its parent's formatting context only records its static position (see Positioned/PositionedLayout).
    internal static bool IsBlockLevel(Box box) => box switch
    {
        InlineBox or TextBox or LineBreakBox or ListMarkerBox => false,
        _ when IsOutOfFlow(box.Style) => false,
        _ => box.Style.Display.Outside != DisplayOutside.Inline && !IsFloat(box),
    };

    // Float does not apply to flex and grid items (CSS Flexbox 1 §3, CSS Grid 1 §6.1) nor to table-internal boxes, and not to absolutely positioned
    // or fixed boxes (CSS 2.2 §9.7).
    internal static bool IsFloat(Box box) =>
        box.Style.Float != Float.None && box.Parent is not (FlexContainerBox or GridContainerBox) && !IsOutOfFlow(box.Style)
        && box is not (InlineBox or TextBox or LineBreakBox or ListMarkerBox or TableCellBox or TableCaptionBox or TableRowBox
            or TableRowGroupBox or TableColumnBox or TableColumnGroupBox or TableBox);

    /// <summary>position: absolute or fixed (CSS 2.2 §9.6).</summary>
    internal static bool IsOutOfFlow(ComputedStyle style) => style.Position is Position.Absolute or Position.Fixed;

    private static bool IsCollapsibleWhiteSpace(Box box) =>
        box is TextBox text && text.Style.WhiteSpaceCollapse == WhiteSpaceCollapse.Collapse
        && text.Text.AsSpan().IndexOfAnyExcept(" \t\n\r\f") < 0;
}
