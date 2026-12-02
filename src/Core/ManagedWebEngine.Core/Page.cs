using System.Diagnostics;
using System.Text;
using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// One page on the engine thread: navigation (load, parse, style sheets, web fonts, images), the load state, and the rendering
/// update with frame delivery (design sections 4.8 and 5). Every member runs on the engine thread.
/// </summary>
internal sealed partial class Page : IDisposable
{
    private const int MaxImportDepth = 5;

    /// <summary>CSS px per wheel line and per arrow key press.</summary>
    internal const float LineScrollStep = 40;

    /// <summary>Share of the viewport height that a page step (PageUp/PageDown, wheel page) scrolls.</summary>
    internal const float PageScrollShare = 0.875f;

    private readonly PageId _id;
    private readonly EngineServices _services;
    private readonly InProcessConnection _connection;
    private readonly ResourceLoader _loader;
    private readonly ImageCache _images;
    private readonly IPageFontSystem _fonts;
    private readonly ITextShaper _shaper;
    private readonly IStyleEngine _styleEngine;
    private readonly RenderingPipeline _pipeline;

    private CancellationTokenSource? _loading;
    private NavigationId _navigation;
    private string? _currentUrl;
    private Document? _document;
    private bool _needsFrame;
    private bool _loadsDone;
    private bool _interactiveSent;
    private bool _completeSent;
    private bool _scriptsReady;
    private ScriptRunner? _scripts;
    private AnimationTimeline? _animations;
    private bool _frameTickPending;

    private IRenderSurface? _surface;
    private long _frameId;
    private FrameBufferHandle? _unackedFrame;
    private Size _documentSize;
    private Url? _baseUrl;
    private FragmentTree? _fragments;
    private Point _scroll;
    private Point _publishedScroll;

    // The scroll offsets of the scroll containers per element (fragments are rebuilt), the containers of the last frame, the
    // container the keyboard scrolls (the last clicked one) and the scrollbar thumb being dragged.
    private readonly Dictionary<Node, Point> _elementScroll = [];
    private IReadOnlyList<ScrollContainer> _scrollContainers = [];
    private Element? _keyScrollTarget;
    private ScrollbarDrag? _drag;
    private CursorKind _cursor;
    private string? _pressedLink;
    private InputState _input = new();
    private ProxyRoute? _proxy;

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
        _proxy = ToProxyRoute(proxy);
        _services = services;
        _connection = connection;
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _loader = new ResourceLoader(services.Http, services.Cookies, services.HttpCache);
        _fonts = services.Fonts.CreatePageFonts();
        _shaper = services.Shaper(_fonts);
        _images = new ImageCache(_fonts);
        _styleEngine = services.StyleEngine(services.CssParser);
        var layout = services.Layout(new LayoutServices(_fonts, _shaper, services.LineBreaker, _images,
            services.FormattingContexts) { BidiResolver = services.BidiResolver });
        _pipeline = new RenderingPipeline(_styleEngine, layout, services.PaintPhase, services.Paint, _images, _images);
    }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public float DeviceScale { get; private set; }

    private StyleEnvironment StyleEnvironment =>
        new(new Size(Width / DeviceScale, Height / DeviceScale), DeviceScale);

    public void Resize(int width, int height, float deviceScale)
    {
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _needsFrame = true;
    }

    /// <summary>Scrolls the viewport to <paramref name="position"/> in CSS px; the rendering update clamps it.</summary>
    public void ScrollTo(Point position)
    {
        var clamped = RenderingPipeline.ClampScroll(position, _documentSize, Viewport);
        if (clamped != _scroll)
        {
            _scroll = clamped;
            _needsFrame = true;
        }
    }

    /// <summary>Wheel deltas follow the DOM: positive DeltaY scrolls down; Pixel deltas are in device px.</summary>
    /// <remarks>
    /// The wheel scrolls the innermost scroll container under the pointer that can still scroll in the wheel's direction,
    /// else the next one out, and the viewport last (scroll chaining).
    /// </remarks>
    public void Wheel(WheelInput wheel)
    {
        var target = NodeAt(wheel.X, wheel.Y);
        for (var element = target as Element ?? target?.ParentElement; element is not null; element = element.ParentElement)
        {
            if (ContainerOf(element) is not { } container)
            {
                continue;
            }

            var factor = WheelFactor(wheel.Mode, container.Fragment.Scrollport.Height);
            if (ScrollContainerBy(container, new Point(wheel.DeltaX * factor, wheel.DeltaY * factor)))
            {
                return;
            }
        }

        var viewportFactor = WheelFactor(wheel.Mode, Viewport.Height);
        ScrollTo(new Point(_scroll.X + wheel.DeltaX * viewportFactor, _scroll.Y + wheel.DeltaY * viewportFactor));
    }

    private float WheelFactor(WheelDeltaMode mode, float pageHeight) => mode switch
    {
        WheelDeltaMode.Line => LineScrollStep,
        WheelDeltaMode.Page => pageHeight * PageScrollShare,
        _ => 1 / DeviceScale,
    };

    /// <summary>The scroll offset of a scroll container's element (CSS px); 0 for none.</summary>
    internal Point ElementScrollOffset(Element element) => _elementScroll.TryGetValue(element, out var offset) ? offset : default;

    /// <summary>The scroll container of the last frame for <paramref name="element"/>; null if it is none.</summary>
    private ScrollContainer? ContainerOf(Element element)
    {
        foreach (var container in _scrollContainers)
        {
            if (container.Element == element)
            {
                return container;
            }
        }

        return null;
    }

    /// <summary>
    /// Scrolls a container by <paramref name="delta"/> along the axes the user may scroll it in; false if it cannot move
    /// that way (at the end of its range, or not user-scrollable), so the delta goes on to the next container out.
    /// </summary>
    private bool ScrollContainerBy(ScrollContainer container, Point delta)
    {
        var current = ElementScrollOffset(container.Element);
        var target = new Point(container.UserScrollableX ? current.X + delta.X : current.X,
            container.UserScrollableY ? current.Y + delta.Y : current.Y);
        return SetElementScroll(container, target);
    }

    /// <summary>Sets a container's offset, clamped to its range; false if that did not change it.</summary>
    private bool SetElementScroll(ScrollContainer container, Point offset)
    {
        var current = ElementScrollOffset(container.Element);
        var clamped = container.Clamp(offset);
        if (clamped == current)
        {
            return false;
        }

        _elementScroll[container.Element] = clamped;
        _needsFrame = true;
        return true;
    }

    /// <summary>
    /// Scrolls the focused or last clicked scroll container, else the viewport, with the arrow, page, Home, End and space keys
    /// (DOM key names; Shift+Space pages up) when no text field has the focus (a focused field takes them, Page.Forms.cs);
    /// Tab and Shift+Tab move the focus, Enter on a focused link reports <see cref="LinkClicked"/>.
    /// </summary>
    public void Key(KeyInput key)
    {
        if (FieldKey(key) || SelectionKey(key))
        {
            return;
        }

        if (key.Action != KeyAction.Down || key.Modifiers is not (Modifiers.None or Modifiers.Shift))
        {
            return;
        }

        if (key.Key == "Tab" && _document is { } document)
        {
            _input.MoveFocus(document, backwards: key.Modifiers == Modifiers.Shift);
            UpdateCaret();
            return;
        }

        if (key.Key == "Enter" && key.Modifiers == Modifiers.None && _input.Focused is { } focused && _baseUrl is { } baseUrl
            && ResolveLink(focused, baseUrl) is { } focusedLink)
        {
            Publish(new LinkClicked(_id, focusedLink));
            return;
        }

        // Space and Shift+Space page like PageDown and PageUp.
        var name = key.Key == " " ? key.Modifiers == Modifiers.Shift ? "PageUp" : "PageDown" : key.Key;
        if (KeyScrollContainer(name))
        {
            return;
        }

        var page = Viewport.Height * PageScrollShare;
        Point? target = name switch
        {
            "ArrowDown" => new Point(_scroll.X, _scroll.Y + LineScrollStep),
            "ArrowUp" => new Point(_scroll.X, _scroll.Y - LineScrollStep),
            "ArrowRight" => new Point(_scroll.X + LineScrollStep, _scroll.Y),
            "ArrowLeft" => new Point(_scroll.X - LineScrollStep, _scroll.Y),
            "PageDown" => new Point(_scroll.X, _scroll.Y + page),
            "PageUp" => new Point(_scroll.X, _scroll.Y - page),
            "Home" => new Point(_scroll.X, 0),
            "End" => new Point(_scroll.X, _documentSize.Height),
            _ => null,
        };
        if (target is { } position)
        {
            ScrollTo(position);
        }
    }

    /// <summary>
    /// The keyboard scrolls the focused element's or the last clicked scroll container (the innermost around it that can still
    /// move that way); false if none can, so the viewport scrolls.
    /// </summary>
    private bool KeyScrollContainer(string key)
    {
        for (var element = _input.Focused ?? _keyScrollTarget; element is not null; element = element.ParentElement)
        {
            if (ContainerOf(element) is not { } container)
            {
                continue;
            }

            var current = ElementScrollOffset(container.Element);
            var max = container.Fragment.MaxScrollOffset;
            var page = container.Fragment.Scrollport.Height * PageScrollShare;
            Point? target = key switch
            {
                "ArrowDown" => new Point(current.X, current.Y + LineScrollStep),
                "ArrowUp" => new Point(current.X, current.Y - LineScrollStep),
                "ArrowRight" => new Point(current.X + LineScrollStep, current.Y),
                "ArrowLeft" => new Point(current.X - LineScrollStep, current.Y),
                "PageDown" => new Point(current.X, current.Y + page),
                "PageUp" => new Point(current.X, current.Y - page),
                "Home" => new Point(current.X, 0),
                "End" => new Point(current.X, max.Y),
                _ => null,
            };
            if (target is null)
            {
                return false;
            }

            if (ScrollContainerBy(container, new Point(target.Value.X - current.X, target.Value.Y - current.Y)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A left press on a scroll container's scrollbar: on the thumb it starts dragging it, on the track it pages towards the
    /// press. True if the press hit a scrollbar that is not covered or clipped away there.
    /// </summary>
    private bool ScrollbarPress(float deviceX, float deviceY)
    {
        var viewportPoint = new Point(deviceX / DeviceScale, deviceY / DeviceScale);
        for (var i = _scrollContainers.Count - 1; i >= 0; i--)
        {
            var container = _scrollContainers[i];
            var point = container.InFixed ? viewportPoint : new Point(viewportPoint.X + _scroll.X, viewportPoint.Y + _scroll.Y);
            var local = new Point(point.X - container.Origin.X, point.Y - container.Origin.Y);
            var box = container.Fragment;
            var offset = ElementScrollOffset(container.Element);
            var onBar = Scrollbars.VerticalTrack(box) is { } bar && Inside(bar, local)
                || Scrollbars.HorizontalTrack(box) is { } across && Inside(across, local);
            // A bar counts only where the container itself is hit there: not under a box that covers it, not clipped away
            // by an outer scroll container.
            if (!onBar || NodeAt(deviceX, deviceY) != container.Element)
            {
                continue;
            }

            if (Scrollbars.VerticalTrack(box) is { } vertical && Inside(vertical, local))
            {
                if (Scrollbars.VerticalThumb(box, offset.Y) is { } thumb && Inside(thumb, local))
                {
                    _drag = new ScrollbarDrag(container, Vertical: true, local.Y, offset,
                        Scrollbars.ScrollPerThumbPixel(vertical.Height, box.Scrollport.Height, box.MaxScrollOffset.Y));
                }
                else if (Scrollbars.VerticalThumb(box, offset.Y) is { } before)
                {
                    var step = box.Scrollport.Height * PageScrollShare;
                    SetElementScroll(container, new Point(offset.X, offset.Y + (local.Y < before.Y ? -step : step)));
                }

                return true;
            }

            if (Scrollbars.HorizontalTrack(box) is { } horizontal && Inside(horizontal, local))
            {
                if (Scrollbars.HorizontalThumb(box, offset.X) is { } thumb && Inside(thumb, local))
                {
                    _drag = new ScrollbarDrag(container, Vertical: false, local.X, offset,
                        Scrollbars.ScrollPerThumbPixel(horizontal.Width, box.Scrollport.Width, box.MaxScrollOffset.X));
                }
                else if (Scrollbars.HorizontalThumb(box, offset.X) is { } before)
                {
                    var step = box.Scrollport.Width * PageScrollShare;
                    SetElementScroll(container, new Point(offset.X + (local.X < before.X ? -step : step), offset.Y));
                }

                return true;
            }
        }

        return false;

        static bool Inside(Rect rect, Point p) => p.X >= rect.X && p.Y >= rect.Y && p.X < rect.X + rect.Width && p.Y < rect.Y + rect.Height;
    }

    /// <summary>The pointer moved while a thumb is dragged: the content follows by the thumb's scale.</summary>
    private void ScrollbarDragMove(ScrollbarDrag drag, float deviceX, float deviceY)
    {
        var viewportPoint = new Point(deviceX / DeviceScale, deviceY / DeviceScale);
        var container = drag.Container;
        var point = container.InFixed ? viewportPoint : new Point(viewportPoint.X + _scroll.X, viewportPoint.Y + _scroll.Y);
        var moved = drag.Vertical ? point.Y - container.Origin.Y - drag.Start : point.X - container.Origin.X - drag.Start;
        var target = drag.Vertical
            ? new Point(drag.StartOffset.X, drag.StartOffset.Y + moved * drag.ScrollPerPixel)
            : new Point(drag.StartOffset.X + moved * drag.ScrollPerPixel, drag.StartOffset.Y);
        // The container of the frame the drag started in: its element is the key, its range the last frame's.
        SetElementScroll(ContainerOf(container.Element) ?? container, target);
    }

    /// <summary>A thumb being dragged: the axis, where along it the press was (container space) and the offset then.</summary>
    private sealed record ScrollbarDrag(ScrollContainer Container, bool Vertical, float Start, Point StartOffset, float ScrollPerPixel);

    /// <summary>
    /// Hover sets the cursor (<see cref="CursorOf"/>) and the hover chain; a left press makes the chain active and moves the
    /// focus; a left click on a link (press and release on the same link) reports <see cref="LinkClicked"/> and leaves the
    /// navigation to the host.
    /// </summary>
    public void Pointer(PointerInput pointer)
    {
        if (_drag is { } drag)
        {
            switch (pointer.Action)
            {
                // A move without the left button: it was released outside the view, the drag ends.
                case PointerAction.Move when (pointer.Buttons & MouseButtons.Left) == 0:
                    _drag = null;
                    break;
                case PointerAction.Move:
                    ScrollbarDragMove(drag, pointer.X, pointer.Y);
                    return;
                case PointerAction.Up:
                    _drag = null;
                    return;
                case PointerAction.Leave:
                    // The pointer left the view while dragging: the drag goes on until the button is released.
                    return;
            }
        }

        if (pointer.Action == PointerAction.Down && pointer.Button == MouseButton.Left && ScrollbarPress(pointer.X, pointer.Y))
        {
            return;
        }

        var target = pointer.Action == PointerAction.Leave ? null : NodeAt(pointer.X, pointer.Y);
        var link = target is not null && _baseUrl is { } baseUrl ? ResolveLink(target, baseUrl) : null;
        _input.Hover(target);
        var cursor = CursorOf(target);
        if (cursor != _cursor)
        {
            _cursor = cursor;
            Publish(new CursorChanged(_id, cursor));
        }

        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                _keyScrollTarget = target as Element ?? target?.ParentElement;
                _pressedLink = link;
                _input.Press(target);
                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
                if (link is not null && link == _pressedLink)
                {
                    Publish(new LinkClicked(_id, link));
                }

                _pressedLink = null;
                _input.Release();
                break;

            case PointerAction.Leave:
                _pressedLink = null;
                _input.Release();
                break;
        }

        SelectionPointer(pointer);
        FieldPointer(pointer);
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
        if (_document is not { } document || _baseUrl is not { } baseUrl)
        {
            Publish(new PageText(_id, requestId, string.Empty, string.Empty, string.Empty, []));
            return;
        }

        var (text, links) = _fragments is { } fragments ? PageTextBuilder.Build(fragments, baseUrl) : (string.Empty, []);
        Publish(new PageText(_id, requestId, document.Title, document.Url.Href, text, links));
    }

    private Size Viewport => new(Width / DeviceScale, Height / DeviceScale);

    private Node? NodeAt(float deviceX, float deviceY)
    {
        if (_fragments is not { } fragments)
        {
            return null;
        }

        var point = new Point(deviceX / DeviceScale + _scroll.X, deviceY / DeviceScale + _scroll.Y);
        return _pipeline.HitTest(fragments, point, _scroll, _elementScroll);
    }

    /// <summary>The proxy of the page's next navigation; the running navigation keeps its proxy.</summary>
    public void SetProxy(ProxySettings? proxy) => _proxy = ToProxyRoute(proxy);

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
        if (_currentUrl is { } url)
        {
            Navigate(navigation, url, revalidate: true);
        }
    }

    private void Navigate(NavigationId navigation, string url, bool revalidate)
    {
        Stop();
        _loader.Revalidate = revalidate;
        // Every request of this navigation (document, style sheets, images) goes through the page's proxy of now.
        _loader.Proxy = _proxy;
        var loading = new CancellationTokenSource();
        _loading = loading;
        _navigation = navigation;
        _currentUrl = url;
        _navigationStarted = Stopwatch.GetTimestamp();
        _parseTime = _styleTime = _layoutTime = _paintTime = _rasterTime = TimeSpan.Zero;
        _ = NavigateAsync(navigation, url, loading.Token);
    }

    /// <summary>Cancels the running navigation and its outstanding loads.</summary>
    public void Stop()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
    }

    /// <summary>The shown document as HTML; empty before the first document.</summary>
    public string SerializeDocument() => _document is { } document ? HtmlSerializer.Serialize(document) : string.Empty;

    public void Acknowledge(long frameId)
    {
        if (frameId == _frameId && _unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }
    }

    /// <summary>
    /// The rendering update, run after every task of the engine thread: renders and delivers a frame if the page changed and
    /// the host acknowledged the previous frame. Load state Complete goes out right before the frame that shows it.
    /// </summary>
    public void RenderIfNeeded()
    {
        if (_document is not { } document || _unackedFrame is not null || Width <= 0 || Height <= 0)
        {
            return;
        }

        if (!_needsFrame && !RenderingPipeline.NeedsUpdate(document))
        {
            return;
        }

        _needsFrame = false;
        if (_loadsDone && _interactiveSent && !_completeSent)
        {
            _completeSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Complete));
        }

        var size = new PixelSize(Width, Height);
        if (_surface is null || _surface.Size != size)
        {
            _surface?.Dispose();
            _surface = _services.Paint.CreateSurface(size);
        }

        var stride = Width * 4;
        var handle = _connection.FrameBuffers.Allocate(stride, Height);
        var rendered = _pipeline.Update(document, _surface, DeviceScale, _connection.FrameBuffers.GetBuffer(handle), stride, _scroll,
            _selection.Range, _elementScroll, _animations);
        _animations?.Events.Clear();
        AnimatesAfterLastFrame = _animations is { NeedsFrames: true };
        if (AnimatesAfterLastFrame)
        {
            ScheduleFrameTick();
        }

        _fragments = rendered.Fragments;
        _scrollContainers = rendered.ScrollContainers;
        _scroll = rendered.Scroll;
        _styleTime += rendered.Style;
        _layoutTime += rendered.Layout;
        _paintTime += rendered.Paint;
        _rasterTime += rendered.Raster;
        var documentSize = rendered.Fragments.DocumentSize;
        if (documentSize != _documentSize)
        {
            _documentSize = documentSize;
            Publish(new DocumentSizeChanged(_id, documentSize.Width, documentSize.Height));
        }

        if (_scroll != _publishedScroll)
        {
            _publishedScroll = _scroll;
            Publish(new ScrollPositionChanged(_id, _scroll.X, _scroll.Y));
        }

        _services.Timings?.Invoke(_id, new RenderTimings(_parseTime, _styleTime, _layoutTime, _paintTime, _rasterTime,
            Stopwatch.GetElapsedTime(_navigationStarted)));
        _frameId++;
        _unackedFrame = handle;
        Publish(new FrameReady(_id, _frameId, Width, Height, DeviceScale, handle));

        // Interactive follows the script phases: the parser-blocking and the deferred scripts have run.
        if (!_interactiveSent && _scriptsReady)
        {
            _interactiveSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Interactive));
            // Complete, if already reached, goes out with the next frame.
            _needsFrame |= _loadsDone;
        }
    }

    /// <summary>
    /// Whether the timeline asked for another animation frame when the last frame was rendered (tests: an idle page asks for
    /// none). It changes only with the next frame, which waits for the host's FrameAck.
    /// </summary>
    internal bool AnimatesAfterLastFrame { get; private set; }

    // The frame clock (#1184): while something animates, a frame about every 16 ms, still only after the host acknowledged
    // the previous one (RenderIfNeeded waits for FrameAck); nothing while the page is idle.
    private void ScheduleFrameTick()
    {
        if (_frameTickPending)
        {
            return;
        }

        _frameTickPending = true;
        var document = _document;
        _ = TickAsync();

        async Task TickAsync()
        {
            await Task.Delay(FrameInterval);
            _frameTickPending = false;
            if (_document == document && document is not null)
            {
                _needsFrame = true;
            }
        }
    }

    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    public void Dispose()
    {
        Stop();
        StopCaret();
        _scripts?.Dispose();
        _scripts = null;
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

    private void Publish(EngineMessage message) => _connection.Publish(message);

    private async Task NavigateAsync(NavigationId navigation, string urlText, CancellationToken cancellationToken)
    {
        try
        {
            Publish(new NavigationStarted(_id, navigation, urlText));
            Publish(new LoadStateChanged(_id, navigation, LoadState.Loading));

            if (!Url.TryParse(urlText, null, out var url))
            {
                await ShowErrorAsync(navigation, urlText, null, NavigationError.InvalidUrl, "The address is not a valid URL.",
                    cancellationToken);
                return;
            }

            LoadedResource resource;
            try
            {
                resource = await _loader.LoadAsync(url!, RequestDestination.Document, CookieContext.Navigation, cancellationToken);
            }
            catch (NetException exception)
            {
                await ShowErrorAsync(navigation, urlText, url, ErrorOf(exception.Kind), exception.Message, cancellationToken);
                return;
            }

            if (!IsHtml(resource.MimeType))
            {
                await ShowErrorAsync(navigation, urlText, resource.Url, NavigationError.Other,
                    $"The content type \"{resource.MimeType ?? "unknown"}\" cannot be shown.", cancellationToken);
                return;
            }

            var options = new HtmlParseOptions(resource.Url) { TransportEncoding = resource.Charset };
            var (parsed, parseTime) = await Task.Run(() => TimedParse(resource.Body, options), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _parseTime += parseTime;
            Publish(new NavigationCommitted(_id, navigation, resource.Url.Href, resource.Status));
            await ShowDocumentAsync(parsed.Document, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Publish(new NavigationFailed(_id, navigation, urlText, NavigationError.Cancelled, "The navigation was cancelled."));
        }
        catch (Exception exception)
        {
            Publish(new EngineFault(_id, $"Navigation to {urlText} failed: {exception.Message}"));
        }
    }

    /// <summary>Parses the document and measures how long it took (runs on the thread pool).</summary>
    private (HtmlParseResult Result, TimeSpan Time) TimedParse(byte[] bytes, HtmlParseOptions options)
    {
        var start = Stopwatch.GetTimestamp();
        var result = _services.Html.ParseDocument(bytes, options);
        return (result, Stopwatch.GetElapsedTime(start));
    }

    /// <summary>Reports the failure and shows the engine's own error page in place of the document.</summary>
    private async Task ShowErrorAsync(NavigationId navigation, string urlText, Url? url, NavigationError error, string message,
        CancellationToken cancellationToken)
    {
        Publish(new NavigationFailed(_id, navigation, urlText, error, message));
        Url.TryParse("about:blank", null, out var blank);
        var bytes = ErrorPage.Build(urlText, "This page cannot be shown", message);
        var (parsed, parseTime) = await Task.Run(() => TimedParse(bytes, new HtmlParseOptions(url ?? blank!)), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _parseTime += parseTime;
        await ShowDocumentAsync(parsed.Document, cancellationToken);
    }

    /// <summary>
    /// Hands the document to the page: style sheets first, then the document becomes the page's (so the first rendering
    /// update already has its sheets), then web fonts and images; Complete when all are done. Until then the previous
    /// document stays. Text is laid out with the fallback fonts until its web font arrives, then laid out again.
    /// </summary>
    private async Task ShowDocumentAsync(Document document, CancellationToken cancellationToken)
    {
        var baseUrl = BaseUrlOf(document);
        Publish(new TitleChanged(_id, document.Title));

        var sheets = await LoadStyleSheetsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _styleEngine.SetStyleSheets(document, sheets);

        _document = document;
        var started = _navigationStarted;
        _animations = new AnimationTimeline(_styleEngine, () => Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            _services.AnimationTime?.TotalMilliseconds);
        _documentSize = default;
        _baseUrl = baseUrl;
        _fragments = null;
        _scroll = default;
        _elementScroll.Clear();
        _scrollContainers = [];
        _keyScrollTarget = null;
        _drag = null;
        _pressedLink = null;
        _input = new InputState();
        StopCaret();
        ResetSelection();
        _loadsDone = false;
        _scriptsReady = false;
        _scripts?.Dispose();
        _scripts = null;
        _interactiveSent = false;
        _completeSent = false;
        _images.Clear();
        _images.BaseUrl = baseUrl;
        _fonts.Clear();
        _needsFrame = true;

        // The computed styles name the background images; the first rendering update runs while the images load.
        var styleStart = Stopwatch.GetTimestamp();
        _styleEngine.UpdateStyles(document, StyleEnvironment);
        _styleTime += Stopwatch.GetElapsedTime(styleStart);
        Autofocus(document);
        var imageUrls = CollectImageUrls(document, baseUrl);
        var images = Task.WhenAll(imageUrls.Select(url => LoadImageAsync(document, url, cancellationToken))
            .Concat(sheets.SelectMany(sheet => FontFaces(sheet.Rules)).Select(rule => LoadFontAsync(document, rule, cancellationToken))));

        // Whole-document parsing (Q13): the parser-blocking scripts run now in document order, then the deferred ones;
        // async scripts run as they arrive. Complete waits for the async scripts, the images and the web fonts.
        var asyncScripts = await RunScriptsAsync(document, baseUrl, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _scriptsReady = true;
        _needsFrame = true;

        await Task.WhenAll(images, asyncScripts);
        cancellationToken.ThrowIfCancellationRequested();

        _loadsDone = true;
        _needsFrame = true;
    }

    // The @font-face rules of a sheet, also those inside cascade layers (an imported sheet with layer() is one) and
    // inside @supports blocks whose condition holds (#1146).
    private static IEnumerable<FontFaceRule> FontFaces(IEnumerable<CssRule> rules) => rules.SelectMany(rule => rule switch
    {
        FontFaceRule face => [face],
        LayerBlockRule layer => FontFaces(layer.Rules),
        SupportsRule { Supported: true } supports => FontFaces(supports.Rules),
        _ => Enumerable.Empty<FontFaceRule>(),
    });

    /// <summary>
    /// Collects the document's scripts and import maps, starts fetching the external scripts, runs the parser-blocking
    /// classic scripts in document order and then the deferred ones: classic <c>defer</c> scripts and module scripts without
    /// <c>async</c>, in document order (HTML "prepare the script element"). Returns the task of the async scripts (classic
    /// and module), which run whenever they arrive.
    /// </summary>
    private async Task<Task> RunScriptsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        if (_services.Script is not { } engine)
        {
            return Task.CompletedTask;
        }

        var importMap = new ImportMap();
        var blocking = new List<Task<ScriptSource?>>();
        var deferred = new List<(Task<ScriptSource?> Fetch, bool Module, bool Inline)>();
        var asynchronous = new List<Task>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName != HtmlNames.Script)
            {
                continue;
            }

            ScriptRunner? created = null;
            var scripts = _scripts ??= created = new ScriptRunner(engine, document, _services.CssParser, _styleEngine, _services.ScriptLimits,
                (level, text, source, line) => Publish(new ConsoleMessage(_id, level, text, source, line)),
                (specifier, referrer) => ResolveModule(importMap, specifier, referrer, document, baseUrl),
                (url, timeLeft) => LoadModule(created!, url, timeLeft, document, cancellationToken));
            var kind = ScriptKindOf(element);
            if (kind == ScriptKind.ImportMap)
            {
                var error = element.HasAttribute("src")
                    ? "External import maps are not supported; the import map was skipped."
                    : importMap.Add(element.TextContent ?? string.Empty, baseUrl);
                if (error is not null)
                {
                    scripts.Log(ConsoleLevel.Error, error, document.Url.Href);
                }

                continue;
            }

            // nomodule holds back classic scripts only: a browser that runs modules does not need the fallback.
            if (kind == ScriptKind.Data || (kind == ScriptKind.Classic && element.HasAttribute("nomodule")))
            {
                continue;
            }

            var module = kind == ScriptKind.Module;
            Task<ScriptSource?> fetch;
            var src = element.GetAttribute("src");
            var inline = src is null;
            if (inline)
            {
                var text = element.TextContent ?? string.Empty;
                fetch = Task.FromResult<ScriptSource?>(new ScriptSource(text, document.Url.Href));
                if (!module)
                {
                    blocking.Add(fetch);
                    continue;
                }
            }
            else if (src!.Trim().Length == 0 || !Url.TryParse(src.Trim(), baseUrl, out var url))
            {
                scripts.Log(ConsoleLevel.Error, $"The script source \"{src}\" is not a valid URL.", document.Url.Href);
                continue;
            }
            else
            {
                fetch = FetchScriptAsync(scripts, url!, element.GetAttribute("charset"), document, module, cancellationToken);
            }

            // Module scripts are deferred unless async; for classic scripts, defer counts only with src.
            if (element.HasAttribute("async"))
            {
                asynchronous.Add(RunWhenFetchedAsync(scripts, fetch, module, inline, document, cancellationToken));
            }
            else if (module || element.HasAttribute("defer"))
            {
                deferred.Add((fetch, module, inline));
            }
            else
            {
                blocking.Add(fetch);
            }
        }

        foreach (var (fetch, module, inline) in blocking.Select(fetch => (fetch, false, false)).Concat(deferred))
        {
            var source = await fetch;
            cancellationToken.ThrowIfCancellationRequested();
            if (source is not null && _document == document)
            {
                RunScript(_scripts, source, module, inline);
            }
        }

        return Task.WhenAll(asynchronous);
    }

    private static void RunScript(ScriptRunner? scripts, ScriptSource source, bool module, bool inline)
    {
        if (module)
        {
            scripts?.RunModule(source, inline);
        }
        else
        {
            scripts?.Run(source);
        }
    }

    private async Task RunWhenFetchedAsync(ScriptRunner scripts, Task<ScriptSource?> fetch, bool module, bool inline, Document document,
        CancellationToken cancellationToken)
    {
        // An inline async module script does not run during the collection: it runs as a task of its own, like a fetch that arrived.
        await Task.Yield();
        var source = await fetch;
        if (source is not null && !cancellationToken.IsCancellationRequested && _document == document)
        {
            RunScript(scripts, source, module, inline);
        }
    }

    /// <summary>
    /// A module specifier from a module or script at <paramref name="referrer"/> through the document's import map; the
    /// document's own scripts (its URL) resolve against its base URL.
    /// </summary>
    private static string? ResolveModule(ImportMap importMap, string specifier, string referrer, Document document, Url baseUrl)
    {
        var referrerUrl = referrer == document.Url.Href ? baseUrl : Url.TryParse(referrer, null, out var parsed) ? parsed! : baseUrl;
        return importMap.Resolve(specifier, referrerUrl)?.Href;
    }

    /// <summary>
    /// A module script the realm needs now, while it evaluates a module graph. The fetch runs off the engine thread (the
    /// loader's continuations must not wait for the blocked engine thread), and the engine thread waits for it at most
    /// <paramref name="timeLeft"/>, the time left of the running script's time limit: the engine thread is shared by every
    /// page, so a server that does not answer must not hold it.
    /// </summary>
    private ScriptSource? LoadModule(ScriptRunner scripts, string href, TimeSpan? timeLeft, Document document,
        CancellationToken cancellationToken)
    {
        if (!Url.TryParse(href, null, out var url))
        {
            return null;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var fetch = Task.Run(() => _loader.LoadAsync(url!, RequestDestination.Other, CookieContext.Subresource(document.Url), limit.Token),
            limit.Token);
        bool arrived;
        try
        {
            arrived = fetch.Wait(timeLeft ?? Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (AggregateException)
        {
            arrived = true;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        if (!arrived)
        {
            // Also a transport that ignores the token cannot hold the engine thread: the late result is dropped.
            limit.Cancel();
            _ = fetch.ContinueWith(static task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted);
            scripts.Log(ConsoleLevel.Error, $"Failed to load the module script {href}: no response within the script time limit.", href);
            return null;
        }

        LoadedResource resource;
        try
        {
            resource = fetch.GetAwaiter().GetResult();
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the module script {href}: {exception.Message}", href);
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        return ScriptFromResource(scripts, url!, resource, null, document, module: true);
    }

    /// <summary>
    /// An external script. A classic script is decoded with a byte order mark, else the response's charset, else the
    /// element's charset attribute, else the document's encoding; a module script always as UTF-8. A failed load is reported
    /// to the console and gives null.
    /// </summary>
    private async Task<ScriptSource?> FetchScriptAsync(ScriptRunner scripts, Url url, string? charsetAttribute, Document document, bool module,
        CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Other, CookieContext.Subresource(document.Url), cancellationToken);
        }
        catch (NetException exception)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the {(module ? "module " : string.Empty)}script {url.Href}: {exception.Message}", url.Href);
            return null;
        }

        return ScriptFromResource(scripts, url, resource, charsetAttribute, document, module);
    }

    private static ScriptSource? ScriptFromResource(ScriptRunner scripts, Url url, LoadedResource resource, string? charsetAttribute,
        Document document, bool module)
    {
        var what = module ? "module script" : "script";
        if (resource.Status is < 200 or >= 300)
        {
            scripts.Log(ConsoleLevel.Error, $"Failed to load the {what} {url.Href}: HTTP status {resource.Status}.", url.Href);
            return null;
        }

        if (module)
        {
            // A module is keyed by the requested URL (HTML module map); its imports resolve against the response URL.
            return new ScriptSource(DecodeText(resource.Body, "utf-8"), url.Href,
                BaseUrl: resource.Url.Equals(url) ? null : resource.Url.Href);
        }

        var charset = resource.Charset ?? (string.IsNullOrWhiteSpace(charsetAttribute) ? document.CharacterSet : charsetAttribute.Trim());
        return new ScriptSource(DecodeText(resource.Body, charset), resource.Url.Href);
    }

    private enum ScriptKind { Classic, Module, ImportMap, Data }

    private static readonly HashSet<string> JavaScriptMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/ecmascript", "application/javascript", "application/x-ecmascript", "application/x-javascript",
        "text/ecmascript", "text/javascript", "text/javascript1.0", "text/javascript1.1", "text/javascript1.2",
        "text/javascript1.3", "text/javascript1.4", "text/javascript1.5", "text/jscript", "text/livescript",
        "text/x-ecmascript", "text/x-javascript",
    };

    /// <summary>The script's type (HTML "prepare the script element"): classic, module, import map, or a data block that never runs.</summary>
    private static ScriptKind ScriptKindOf(Element script)
    {
        var type = script.GetAttribute("type");
        var language = script.GetAttribute("language");
        if (type is null ? string.IsNullOrEmpty(language) : type.Length == 0)
        {
            return ScriptKind.Classic;
        }

        var essence = (type ?? "text/" + language).Trim(' ', '\t', '\n', '\f', '\r');
        if (JavaScriptMimeTypes.Contains(essence))
        {
            return ScriptKind.Classic;
        }

        return essence.ToLowerInvariant() switch
        {
            "module" => ScriptKind.Module,
            "importmap" => ScriptKind.ImportMap,
            _ => ScriptKind.Data,
        };
    }

    private async Task<IReadOnlyList<StyleSheet>> LoadStyleSheetsAsync(Document document, Url baseUrl, CancellationToken cancellationToken)
    {
        // <style> and <link rel=stylesheet> in document order; linked sheets load in parallel.
        var pending = new List<Task<List<StyleSheet>>>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Style && !IsPrintOnly(element))
            {
                var sheet = ParseSheet(element.TextContent ?? string.Empty, baseUrl, document.Mode);
                pending.Add(WithImportsAsync(sheet, document, 0, cancellationToken));
            }
            else if (element.LocalName == HtmlNames.Link && IsStyleSheetLink(element) && !IsPrintOnly(element)
                && element.GetAttribute("href") is { Length: > 0 } href && Url.TryParse(href, baseUrl, out var url))
            {
                pending.Add(LoadSheetAsync(url!, document, 0, cancellationToken));
            }
        }

        var sheets = new List<StyleSheet>();
        foreach (var task in pending)
        {
            sheets.AddRange(await task);
        }

        return sheets;
    }

    /// <summary>A linked or imported sheet with its imports before it; empty if it cannot be loaded.</summary>
    private async Task<List<StyleSheet>> LoadSheetAsync(Url url, Document document, int depth, CancellationToken cancellationToken)
    {
        LoadedResource resource;
        try
        {
            resource = await _loader.LoadAsync(url, RequestDestination.Style, CookieContext.Subresource(document.Url), cancellationToken);
        }
        catch (NetException)
        {
            return [];
        }

        if (resource.Status is < 200 or >= 300)
        {
            return [];
        }

        var sheet = ParseSheet(DecodeText(resource.Body, resource.Charset), resource.Url, document.Mode);
        return await WithImportsAsync(sheet, document, depth, cancellationToken);
    }

    private async Task<List<StyleSheet>> WithImportsAsync(StyleSheet sheet, Document document, int depth, CancellationToken cancellationToken)
    {
        var result = new List<StyleSheet>();
        if (depth < MaxImportDepth)
        {
            var rules = sheet.Rules.OfType<ImportRule>().ToList();
            var imports = rules.Select(rule => LoadSheetAsync(rule.Url, document, depth + 1, cancellationToken)).ToList();

            // The @layer statements before the imports declare the layer order first (`@layer theme, base; @import ...
            // layer(base)`), so they go ahead of the imported sheets; the sheet keeps them too, declaring a layer twice is harmless.
            var leadingStatements = sheet.Rules.TakeWhile(rule => rule is LayerStatementRule or ImportRule).OfType<LayerStatementRule>().ToList<CssRule>();
            if (rules.Exists(rule => rule.Layered) && leadingStatements.Count > 0)
            {
                result.Add(sheet with { Rules = leadingStatements });
            }

            for (var i = 0; i < imports.Count; i++)
            {
                var rule = rules[i];
                var sheets = await imports[i];
                if (!rule.Layered || sheets.Count == 0)
                {
                    result.AddRange(sheets);
                    continue;
                }

                // @import ... layer(name): the target and its own imports all belong to one cascade layer (one shared layer
                // for the anonymous `layer` too), so they become one sheet with one layer block. The style engine reads only
                // the rules and the origin of a sheet; URLs in the rules are already resolved.
                result.Add(sheets[0] with { Rules = [new LayerBlockRule(rule.LayerName, sheets.SelectMany(s => s.Rules).ToList())] });
            }
        }

        result.Add(sheet);
        return result;
    }

    private StyleSheet ParseSheet(string text, Url baseUrl, DocumentMode mode) =>
        _services.CssParser.ParseStyleSheet(text, new CssParseOptions(baseUrl, CssOrigin.Author) { Mode = mode });

    private async Task LoadImageAsync(Document document, Url url, CancellationToken cancellationToken)
    {
        try
        {
            var resource = await _loader.LoadAsync(url, RequestDestination.Image, CookieContext.Subresource(document.Url), cancellationToken);
            if (resource.Status is < 200 or >= 300)
            {
                return;
            }

            if (ImageCache.IsSvg(resource.Body, resource.MimeType))
            {
                // Parsed now, rasterised at the size it is drawn at (RenderingPipeline); broken without an SVG decoder.
                var vectors = _services.VectorImages;
                var vector = vectors is null ? null
                    : await Task.Run(() => vectors.Decode(resource.Body, resource.MimeType), cancellationToken);
                if (vector is null || cancellationToken.IsCancellationRequested || _document != document)
                {
                    return;
                }

                _images.Add(url, vector);
                document.MarkLayoutDirty();
                return;
            }

            var bitmap = await Task.Run(() => _services.Images.Decode(resource.Body, resource.MimeType), cancellationToken);
            if (bitmap is null || cancellationToken.IsCancellationRequested || _document != document)
            {
                return;
            }

            _images.Add(url, bitmap);
            document.MarkLayoutDirty();
        }
        catch (NetException)
        {
            // A broken image stays broken; the load still counts as done.
        }
    }

    /// <summary>
    /// Loads the first source of an @font-face rule that gives a usable font (url() in a supported format, fetched through
    /// the Net contract, or local() of an installed font) and adds it to the page's fonts. A broken file falls through to
    /// the next source; with none the text keeps its fallback font.
    /// </summary>
    private async Task LoadFontAsync(Document document, FontFaceRule rule, CancellationToken cancellationToken)
    {
        var descriptor = new WebFontDescriptor(rule.Family)
        {
            MinWeight = rule.MinWeight,
            MaxWeight = rule.MaxWeight,
            Slant = rule.Style switch { FontStyle.Italic => FontSlant.Italic, FontStyle.Oblique => FontSlant.Oblique, _ => FontSlant.Upright },
            MinStretch = rule.MinStretch,
            MaxStretch = rule.MaxStretch,
            UnicodeRanges = rule.UnicodeRanges.Select(range => new CodePointRange(range.First, range.Last)).ToList(),
        };
        foreach (var source in rule.Sources)
        {
            ReadOnlyMemory<byte>? data = null;
            if (source.LocalName is { } local)
            {
                var installed = _services.Fonts.Match(new FontQuery([local], descriptor.MinWeight, descriptor.Slant));
                if (string.Equals(installed.FamilyName, local, StringComparison.OrdinalIgnoreCase))
                {
                    data = installed.Data;
                }
            }
            else if (source.Url is { } url && IsSupportedFontFormat(source.Format))
            {
                try
                {
                    var resource = await _loader.LoadAsync(url, RequestDestination.Font, CookieContext.Subresource(document.Url), cancellationToken);
                    if (resource.Status is >= 200 and < 300)
                    {
                        data = resource.Body;
                    }
                }
                catch (NetException)
                {
                    // An unreachable source falls through to the next one.
                }
            }

            if (cancellationToken.IsCancellationRequested || _document != document)
            {
                return;
            }

            if (data is not { } bytes)
            {
                continue;
            }

            try
            {
                _fonts.AddWebFont(bytes, descriptor);
                document.MarkLayoutDirty();
                return;
            }
            catch (FontLoadException)
            {
                // A broken font file: try the next source.
            }
        }
    }

    /// <summary>TrueType, OpenType and WOFF 1.0; a source without format() is tried. WOFF2 is not supported yet.</summary>
    private static bool IsSupportedFontFormat(string? format) => format is null or "truetype" or "opentype" or "woff";

    private static List<Url> CollectImageUrls(Document document, Url baseUrl)
    {
        var urls = new List<Url>();
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Img && ImageCache.ResolveSource(element, baseUrl) is { } source)
            {
                urls.Add(source);
            }

            if (ElementStyle.Of(element)?.Style is { } style)
            {
                foreach (var layer in style.BackgroundLayers)
                {
                    if (layer.Image is UrlImage { Url: var background })
                    {
                        urls.Add(background);
                    }
                }
            }
        }

        return urls.Distinct().ToList();
    }

    private static Url BaseUrlOf(Document document)
    {
        foreach (var element in Elements(document))
        {
            if (element.LocalName == HtmlNames.Base && element.GetAttribute("href") is { Length: > 0 } href
                && Url.TryParse(href, document.Url, out var url))
            {
                return url!;
            }
        }

        return document.Url;
    }

    /// <summary>The HTML elements of the document in tree order.</summary>
    private static IEnumerable<Element> Elements(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml)
                {
                    yield return element;
                }

                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static bool IsStyleSheetLink(Element link) =>
        link.GetAttribute("rel") is { } rel
        && rel.Split((char[])[' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => token.Equals("stylesheet", StringComparison.OrdinalIgnoreCase));

    private static bool IsPrintOnly(Element element) =>
        element.GetAttribute("media") is { } media && media.Trim().Equals("print", StringComparison.OrdinalIgnoreCase);

    private static bool IsHtml(string? mimeType) => mimeType is null or "text/html" or "application/xhtml+xml";

    private static string DecodeText(byte[] bytes, string? charset)
    {
        var encoding = Encoding.UTF8;
        if (charset is not null)
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
            }
        }

        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static NavigationError ErrorOf(NetErrorKind kind) => kind switch
    {
        NetErrorKind.NameResolution => NavigationError.NameResolution,
        NetErrorKind.ConnectionRefused or NetErrorKind.ConnectionReset => NavigationError.ConnectionFailed,
        NetErrorKind.Timeout => NavigationError.Timeout,
        NetErrorKind.Tls => NavigationError.Tls,
        NetErrorKind.UnsupportedScheme => NavigationError.UnsupportedScheme,
        _ => NavigationError.Other,
    };
}
