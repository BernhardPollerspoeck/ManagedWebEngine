using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// One page on the engine thread: the host's side of it (input, the rendering update with frame delivery, the load state;
/// design sections 4.8 and 5) over a tree of browsing contexts (<see cref="BrowsingContext"/>): the top-level context and a
/// nested context per iframe, all in this process. Input goes to the innermost context under the pointer, keys to the
/// context that was clicked last. Every member runs on the engine thread.
/// </summary>
internal sealed partial class Page : IFrameLookup, IDisposable
{
    /// <summary>CSS px per wheel line and per arrow key press.</summary>
    internal const float LineScrollStep = 40;

    /// <summary>Share of the viewport height that a page step (PageUp/PageDown, wheel page) scrolls.</summary>
    internal const float PageScrollShare = 0.875f;

    private readonly PageId _id;
    private readonly InProcessConnection _connection;
    private readonly IPageFontSystem _fonts;
    private readonly ITextShaper _shaper;
    private readonly BrowsingContext _top;
    private readonly Dictionary<Element, BrowsingContext> _frames = [];

    private NavigationId _navigation;
    private bool _needsFrame;
    private bool _interactiveSent;
    private bool _completeSent;

    private IRenderSurface? _surface;
    private long _frameId;
    private FrameBufferHandle? _unackedFrame;
    private Point _publishedScroll;
    private Size _publishedDocumentSize;
    private CursorKind _cursor;
    private string? _pressedLink;
    private BrowsingContext? _pressedContext;
    private BrowsingContext? _focusedContext;

    // Phase timings of the current navigation (RenderTimings), reset by Navigate.
    private long _navigationStarted;
    private TimeSpan _parseTime;
    private TimeSpan _styleTime;
    private TimeSpan _layoutTime;
    private TimeSpan _paintTime;
    private TimeSpan _rasterTime;

    public Page(PageId id, int width, int height, float deviceScale, ProxySettings? proxy, EngineServices services,
        InProcessConnection connection)
    {
        _id = id;
        Proxy = ToProxyRoute(proxy);
        Services = services;
        _connection = connection;
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _fonts = services.Fonts.CreatePageFonts();
        _shaper = services.Shaper(_fonts);
        Images = new ImageCache(_fonts);
        LayoutEngine = services.Layout(new LayoutServices(_fonts, _shaper, services.LineBreaker, Images,
            services.FormattingContexts) { BidiResolver = services.BidiResolver, Frames = this });
        _top = new BrowsingContext(this, null, null) { Viewport = Viewport };
    }

    public PageId Id => _id;

    public EngineServices Services { get; }

    /// <summary>The page's images, shared by all its browsing contexts (one paint backend resolves them).</summary>
    public ImageCache Images { get; }

    /// <summary>The page's fonts with the web fonts of all its documents.</summary>
    public IPageFontSystem Fonts => _fonts;

    public ILayoutEngine LayoutEngine { get; }

    /// <summary>The proxy of the next navigation of any of the page's contexts.</summary>
    public ProxyRoute? Proxy { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public float DeviceScale { get; private set; }

    /// <summary>The top-level browsing context.</summary>
    internal BrowsingContext Top => _top;

    private Size Viewport => new(Width / DeviceScale, Height / DeviceScale);

    public void Resize(int width, int height, float deviceScale)
    {
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _top.Viewport = Viewport;
        _needsFrame = true;
    }

    /// <summary>Scrolls the top-level viewport to <paramref name="position"/> in CSS px; the rendering update clamps it.</summary>
    public void ScrollTo(Point position) => _top.ScrollTo(position);

    /// <summary>
    /// Wheel deltas follow the DOM: positive DeltaY scrolls down; Pixel deltas are in device px. The innermost context under
    /// the pointer that can still scroll that way scrolls; at its end the scroll goes to the context around it.
    /// </summary>
    public void Wheel(WheelInput wheel)
    {
        var path = Route(wheel.X, wheel.Y);
        for (var i = path.Count - 1; i >= 0; i--)
        {
            var context = path[i].Context;
            var factor = wheel.Mode switch
            {
                WheelDeltaMode.Line => LineScrollStep,
                WheelDeltaMode.Page => context.Viewport.Height * PageScrollShare,
                _ => 1 / DeviceScale,
            };
            if (context.ScrollTo(new Point(context.Scroll.X + wheel.DeltaX * factor, context.Scroll.Y + wheel.DeltaY * factor)))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Keys go to the focused context (the one clicked last): the arrow, page, Home and End keys scroll its viewport (DOM key
    /// names); Tab and Shift+Tab move its focus, Enter on a focused link follows it (<see cref="FollowLink"/>).
    /// </summary>
    public void Key(KeyInput key)
    {
        if (SelectionKey(key))
        {
            return;
        }

        if (key.Action != KeyAction.Down || key.Modifiers is not (Modifiers.None or Modifiers.Shift))
        {
            return;
        }

        var context = _focusedContext ?? _top;
        if (key.Key == "Tab" && context.Document is { } document)
        {
            context.Input.MoveFocus(document, backwards: key.Modifiers == Modifiers.Shift);
            return;
        }

        if (key.Key == "Enter" && key.Modifiers == Modifiers.None && context.Input.Focused is { } focused
            && context.BaseUrl is { } baseUrl && ResolveLink(focused, baseUrl) is { } focusedLink)
        {
            FollowLink(context, focused, focusedLink);
            return;
        }

        var scroll = context.Scroll;
        var page = context.Viewport.Height * PageScrollShare;
        Point? target = key.Key switch
        {
            "ArrowDown" => new Point(scroll.X, scroll.Y + LineScrollStep),
            "ArrowUp" => new Point(scroll.X, scroll.Y - LineScrollStep),
            "ArrowRight" => new Point(scroll.X + LineScrollStep, scroll.Y),
            "ArrowLeft" => new Point(scroll.X - LineScrollStep, scroll.Y),
            "PageDown" => new Point(scroll.X, scroll.Y + page),
            "PageUp" => new Point(scroll.X, scroll.Y - page),
            "Home" => new Point(scroll.X, 0),
            "End" => new Point(scroll.X, context.DocumentSize.Height),
            _ => null,
        };
        if (target is { } position)
        {
            context.ScrollTo(position);
        }
    }

    /// <summary>
    /// The pointer goes to the innermost context under it. Hover sets the cursor (<see cref="CursorOf"/>) and the hover chain
    /// of every context on the way (the iframe element in the contexts around it); a left press makes the chain active, moves
    /// the focus and makes the context the focused one; a left click on a link (press and release on the same link) follows
    /// it (<see cref="FollowLink"/>).
    /// </summary>
    public void Pointer(PointerInput pointer)
    {
        var path = pointer.Action == PointerAction.Leave ? [] : Route(pointer.X, pointer.Y);
        var (context, target) = path.Count > 0 ? (path[^1].Context, path[^1].Node) : (_top, null);
        var link = target is not null && context.BaseUrl is { } baseUrl ? ResolveLink(target, baseUrl) : null;
        foreach (var each in _top.Descendants())
        {
            each.Input.Hover(path.Find(step => step.Context == each).Node);
        }

        var cursor = CursorOf(target);
        if (cursor != _cursor)
        {
            _cursor = cursor;
            Publish(new CursorChanged(_id, cursor));
        }

        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                _pressedLink = link;
                _pressedContext = context;
                _focusedContext = context;
                context.Input.Press(target);
                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
                if (link is not null && link == _pressedLink && context == _pressedContext)
                {
                    FollowLink(context, target!, link);
                }

                _pressedLink = null;
                _pressedContext?.Input.Release();
                _pressedContext = null;
                break;

            case PointerAction.Leave:
                _pressedLink = null;
                _pressedContext?.Input.Release();
                _pressedContext = null;
                break;
        }

        SelectionPointer(pointer, context);
    }

    /// <summary>
    /// Follows a link of <paramref name="context"/>: the top-level context leaves every navigation to the host
    /// (<see cref="LinkClicked"/>). In an iframe the link navigates the iframe itself (no target, <c>_self</c>), the iframe
    /// around it (<c>_parent</c>, the host if that is the top level); <c>_top</c>, <c>_blank</c> and every other target
    /// name reach the host as <see cref="LinkClicked"/>.
    /// </summary>
    private void FollowLink(BrowsingContext context, Node node, string url)
    {
        var target = LinkElement(node)?.GetAttribute("target")?.Trim().ToLowerInvariant();
        var destination = context.IsTop ? null : target switch
        {
            null or "" or "_self" => context,
            "_parent" => context.Parent!.IsTop ? null : context.Parent,
            _ => null,
        };
        if (destination is null)
        {
            Publish(new LinkClicked(_id, url));
            return;
        }

        destination.Navigate(default, url, revalidate: false);
    }

    /// <summary>
    /// The URL of the link that contains <paramref name="node"/>: the href of its nearest <c>&lt;a href&gt;</c> (or
    /// <c>&lt;area href&gt;</c>) ancestor, resolved against <paramref name="baseUrl"/>. Null if there is none or the href
    /// is not a valid URL.
    /// </summary>
    internal static string? ResolveLink(Node? node, Url baseUrl) =>
        LinkElement(node)?.GetAttribute(AttributeNames.Href) is { } href && Url.TryParse(href.Trim(), baseUrl, out var url)
            ? url!.Href
            : null;

    /// <summary>
    /// The cursor over <paramref name="node"/> (the hit-tested node): the computed CSS cursor of its element (of the parent
    /// element for text). <c>auto</c> (CSS UI 4, §7.1.1) is the hand inside a link, the text cursor over text, otherwise the
    /// default arrow; nothing under the pointer is the default arrow.
    /// </summary>
    internal static CursorKind CursorOf(Node? node)
    {
        var element = node as Element ?? node?.ParentElement;
        var cursor = element is not null && ElementStyle.Of(element) is { } style ? style.Style.Cursor : Cursor.Auto;
        if (cursor != Cursor.Auto)
        {
            // CursorKind holds every CSS cursor keyword but auto, under the same names.
            return Enum.Parse<CursorKind>(cursor.ToString());
        }

        return LinkElement(node) is not null ? CursorKind.Pointer : node is Dom.Text ? CursorKind.Text : CursorKind.Default;
    }

    /// <summary>The nearest <c>&lt;a href&gt;</c> or <c>&lt;area href&gt;</c> of <paramref name="node"/> or its ancestors.</summary>
    internal static Element? LinkElement(Node? node)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element { IsHtml: true } element && element.LocalName is HtmlNames.A or HtmlNames.Area
                && element.HasAttribute(AttributeNames.Href))
            {
                return element;
            }
        }

        return null;
    }

    /// <summary>
    /// Publishes the page as text (<see cref="PageText"/>) from the fragments of the last frame: all empty while the page
    /// has no document, and without text and links until the document's first frame is laid out.
    /// </summary>
    public void PublishText(long requestId)
    {
        if (_top.Document is not { } document || _top.BaseUrl is not { } baseUrl)
        {
            Publish(new PageText(_id, requestId, string.Empty, string.Empty, string.Empty, []));
            return;
        }

        var (text, links) = _top.Fragments is { } fragments ? PageTextBuilder.Build(fragments, baseUrl) : (string.Empty, []);
        Publish(new PageText(_id, requestId, document.Title, document.Url.Href, text, links));
    }

    /// <summary>
    /// The contexts under a point of the viewport in device px, from the top level to the innermost, each with the node hit
    /// in it: where the hit node is an iframe with a laid-out document, the point continues into that document (moved to
    /// its content box and by its scroll position).
    /// </summary>
    internal List<(BrowsingContext Context, Node? Node)> Route(float deviceX, float deviceY)
    {
        var path = new List<(BrowsingContext, Node?)>();
        var context = _top;
        var point = new Point(deviceX / DeviceScale + context.Scroll.X, deviceY / DeviceScale + context.Scroll.Y);
        while (true)
        {
            if (context.Fragments is not { } fragments)
            {
                path.Add((context, null));
                return path;
            }

            var node = context.Pipeline.HitTest(fragments, point, context.Scroll);
            path.Add((context, node));
            if (node is not Element iframe || !_frames.TryGetValue(iframe, out var child) || child.Fragments is null
                || FrameRect(fragments, iframe) is not { } rect
                || point.X < rect.X || point.Y < rect.Y || point.X >= rect.X + rect.Width || point.Y >= rect.Y + rect.Height)
            {
                return path;
            }

            point = new Point(point.X - rect.X + child.Scroll.X, point.Y - rect.Y + child.Scroll.Y);
            context = child;
        }
    }

    /// <summary>
    /// The content box of the iframe <paramref name="element"/> in the coordinates of the document the fragments belong to
    /// (CSS px), from the box fragment of its replaced box; null if it has none. Transforms are not followed.
    /// </summary>
    internal static Rect? FrameRect(FragmentTree fragments, Element element) => FindFrame(fragments.Root, default, element);

    private static Rect? FindFrame(Fragment fragment, Point parentOrigin, Element element)
    {
        var origin = new Point(parentOrigin.X + fragment.Offset.X, parentOrigin.Y + fragment.Offset.Y);
        switch (fragment)
        {
            case BoxFragment box when box.Box is ReplacedBox && box.Node == element:
                return new Rect(origin.X + box.Border.Left + box.Padding.Left, origin.Y + box.Border.Top + box.Padding.Top,
                    Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right),
                    Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom));
            case BoxFragment box:
                foreach (var child in box.Children)
                {
                    if (FindFrame(child, origin, element) is { } found)
                    {
                        return found;
                    }
                }

                break;
            case LineFragment line:
                foreach (var child in line.Children)
                {
                    if (FindFrame(child, origin, element) is { } found)
                    {
                        return found;
                    }
                }

                break;
        }

        return null;
    }

    /// <summary>The proxy of the page's next navigations; the running navigations keep their proxy.</summary>
    public void SetProxy(ProxySettings? proxy) => Proxy = ToProxyRoute(proxy);

    /// <summary>The host's proxy settings as the request's proxy; the bypass list is split at commas and semicolons.</summary>
    internal static ProxyRoute? ToProxyRoute(ProxySettings? proxy) => proxy is not { } settings
        ? null
        : new ProxyRoute(settings.Scheme switch
        {
            ProxyScheme.Https => ProxyProtocol.Https,
            ProxyScheme.Socks5 => ProxyProtocol.Socks5,
            _ => ProxyProtocol.Http,
        }, settings.Host, settings.Port)
        {
            User = settings.User,
            Password = settings.Password,
            Bypass = (settings.Bypass ?? string.Empty).Split([',', ';'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        };

    public void Navigate(NavigationId navigation, string url) => Navigate(navigation, url, revalidate: false);

    /// <summary>Navigates to the current URL again; its loads revalidate what the HTTP cache holds.</summary>
    public void Reload(NavigationId navigation)
    {
        if (_top.CurrentUrl is { } url)
        {
            Navigate(navigation, url, revalidate: true);
        }
    }

    private void Navigate(NavigationId navigation, string url, bool revalidate)
    {
        _navigation = navigation;
        _navigationStarted = Stopwatch.GetTimestamp();
        _parseTime = _styleTime = _layoutTime = _paintTime = _rasterTime = TimeSpan.Zero;
        _top.Navigate(navigation, url, revalidate);
    }

    /// <summary>Cancels the running navigation and its outstanding loads, also those of the iframes.</summary>
    public void Stop() => _top.Stop();

    /// <summary>The shown top-level document as HTML; empty before the first document.</summary>
    public string SerializeDocument() => _top.Document is { } document ? HtmlSerializer.Serialize(document) : string.Empty;

    public void Acknowledge(long frameId)
    {
        if (frameId == _frameId && _unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }
    }

    /// <summary>
    /// The rendering update, run after every task of the engine thread: renders and delivers a frame if a document of the
    /// page changed and the host acknowledged the previous frame. Load state Complete goes out right before the frame that
    /// shows it, once the top-level document and the documents of all its iframes are loaded.
    /// </summary>
    public void RenderIfNeeded()
    {
        if (_top.Document is null || _unackedFrame is not null || Width <= 0 || Height <= 0)
        {
            return;
        }

        // Only documents that are laid out can ask for a frame: the document of an iframe without a content box (display:
        // none, 0×0) keeps its dirty flags until its iframe gets a size.
        if (!_needsFrame && !_top.Descendants().Any(context => context.Document is { } document && context.IsLaidOut
                && RenderingPipeline.NeedsUpdate(document)))
        {
            return;
        }

        _needsFrame = false;
        if (_top.AllLoaded && _interactiveSent && !_completeSent)
        {
            _completeSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Complete));
        }

        var size = new PixelSize(Width, Height);
        if (_surface is null || _surface.Size != size)
        {
            _surface?.Dispose();
            _surface = Services.Paint.CreateSurface(size);
        }

        LayOut(_top, Viewport);
        var fragments = _top.Fragments!;
        var stride = Width * 4;
        var handle = _connection.FrameBuffers.Allocate(stride, Height);
        var (paint, raster) = _top.Pipeline.Paint(fragments, _surface, DeviceScale, _connection.FrameBuffers.GetBuffer(handle), stride,
            _top.Scroll, _top.Selection.Range);
        _paintTime += paint;
        _rasterTime += raster;
        var documentSize = fragments.DocumentSize;
        if (documentSize != _publishedDocumentSize)
        {
            _publishedDocumentSize = documentSize;
            Publish(new DocumentSizeChanged(_id, documentSize.Width, documentSize.Height));
        }

        if (_top.Scroll != _publishedScroll)
        {
            _publishedScroll = _top.Scroll;
            Publish(new ScrollPositionChanged(_id, _top.Scroll.X, _top.Scroll.Y));
        }

        Services.Timings?.Invoke(_id, new RenderTimings(_parseTime, _styleTime, _layoutTime, _paintTime, _rasterTime,
            Stopwatch.GetElapsedTime(_navigationStarted)));
        _frameId++;
        _unackedFrame = handle;
        Publish(new FrameReady(_id, _frameId, Width, Height, DeviceScale, handle));

        // Interactive follows the script phases: the parser-blocking and the deferred scripts have run.
        if (!_interactiveSent && _top.ScriptsReady)
        {
            _interactiveSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Interactive));
            // Complete, if already reached, goes out with the next frame.
            _needsFrame |= _top.AllLoaded;
        }
    }

    /// <summary>
    /// Lays out a context and the nested contexts of its iframes: the nested documents first, at their iframe's size of the
    /// last layout (the iframe's box hands their fragments to this layout through <see cref="IFrameLookup"/>), then the
    /// document; if that moved an iframe's content box to another size, its document is laid out at the new size and the
    /// document once more (an iframe's size never depends on its document, so this settles).
    /// </summary>
    private void LayOut(BrowsingContext context, Size viewport)
    {
        context.Viewport = viewport;
        foreach (var child in context.Children)
        {
            if (child.Document is not null && child.Viewport is { Width: > 0, Height: > 0 })
            {
                LayOut(child, child.Viewport);
            }
        }

        LayOutDocument(context);
        var resized = false;
        foreach (var child in context.Children)
        {
            var size = child.Container is { } iframe && FrameRect(context.Fragments!, iframe) is { } rect
                ? new Size(rect.Width, rect.Height)
                : default;
            if (size == child.Viewport)
            {
                continue;
            }

            child.Viewport = size;
            if (child.Document is not null && size is { Width: > 0, Height: > 0 })
            {
                LayOut(child, size);
                resized = true;
            }
        }

        if (resized)
        {
            LayOutDocument(context);
        }
    }

    private void LayOutDocument(BrowsingContext context)
    {
        var (fragments, style, layout) = context.Pipeline.LayOut(context.Document!, context.Viewport, DeviceScale);
        _styleTime += style;
        _layoutTime += layout;
        context.Fragments = fragments;
        context.DocumentSize = fragments.DocumentSize;
        context.Scroll = RenderingPipeline.ClampScroll(context.Scroll, fragments.DocumentSize, context.Viewport);
    }

    public bool TryGetFrame(Element element, out FrameContent content)
    {
        if (_frames.TryGetValue(element, out var context) && context.Fragments is { } fragments)
        {
            content = new FrameContent(fragments, context.Scroll, context.Selection.Range);
            return true;
        }

        content = null!;
        return false;
    }

    /// <summary>Called by a context for the nested context it creates for an iframe.</summary>
    internal void Register(Element iframe, BrowsingContext context) => _frames[iframe] = context;

    internal void Unregister(Element iframe, BrowsingContext context)
    {
        if (_frames.TryGetValue(iframe, out var registered) && registered == context)
        {
            _frames.Remove(iframe);
        }

        if (_focusedContext == context)
        {
            _focusedContext = null;
        }

        if (_pressedContext == context)
        {
            _pressedContext = null;
            _pressedLink = null;
        }
    }

    /// <summary>Called by a context when its new document replaced the previous one.</summary>
    internal void DocumentShown(BrowsingContext context)
    {
        if (context.IsTop)
        {
            _pressedLink = null;
            _pressedContext = null;
            _focusedContext = null;
            ResetSelection();
            _publishedDocumentSize = default;
            _interactiveSent = false;
            _completeSent = false;
        }

        _needsFrame = true;
    }

    internal void RequestFrame() => _needsFrame = true;

    internal void AddParseTime(TimeSpan time) => _parseTime += time;

    internal void AddStyleTime(TimeSpan time) => _styleTime += time;

    public void Dispose()
    {
        _top.Dispose();
        _surface?.Dispose();
        _surface = null;
        if (_unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }

        (_shaper as IDisposable)?.Dispose();
        _fonts.Dispose();
    }

    internal void Publish(EngineMessage message) => _connection.Publish(message);
}
