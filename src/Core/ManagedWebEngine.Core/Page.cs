using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Net;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;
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

    // A top-level navigation started and its document is not shown yet: the shown document's load states are not reported under
    // the new navigation's id (#1293: a refresh of a document that has not reported Complete yet would otherwise end the new
    // navigation at once).
    private bool _navigating;
    private bool _frameTickPending;

    // The first layout of a new top-level document (#1649): the document whose own task is queued, and the document whose
    // own task ran, set by that task, so only the rendering update after it lays out.
    private Document? _firstLayoutTaskFor;
    private Document? _firstLayoutTaskRan;

    private IRenderSurface? _surface;
    private long _frameId;
    private FrameBufferHandle? _unackedFrame;
    private Point _publishedScroll;
    private Size _publishedDocumentSize;

    // The scrollbar thumb being dragged, in the context it belongs to.
    private ScrollbarDrag? _drag;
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
    private int _compositedFrames;
    private TimeSpan _rasterTime;

    public Page(PageId id, int width, int height, float deviceScale, ProxySettings? proxy, EngineServices services,
        InProcessConnection connection, HstsStore hsts, WebStorage storage, BroadcastChannels broadcasts,
        ServiceWorkers? serviceWorkers = null, IHttpCredentialStore? httpAuth = null)
    {
        Broadcasts = broadcasts;
        HttpAuth = httpAuth ?? new MemoryHttpCredentialStore();
        Hsts = hsts;
        Storage = storage;
        storage.Add(this);
        _id = id;
        ServiceWorkers = serviceWorkers;
        Debugging = new DebugHost(this);
        ScriptDialogs = new ScriptDialogHost(this);
        Proxy = ToProxyRoute(proxy);
        Services = services;
        _connection = connection;
        Width = width;
        Height = height;
        DeviceScale = deviceScale;
        _fonts = services.Fonts.CreatePageFonts();
        _shaper = services.Shaper(_fonts);
        Images = new ImageCache(_fonts, services.VectorImages, services.Images);
        Canvases = new CanvasElements(Images, services.Canvas, services.WebGl, _fonts, _shaper, services.Gpu);
        Media = new MediaElements(this, services.Media);
        LayoutEngine = services.Layout(new LayoutServices(_fonts, _shaper, services.LineBreaker, Images,
            services.FormattingContexts) { BidiResolver = services.BidiResolver, Frames = this, Media = Media });
        Network = new NetworkLog(id, connection.Publish);
        Downloads = new PageDownloads(id, connection.Publish);
        _top = new BrowsingContext(this, null, null) { Viewport = Viewport };
    }

    public PageId Id => _id;

    /// <summary>The page's cumulative performance counters (<see cref="GetPerformanceMetrics"/>), over its whole lifetime.</summary>
    internal PagePerformance Performance { get; } = new();

    /// <summary>The page's downloads (#1272): reported to the host, sent once it accepts.</summary>
    internal PageDownloads Downloads { get; }

    /// <summary>The blob URLs of the page's documents and workers (#1272, <c>URL.createObjectURL</c>).</summary>
    internal BlobUrls BlobUrls { get; } = new();

    /// <summary>The engine's web storage: its localStorage areas and the pages that get storage events (#1195).</summary>
    internal WebStorage Storage { get; }

    /// <summary>The engine's BroadcastChannels, shared by every page, frame and worker (#1247).</summary>
    internal BroadcastChannels Broadcasts { get; }

    /// <summary>The page's sessionStorage, one area per origin, shared by all its browsing contexts (#1195).</summary>
    internal Dictionary<string, SessionStorageArea> SessionStorage { get; } = new(StringComparer.Ordinal);

    /// <summary>The network events of the page's requests (<see cref="SetNetworkEnabled"/>), shared by all its browsing contexts.</summary>
    internal NetworkLog Network { get; }

    /// <summary>The engine's known HTTP credentials, shared by its pages, in memory only (#1299).</summary>
    internal IHttpCredentialStore HttpAuth { get; }

    /// <summary>The engine's known HSTS hosts, shared by its pages (#1193).</summary>
    internal HstsStore Hsts { get; }

    public EngineServices Services { get; }

    /// <summary>The engine's service workers (#1199); null where the engine runs no scripts.</summary>
    internal ServiceWorkers? ServiceWorkers { get; }

    /// <summary>The page's images, shared by all its browsing contexts (one paint backend resolves them).</summary>
    public ImageCache Images { get; }

    /// <summary>The bitmaps of the canvas elements of all the page's documents (#1200).</summary>
    internal CanvasElements Canvases { get; }

    /// <summary>The video and audio elements of the page's documents (#1202).</summary>
    internal MediaElements Media { get; }

    /// <summary>The page's fonts with the web fonts of all its documents.</summary>
    public IPageFontSystem Fonts => _fonts;

    public ILayoutEngine LayoutEngine { get; }

    /// <summary>The proxy of the next navigation of any of the page's contexts.</summary>
    public ProxyRoute? Proxy { get; private set; }

    /// <summary>
    /// For a frame page (a cross-site iframe in a renderer of its own): the site of the top-level page that embeds it, the top
    /// half of the HTTP cache's partition for all its requests (#1431); null for a top-level page.
    /// </summary>
    public string? EmbedderTopLevelSite { get; set; }

    /// <summary>
    /// For a frame page: the serialized origin of the top-level page that embeds it, the topOrigin of its WebAuthn client data
    /// (#1426); null for a top-level page.
    /// </summary>
    public string? EmbedderTopOrigin { get; set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public float DeviceScale { get; private set; }

    /// <summary>The top-level browsing context.</summary>
    internal BrowsingContext Top => _top;

    /// <summary>When the current top-level navigation started (<see cref="Stopwatch.GetTimestamp"/>).</summary>
    internal long NavigationStarted => _navigationStarted;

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
    public void ScrollTo(Point position)
    {
        // The host's own scrollbar moves the viewport at once: a smooth scroll of it stops (#1292).
        if (_top.Document is { } document)
        {
            _top.ScrollAnimations.Cancel(document);
            _top.ForgetSnap(document);
        }

        _top.ScrollTo(position);
    }

    /// <summary>
    /// Wheel deltas follow the DOM: positive DeltaY scrolls down; Pixel deltas are in device px. In the innermost context
    /// under the pointer the innermost scroll container that can still scroll in the wheel's direction scrolls, else the
    /// next one out, else the context's viewport; at its end the scroll goes on in the context around it (scroll chaining).
    /// Shift with a vertical-only wheel scrolls horizontally (#1292, as browsers do), so carousels scroll with it. A scroll
    /// snap container animates to the snap position in the wheel's direction (BrowsingContext.UserScrollBy). A smooth wheel
    /// (a wheel click, #1459) animates in a short ease-out; others (a touchpad's precise deltas) move at once.
    /// </summary>
    public void Wheel(WheelInput wheel)
    {
        if ((wheel.Modifiers & Modifiers.Shift) != 0 && wheel.DeltaX == 0)
        {
            wheel = wheel with { DeltaX = wheel.DeltaY, DeltaY = 0 };
        }

        var path = Route(wheel.X, wheel.Y);
        if (WheelToRemoteFrame(wheel, path))
        {
            return;
        }

        if (path.Count > 0 && !FireWheel(path[^1].Context, EventElement(path[^1].Node), wheel))
        {
            return;
        }

        for (var i = path.Count - 1; i >= 0; i--)
        {
            var (context, node) = path[i];
            for (var element = node as Element ?? node?.ParentElement; element is not null; element = element.ParentElement)
            {
                if (ContainerOf(context, element) is not { } container)
                {
                    continue;
                }

                var factor = WheelFactor(wheel.Mode, container.Fragment.Scrollport.Height);
                if (ScrollContainerBy(context, container, new Point(wheel.DeltaX * factor, wheel.DeltaY * factor), wheel.Smooth))
                {
                    return;
                }
            }

            var viewportFactor = WheelFactor(wheel.Mode, context.Viewport.Height);
            if (context.UserScrollBy(null, new Point(wheel.DeltaX * viewportFactor, wheel.DeltaY * viewportFactor), wheel.Smooth))
            {
                return;
            }
        }
    }

    private float WheelFactor(WheelDeltaMode mode, float pageHeight) => mode switch
    {
        WheelDeltaMode.Line => LineScrollStep,
        WheelDeltaMode.Page => pageHeight * PageScrollShare,
        _ => 1 / DeviceScale,
    };

    /// <summary>The scroll offset of a scroll container's element in its context (CSS px); 0 for none.</summary>
    internal static Point ElementScrollOffset(BrowsingContext context, Element element) =>
        context.ElementScroll.TryGetValue(element, out var offset) ? offset : default;

    /// <summary>The scroll container of the context's last frame for <paramref name="element"/>; null if it is none.</summary>
    private static ScrollContainer? ContainerOf(BrowsingContext context, Element element)
    {
        foreach (var container in context.ScrollContainers)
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
    private bool ScrollContainerBy(BrowsingContext context, ScrollContainer container, Point delta, bool smooth = false)
    {
        return context.UserScrollBy(container, new Point(container.UserScrollableX ? delta.X : 0, container.UserScrollableY ? delta.Y : 0),
            smooth);
    }

    /// <summary>Sets a container's offset, clamped to its range; false if that did not change it.</summary>
    private bool SetElementScroll(BrowsingContext context, ScrollContainer container, Point offset)
    {
        var current = ElementScrollOffset(context, container.Element);
        var clamped = container.Clamp(offset);
        context.ScrollAnimations.Cancel(container.Element);
        context.ForgetSnap(container.Element);
        if (clamped == current)
        {
            return false;
        }

        context.ElementScroll[container.Element] = clamped;
        _needsFrame = true;
        return true;
    }

    /// <summary>
    /// Esc (#1236; an open drop-down list takes it first): hides the topmost auto popover, or asks the topmost modal dialog
    /// to close (cancel, then close). True when it did.
    /// </summary>
    private bool EscapeKey(BrowsingContext context, KeyInput key)
    {
        if (key.Action != KeyAction.Down || key.Key != "Escape" || _openSelect is not null || context.Document is not { } document)
        {
            return false;
        }

        // Manual popovers have no close watcher: Esc goes to the topmost auto popover or modal dialog below them.
        var topLayer = document.TopLayer;
        for (var i = topLayer.Count - 1; i >= 0; i--)
        {
            var top = topLayer[i];
            if (Popovers.IsShowing(top) && Popovers.State(top) == "auto")
            {
                // The topmost auto popover of the top layer is the top of the auto popover stack.
                Popovers.CloseTopmost(document);
                UpdateCaret();
                return true;
            }

            if (Dialogs.IsDialog(top) && Dialogs.IsModal(top))
            {
                Dialogs.RequestClose(top, null);
                UpdateCaret();
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Keys go to the focused context (the one clicked last). While a text field has the focus it takes them (Page.Forms.cs);
    /// otherwise the arrow, page, Home, End and space keys (DOM key names; Shift+Space pages up) scroll the focused or last
    /// clicked scroll container, else the context's viewport; Tab and Shift+Tab move its focus, Enter on a focused link
    /// follows it (<see cref="FollowLink"/>).
    /// </summary>
    public void Key(KeyInput key)
    {
        if (key.Action == KeyAction.Down)
        {
            NoteUserActivation();
        }

        if (FullscreenEscapeKey(key) || ToFocusedRemoteFrame(key))
        {
            return;
        }

        var context = _focusedContext ?? _top;
        if (key.Action == KeyAction.Down && key.Key is not ("Escape" or "Shift" or "Control" or "Alt" or "Meta"))
        {
            Activate(context);
        }

        if (!FireKey(context, key) || ContextMenuKey(context, key) || EscapeKey(context, key) || FieldKey(key) || EditingKey(key) || FormKey(key)
            || SelectionKey(key))
        {
            return;
        }

        if (key.Action != KeyAction.Down || key.Modifiers is not (Modifiers.None or Modifiers.Shift))
        {
            return;
        }

        if (key.Key == "Tab" && context.Document is { } document)
        {
            context.Input.MoveFocus(document, backwards: key.Modifiers == Modifiers.Shift);
            UpdateCaret();
            return;
        }

        if (key.Key == "Enter" && key.Modifiers == Modifiers.None && context.Input.Focused is { } focused
            && context.BaseUrl is { } baseUrl && ResolveLink(focused, baseUrl) is { } focusedLink)
        {
            // Enter activates the link: a click a listener can cancel.
            if (FireSyntheticClick(focused))
            {
                FollowLink(context, focused, focusedLink);
            }

            return;
        }

        // Space and Shift+Space page like PageDown and PageUp.
        var name = key.Key == " " ? key.Modifiers == Modifiers.Shift ? "PageUp" : "PageDown" : key.Key;
        if (KeyScrollContainer(context, name))
        {
            return;
        }

        var scroll = context.Scroll;
        var page = context.Viewport.Height * PageScrollShare;
        Point? target = name switch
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
            context.UserScrollBy(null, new Point(position.X - scroll.X, position.Y - scroll.Y));
        }
    }

    /// <summary>
    /// The keyboard scrolls the focused element's or the last clicked scroll container of the context (the innermost around
    /// it that can still move that way); false if none can, so the viewport scrolls.
    /// </summary>
    private bool KeyScrollContainer(BrowsingContext context, string key)
    {
        for (var element = context.Input.Focused ?? context.KeyScrollTarget; element is not null; element = element.ParentElement)
        {
            if (ContainerOf(context, element) is not { } container)
            {
                continue;
            }

            var current = ElementScrollOffset(context, container.Element);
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

            if (ScrollContainerBy(context, container, new Point(target.Value.X - current.X, target.Value.Y - current.Y)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A left press on a scroll container's scrollbar in <paramref name="context"/> (the innermost context under the
    /// pointer, <paramref name="hit"/> the node hit there): on the thumb it starts dragging it, on the track it pages towards
    /// the press. True if the press hit a scrollbar that is not covered or clipped away there.
    /// </summary>
    private bool ScrollbarPress(BrowsingContext context, Node? hit, float deviceX, float deviceY)
    {
        if (ViewportOrigin(context) is not { } origin)
        {
            return false;
        }

        var viewportPoint = new Point(deviceX / DeviceScale - origin.X, deviceY / DeviceScale - origin.Y);
        var containers = context.ScrollContainers;
        for (var i = containers.Count - 1; i >= 0; i--)
        {
            var container = containers[i];
            var point = container.InFixed ? viewportPoint : new Point(viewportPoint.X + context.Scroll.X, viewportPoint.Y + context.Scroll.Y);
            var local = new Point(point.X - container.Origin.X, point.Y - container.Origin.Y);
            var box = container.Fragment;
            var offset = ElementScrollOffset(context, container.Element);
            var onBar = Scrollbars.VerticalTrack(box) is { } bar && Inside(bar, local)
                || Scrollbars.HorizontalTrack(box) is { } across && Inside(across, local);
            // A bar counts only where the container itself is hit there: not under a box that covers it, not clipped away
            // by an outer scroll container.
            if (!onBar || hit != container.Element)
            {
                continue;
            }

            if (Scrollbars.VerticalTrack(box) is { } vertical && Inside(vertical, local))
            {
                if (Scrollbars.VerticalThumb(box, offset.Y) is { } thumb && Inside(thumb, local))
                {
                    _drag = new ScrollbarDrag(context, container, Vertical: true, local.Y, offset,
                        Scrollbars.ScrollPerThumbPixel(vertical.Height, box.Scrollport.Height, box.MaxScrollOffset.Y));
                }
                else if (Scrollbars.VerticalThumb(box, offset.Y) is { } before)
                {
                    var step = box.Scrollport.Height * PageScrollShare;
                    context.UserScrollBy(container, new Point(0, local.Y < before.Y ? -step : step));
                }

                return true;
            }

            if (Scrollbars.HorizontalTrack(box) is { } horizontal && Inside(horizontal, local))
            {
                if (Scrollbars.HorizontalThumb(box, offset.X) is { } thumb && Inside(thumb, local))
                {
                    _drag = new ScrollbarDrag(context, container, Vertical: false, local.X, offset,
                        Scrollbars.ScrollPerThumbPixel(horizontal.Width, box.Scrollport.Width, box.MaxScrollOffset.X));
                }
                else if (Scrollbars.HorizontalThumb(box, offset.X) is { } before)
                {
                    var step = box.Scrollport.Width * PageScrollShare;
                    context.UserScrollBy(container, new Point(local.X < before.X ? -step : step, 0));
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
        var context = drag.Context;
        var origin = ViewportOrigin(context) ?? default;
        var viewportPoint = new Point(deviceX / DeviceScale - origin.X, deviceY / DeviceScale - origin.Y);
        var container = drag.Container;
        var point = container.InFixed ? viewportPoint : new Point(viewportPoint.X + context.Scroll.X, viewportPoint.Y + context.Scroll.Y);
        var moved = drag.Vertical ? point.Y - container.Origin.Y - drag.Start : point.X - container.Origin.X - drag.Start;
        var target = drag.Vertical
            ? new Point(drag.StartOffset.X, drag.StartOffset.Y + moved * drag.ScrollPerPixel)
            : new Point(drag.StartOffset.X + moved * drag.ScrollPerPixel, drag.StartOffset.Y);
        // The container of the frame the drag started in: its element is the key, its range the last frame's.
        SetElementScroll(context, ContainerOf(context, container.Element) ?? container, target);
    }

    /// <summary>
    /// A thumb being dragged: its context, the axis, where along it the press was (container space) and the offset then.
    /// </summary>
    private sealed record ScrollbarDrag(BrowsingContext Context, ScrollContainer Container, bool Vertical, float Start, Point StartOffset,
        float ScrollPerPixel);

    /// <summary>
    /// The pointer goes to the innermost context under it (a press on a scrollbar drags or pages it). Hover sets the cursor (<see cref="CursorOf"/>) and the hover chain
    /// of every context on the way (the iframe element in the contexts around it); a left press makes the chain active, moves
    /// the focus and makes the context the focused one; a left click on a link (press and release on the same link) follows
    /// it (<see cref="FollowLink"/>).
    /// </summary>
    public void Pointer(PointerInput pointer)
    {
        if (pointer.Action == PointerAction.Down)
        {
            NoteUserActivation();
        }

        if (InspectPointer(pointer))
        {
            return;
        }

        if (_drag is { } drag)
        {
            switch (pointer.Action)
            {
                // A move without the left button: it was released outside the view, the drag ends.
                case PointerAction.Move when (pointer.Buttons & MouseButtons.Left) == 0:
                    _drag = null;
                    drag.Context.SnapAfterUserScroll(drag.Context.ScrollContainerOf(drag.Container.Element));
                    break;
                case PointerAction.Move:
                    ScrollbarDragMove(drag, pointer.X, pointer.Y);
                    return;
                case PointerAction.Up:
                    _drag = null;
                    drag.Context.SnapAfterUserScroll(drag.Context.ScrollContainerOf(drag.Container.Element));
                    return;
                case PointerAction.Leave:
                    // The pointer left the view while dragging: the drag goes on until the button is released.
                    return;
            }
        }

        // Drag and drop (#1424): a running drag, or a press that becomes one, takes the pointer.
        if (DragPointer(pointer))
        {
            return;
        }

        var path = pointer.Action == PointerAction.Leave ? [] : Route(pointer.X, pointer.Y);
        if (PointerToRemoteFrame(pointer, path))
        {
            return;
        }

        var (context, target) = path.Count > 0 ? (path[^1].Context, path[^1].Node) : (_top, null);
        if (pointer.Action == PointerAction.Down)
        {
            WebAuthnFieldPressed(target);
            // A press is an activation-triggering input event (HTML, user activation): window.open may open a popup now.
            Activate(context);
        }

        if (pointer.Action == PointerAction.Down && pointer.Button == MouseButton.Left && ScrollbarPress(context, target, pointer.X, pointer.Y))
        {
            return;
        }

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

        // The DOM events come first; a canceled mousedown keeps the focus, the selection and the caret where they are,
        // a canceled click does not follow the link.
        var element = EventElement(target);
        var downNotCanceled = true;
        var clickNotCanceled = true;
        switch (pointer.Action)
        {
            case PointerAction.Move:
                if (FireMouse(context, element, "pointermove", pointer, pointer: true))
                {
                    FireMouse(context, element, "mousemove", pointer);
                }

                break;
            case PointerAction.Down:
                downNotCanceled = FireDown(context, element, pointer);
                _dragPress = downNotCanceled && pointer.Button == MouseButton.Left && pointer.Modifiers == Modifiers.None
                    ? DragPressAt(context, target, pointer)
                    : null;
                break;
            case PointerAction.Up:
                clickNotCanceled = FireUp(context, element, pointer);
                break;
        }

        switch (pointer.Action)
        {
            case PointerAction.Down when pointer.Button == MouseButton.Left:
                // Light dismiss (#1236): a press outside closes the auto popovers it is not inside.
                if (context.Document is { } pressedDocument)
                {
                    Popovers.LightDismiss(pressedDocument, target);
                }

                context.KeyScrollTarget = target as Element ?? target?.ParentElement;
                _pressedLink = link;
                _pressedContext = context;
                if (downNotCanceled)
                {
                    _focusedContext = context;
                }

                context.Input.Press(target, focus: downNotCanceled);
                break;

            case PointerAction.Down when pointer.Button == MouseButton.Right && downNotCanceled
                                         && element is { IsHtml: true } field && TextFields.IsTextControl(field):
                // A right press focuses the text field under it, as in browsers: its context menu (#1296) acts on that field.
                _focusedContext = context;
                context.Input.FocusElement(field, visible: true);
                UpdateCaret();
                break;

            case PointerAction.Down when pointer.Button == MouseButton.Right && downNotCanceled && target is not null
                                         && ContentEditable.EditingHostOf(target) is { } editingHost && context.Input.Focused != editingHost:
                // So does an editing host (#1385): its caret stays where the selection is.
                _focusedContext = context;
                context.Input.FocusElement(editingHost, visible: true);
                UpdateCaret();
                break;

            case PointerAction.Up when pointer.Button == MouseButton.Left:
                if (link is not null && link == _pressedLink && context == _pressedContext && clickNotCanceled)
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

        // A press on a draggable element or inside the selection does not start a selection: it may start a drag (#1424).
        if (downNotCanceled && !(pointer.Action == PointerAction.Down && _dragPress is not null))
        {
            SelectionPointer(pointer, context);
            FieldPointer(pointer, context);
        }

        // A canceled click runs no activation behaviour (checkbox, radio, select, reset, submit), like a canceled link.
        if (clickNotCanceled)
        {
            FormPointer(pointer, context, target);
            MediaPointer(pointer, path);
        }
    }

    /// <summary>
    /// A click on the engine-drawn controls of a media element (#1202): the hit test found the element, the controls'
    /// geometry the part under the point: play/pause, a seek on the timeline, mute, the volume, fullscreen (a host message).
    /// </summary>
    private void MediaPointer(PointerInput pointer, List<(BrowsingContext Context, Node? Node)> path)
    {
        if (pointer.Action != PointerAction.Up || pointer.Button != MouseButton.Left || path.Count == 0
            || path[^1] is not (var context, Element { IsHtml: true, LocalName: HtmlNames.Video or HtmlNames.Audio } element)
            || context.Fragments is not { } fragments || FrameRect(fragments, element) is not { } box)
        {
            return;
        }

        var hasNotice = Media.TryGet(element, out var current) && current.Notice is { Link: not null };
        if (!element.HasAttribute("controls") && !hasNotice)
        {
            return;
        }

        // The point in the document of the innermost context, as Route found it.
        var point = new Point(pointer.X / DeviceScale + _top.Scroll.X, pointer.Y / DeviceScale + _top.Scroll.Y);
        for (var i = 0; i < path.Count - 1; i++)
        {
            if (path[i].Context.Fragments is not { } outer || path[i].Node is not Element iframe || FrameRect(outer, iframe) is not { } rect)
            {
                return;
            }

            point = new Point(point.X - rect.X + path[i + 1].Context.Scroll.X, point.Y - rect.Y + path[i + 1].Context.Scroll.Y);
        }

        var size = new Size(box.Width, box.Height);
        var local = new Point(point.X - box.X, point.Y - box.Y);
        var video = element.LocalName == HtmlNames.Video;

        // A click on the notice of a missing plugin opens its installation page through the host (#1203).
        if (hasNotice && current.Notice!.Link is { } link)
        {
            var notice = MediaControlsLayout.Notice(size, video, 2);
            if (local.X >= notice.X && local.X < notice.X + notice.Width && local.Y >= notice.Y && local.Y < notice.Y + notice.Height)
            {
                Publish(new LinkClicked(_id, link));
                return;
            }
        }

        if (!element.HasAttribute("controls") || MediaControlsLayout.HitTest(size, video, local) is not { } part)
        {
            return;
        }

        var partRect = MediaControlsLayout.Parts(size, video).First(each => each.Part == part).Rect;
        var media = Media.Get(element, context);
        switch (part)
        {
            case MediaControlPart.PlayPause when media.Paused || media.Ended:
                media.Play();
                break;
            case MediaControlPart.PlayPause:
                media.Pause();
                break;
            case MediaControlPart.Timeline when media.Duration > 0 && !double.IsInfinity(media.Duration):
                media.SeekTo(MediaControlsLayout.Fraction(partRect, local) * media.Duration);
                break;
            case MediaControlPart.Mute:
                media.SetMuted(!media.Muted);
                break;
            case MediaControlPart.Volume:
                media.SetVolume(MediaControlsLayout.Fraction(partRect, local));
                media.SetMuted(false);
                break;
            // The Fullscreen API's way (#1507): the click's activation and the Permissions Policy (#1425) let the element in;
            // leaving needs neither.
            case MediaControlPart.Fullscreen when Fullscreen.ElementOf(element.NodeDocument) == element:
                FullyExitFullscreen();
                break;
            case MediaControlPart.Fullscreen:
                _ = RequestFullscreen(element);
                break;
        }
    }

    /// <summary>
    /// Follows a link of <paramref name="context"/>: the top-level context leaves every navigation to the host
    /// (<see cref="LinkClicked"/>). In an iframe the link navigates the iframe itself (no target, <c>_self</c>), the iframe
    /// around it (<c>_parent</c>, the host if that is the top level); <c>_top</c>, <c>_blank</c> and every other target
    /// name reach the host as <see cref="LinkClicked"/>.
    /// </summary>
    private void FollowLink(BrowsingContext context, Node node, string url)
    {
        if (context.UrlWarning is { } warning && UrlWarningPage.IsAction(url))
        {
            WarningPageAction(context, warning.Url, warning.Threat, url);
            return;
        }

        if (context.CertificateWarning is { } certificateWarning && CertificateWarningPage.IsAction(url))
        {
            CertificateWarningAction(context, certificateWarning.Url, certificateWarning.Certificate, certificateWarning.CanContinue, url);
            return;
        }

        if (MailMode)
        {
            // Mail mode (#1457): the engine never navigates itself; every link, whatever its target or frame, is the host's.
            Publish(new LinkClicked(_id, url));
            return;
        }

        var link = LinkElement(node);
        // <a download[=name]> (#1272): same-origin, data: and blob: URLs are saved, not shown; cross-origin ones navigate.
        if (link is { } anchor && anchor.HasAttribute("download") && context.Document is { } document
            && Url.TryParse(url, null, out var downloadUrl) && BrowsingContext.DownloadsInPlace(document, downloadUrl!))
        {
            _ = context.DownloadLinkAsync(downloadUrl!, anchor.GetAttribute("download"));
            return;
        }

        var name = (link?.GetAttribute("target") ?? BaseTarget(context))?.Trim() ?? string.Empty;
        var target = name.ToLowerInvariant();
        if (target is not ("" or "_self" or "_parent" or "_top"))
        {
            // Another window (#1270): a target=_blank link opens without opener unless rel=opener (HTML, "follow the hyperlink").
            var rel = (link?.GetAttribute("rel") ?? string.Empty).ToLowerInvariant().Split([' ', '\t', '\n', '\f', '\r'],
                StringSplitOptions.RemoveEmptyEntries);
            var noOpener = rel.Contains("noopener") || rel.Contains("noreferrer") || (target == "_blank" && !rel.Contains("opener"));
            OpenWindow(url, name, noOpener, default, context.Document?.Url.Href ?? string.Empty);
            return;
        }

        var destination = context.IsTop ? null : target switch
        {
            "" or "_self" => context,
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

    /// <summary>The target of the document's first <c>&lt;base target&gt;</c> (the default target of its links and forms); null for none.</summary>
    internal static string? BaseTarget(BrowsingContext context) =>
        context.Document is { } document
            ? FormValidation.Descendants(document)
                .FirstOrDefault(element => element is { IsHtml: true, LocalName: HtmlNames.Base } && element.HasAttribute("target"))
                ?.GetAttribute("target")
            : null;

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

    /// <summary>
    /// The nearest <c>&lt;a href&gt;</c> or <c>&lt;area href&gt;</c> of <paramref name="node"/> or its ancestors in the flat tree
    /// (slotted content inside a shadow tree's link is part of that link).
    /// </summary>
    internal static Element? LinkElement(Node? node)
    {
        for (var current = node; current is not null; current = current.FlatTreeParent)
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

            var node = context.Pipeline.HitTest(fragments, point, context.Scroll, context.ElementScroll);
            path.Add((context, node));
            // A frame whose document loads or runs in another renderer gets the input there, even while the document it
            // showed here (its initial about:blank one, #1381) is still kept.
            if (node is not Element iframe || !_frames.TryGetValue(iframe, out var child) || child.Fragments is null
                || child.RemoteFrame is not null || FrameRect(fragments, iframe) is not { } rect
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

    /// <summary>
    /// Starts a navigation; <paramref name="request"/> carries the method and body of a POST (null: GET). The shown document's
    /// <c>beforeunload</c> may keep it (<see cref="MayLeave"/>): the navigation then fails as cancelled before it started.
    /// </summary>
    public void Navigate(NavigationId navigation, string url, DocumentRequest? request = null)
    {
        ResetRemoteContent();
        if (!MayLeave())
        {
            Publish(new NavigationFailed(_id, navigation, url, NavigationError.Cancelled, StayMessage));
            return;
        }

        Navigate(navigation, url, revalidate: false, request);
    }

    /// <summary>
    /// Shows the host's <paramref name="html"/> (<see cref="LoadHtml"/>, #1458): relative URLs resolve against
    /// <paramref name="baseUrl"/>, an invalid or missing one is about:blank. The shown document's <c>beforeunload</c> may keep it.
    /// </summary>
    public void LoadHtml(NavigationId navigation, string html, string? baseUrl)
    {
        ResetRemoteContent();
        if (!MayLeave())
        {
            Publish(new NavigationFailed(_id, navigation, "about:blank", NavigationError.Cancelled, StayMessage));
            return;
        }

        if (baseUrl is null || !Url.TryParse(baseUrl, null, out var parsedBase))
        {
            Url.TryParse("about:blank", null, out parsedBase);
        }

        StartNavigation(navigation);
        _top.LoadHtml(navigation, html, parsedBase!);
    }

    /// <summary>
    /// Navigates to the current URL again; its loads revalidate what the HTTP cache holds, and a POST is sent again. The shown
    /// document's <c>beforeunload</c> may keep it, as for <see cref="Navigate(NavigationId, string, DocumentRequest?)"/>.
    /// </summary>
    public void Reload(NavigationId navigation)
    {
        if (_top.CurrentUrl is not { } url)
        {
            return;
        }

        if (!MayLeave())
        {
            Publish(new NavigationFailed(_id, navigation, url, NavigationError.Cancelled, StayMessage));
            return;
        }

        if (_top.CurrentHtml is { } html)
        {
            // The host's HTML (#1458) is shown again; there is no URL to load it from.
            StartNavigation(navigation);
            _top.LoadHtml(navigation, html.Html, html.Base);
            return;
        }

        Navigate(navigation, url, revalidate: true, _top.CurrentRequest);
    }

    private void Navigate(NavigationId navigation, string url, bool revalidate, DocumentRequest? request)
    {
        StartNavigation(navigation);
        _top.Navigate(navigation, url, revalidate, request);
    }

    private void StartNavigation(NavigationId navigation)
    {
        _navigation = navigation;
        _navigationStarted = Stopwatch.GetTimestamp();
        _parseTime = _styleTime = _layoutTime = _paintTime = _rasterTime = TimeSpan.Zero;
        _compositedFrames = 0;
        _navigating = true;
    }

    /// <summary>Cancels the running navigation and its outstanding loads, also those of the iframes.</summary>
    public void Stop()
    {
        _navigating = false;
        _top.Stop();
    }

    /// <summary>
    /// The buttons of the URL check's warning page (#1194). "Continue anyway" asks the host (<see cref="UnsafeUrlContinueRequested"/>),
    /// which answers with <see cref="ContinueToUnsafeUrl"/>. "Back to safety" in the top-level frame asks the host to leave the
    /// page (<see cref="UnsafeUrlBackRequested"/>; only it knows whether its history has an entry before this one); in an iframe
    /// the frame shows about:blank itself.
    /// </summary>
    private void WarningPageAction(BrowsingContext context, string url, UrlThreat threat, string action)
    {
        if (action == UrlWarningPage.ContinueAction)
        {
            Publish(new UnsafeUrlContinueRequested(_id, url, threat));
        }
        else if (!context.IsTop)
        {
            context.Navigate(default, "about:blank", revalidate: false);
        }
        else
        {
            Publish(new UnsafeUrlBackRequested(_id, url));
        }
    }

    /// <summary>The host lets the person go on to <paramref name="url"/>: every frame that shows its warning page loads it unchecked.</summary>
    public void ContinueToUnsafeUrl(string url)
    {
        foreach (var context in _top.Descendants().Where(c => c.UrlWarning?.Url == url).ToList())
        {
            if (context.IsTop)
            {
                _navigationStarted = Stopwatch.GetTimestamp();
                _parseTime = _styleTime = _layoutTime = _paintTime = _rasterTime = TimeSpan.Zero;
            }

            context.ContinueToUnsafeUrl();
        }
    }

    /// <summary>
    /// The buttons of the certificate warning page (#1300), as the URL check's: "Continue to host (unsafe)" asks the host
    /// (<see cref="CertificateErrorContinueRequested"/>), which answers with <see cref="ContinueWithCertificateError"/>; "Back to
    /// safety" asks the host to leave the page in the top-level frame (<see cref="UnsafeUrlBackRequested"/>) and shows about:blank
    /// in an iframe.
    /// </summary>
    private void CertificateWarningAction(BrowsingContext context, string url, CertificateError certificate, bool canContinue, string action)
    {
        if (action == CertificateWarningPage.ContinueAction)
        {
            if (canContinue)
            {
                Publish(new CertificateErrorContinueRequested(_id, url, certificate.Host, (CertificateErrorKind)certificate.Reason,
                    certificate.Issuer, certificate.Subject, certificate.NotBefore.ToUnixTimeMilliseconds(), certificate.NotAfter.ToUnixTimeMilliseconds(),
                    certificate.Sha256Fingerprint));
            }
        }
        else if (!context.IsTop)
        {
            context.Navigate(default, "about:blank", revalidate: false);
        }
        else
        {
            Publish(new UnsafeUrlBackRequested(_id, url));
        }
    }

    /// <summary>
    /// The host lets the person go on although the certificate of <paramref name="host"/> is invalid (#1300): the certificate
    /// goes on the engine's exception list, then every frame that shows the warning page for it loads its URL. Only a shown
    /// warning page with "Continue" (no HSTS host) adds anything.
    /// </summary>
    public async Task ContinueWithCertificateErrorAsync(string url, string host, string fingerprint)
    {
        var contexts = _top.Descendants().Where(c => c.CertificateWarning is { CanContinue: true } warning && warning.Url == url
            && string.Equals(warning.Certificate.Host, host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(warning.Certificate.Sha256Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase)).ToList();
        if (contexts.Count == 0 || Services.CertificateExceptions is not { } exceptions)
        {
            return;
        }

        try
        {
            await exceptions.AllowAsync(host, fingerprint, CancellationToken.None);
        }
        catch (Exception exception)
        {
            // The exception could not be added (a host's own list that throws, an engine that ends): the warning page stays, and
            // the host hears why; nothing is lost unobserved, as the engine does not await this call.
            Publish(new EngineFault(_id, $"The certificate exception for {host} could not be added: {exception.Message}"));
            return;
        }

        foreach (var context in contexts)
        {
            if (context.IsTop)
            {
                _navigationStarted = Stopwatch.GetTimestamp();
                _parseTime = _styleTime = _layoutTime = _paintTime = _rasterTime = TimeSpan.Zero;
            }

            context.ContinueWithCertificateError();
        }
    }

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
        if (_top.Document is null || Width <= 0 || Height <= 0)
        {
            return;
        }

        // Only documents that are laid out can ask for a frame: the document of an iframe without a content box (display:
        // none, 0×0) keeps its dirty flags until its iframe gets a size.
        bool NothingToShow() => !_needsFrame && !Canvases.HasDrawn && !Media.HasNewFrame && !DocumentsNeedUpdate();
        if (_unackedFrame is not null)
        {
            // An input whose task changed nothing gets no latency sample (#1460), also while the last frame is still out.
            if (Performance.HasPendingInput && NothingToShow())
            {
                Performance.DropInputs();
            }

            return;
        }

        if (NothingToShow())
        {
            // The inputs since the last frame changed nothing on screen: no latency for them (#1460).
            Performance.DropInputs();
            return;
        }

        // The first layout of a new top-level document runs in a task of its own (#1649): the task that showed it styled it
        // (BrowsingContext.InstallDocument) and ran its scripts; laying a large page out in the same task made one long task
        // of style and layout (wikipedia: 10.8 s). An empty task is queued; the rendering updates after the tasks queued
        // before it (input, network, timers) skip the layout, the one after it lays out. Only on the engine thread: without
        // its context there is no later task.
        if (_top.Document is { } shown && shown != _firstLayoutTaskRan && RenderingPipeline.NeedsUpdate(shown)
            && SynchronizationContext.Current is { } engineThread)
        {
            if (shown != _firstLayoutTaskFor)
            {
                _firstLayoutTaskFor = shown;
                engineThread.Post(_ => _firstLayoutTaskRan = shown, null);
            }

            return;
        }

        // Smooth scrolls move first, so this frame's scroll events see their positions (#1292).
        foreach (var context in _top.Descendants())
        {
            context.TickScrollAnimations();
        }

        _needsFrame = false;
        RunFullscreenSteps();
        RunRenderingSteps();
        if (_top.Document is null || _unackedFrame is not null)
        {
            return;
        }

        if (_top.AllLoaded && _interactiveSent && !_completeSent && !_navigating)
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

        // A frame for which no laid-out document is dirty keeps the last layout (#1341): scrolling, requestAnimationFrame
        // callbacks that change nothing, the frame clock and drawn canvases ask for a frame, not for a layout. Scroll offsets
        // (of the viewport and of scroll containers) and sticky offsets are applied by the paint phase; a change of viewport or
        // device pixel ratio lays out again (RenderingPipeline.LayOut). Whoever needs a new layout without changing the DOM
        // marks the document dirty (Document.MarkLayoutDirty).
        // Drawn canvases' new pixels go to the image cache under the same ids, so the last fragments paint them (#1200). A
        // canvas that got (or lost) its id since then is not in those fragments: then the frame lays out again.
        // New video frames are drawn from their surfaces by the compositor: no new layout for them (#1202).
        Media.Sweep();
        Media.TakeNewFrames();
        var idsChanged = Canvases.Flush(_top.Descendants().Select(context => context.Document).OfType<Document>().ToHashSet());
        var reuseLayout = !idsChanged && !DocumentsNeedUpdate();
        LayOut(_top, Viewport, reuseLayout);
        if (RunObservationSteps())
        {
            // An observer callback changed a document: the frame shows the change. The documents it did not change keep the
            // layout of the pass above.
            LayOut(_top, Viewport, reuseLayout: true);
        }

        if (_top.Document is null || _top.Fragments is null)
        {
            return;
        }

        // The login forms of the password manager hooks follow the new layout (#1392).
        UpdateLogins(!reuseLayout);
        // A search in the page follows the new layout: its count and highlights (#1297).
        UpdateFind();
        var fragments = _top.Fragments!;
        var stride = Width * 4;
        var handle = _connection.FrameBuffers.Allocate(stride, Height);
        // The nested documents are painted into the page's display list, so only a page without them composites alone.
        var (paint, raster, composited, holes) = _top.Pipeline.PaintFrame(fragments, _surface, DeviceScale,
            _connection.FrameBuffers.GetBuffer(handle), stride, _top.Scroll, _top.Selection.Range, _top.ElementScroll, _highlight,
            allowCompositing: _top.Children.Count == 0, surfaces: Media, findHighlights: _top.FindHighlights,
            dragImage: DragImage is ({ } dragContext, var dragBox, var dragAt) && dragContext == _top ? (dragBox, dragAt) : null);
        AnimatesAfterLastFrame = false;
        foreach (var context in _top.Descendants())
        {
            context.Animations?.Events.Clear();
            AnimatesAfterLastFrame |= context.IsLaidOut && (context.Animations is { NeedsFrames: true } || context.ScrollAnimations.Running);
        }

        if (AnimatesAfterLastFrame)
        {
            ScheduleFrameTick();
        }

        _paintTime += paint;
        _rasterTime += raster;
        _compositedFrames += composited ? 1 : 0;
        Performance.AddFrame(paint, raster, composited);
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
            Stopwatch.GetElapsedTime(_navigationStarted)) { CompositedFrames = _compositedFrames });
        PublishRemoteFrames();
        _frameId++;
        _unackedFrame = handle;
        var ready = Stopwatch.GetTimestamp();
        var inputReceived = Performance.FrameInputs(ready);
        Publish(new FrameReady(_id, _frameId, Width, Height, DeviceScale, handle)
        {
            Holes = FrameHoles(holes),
            InputSequence = Performance.InputSequence,
            InputReceivedUs = inputReceived == 0 ? 0 : PagePerformance.Microseconds(inputReceived),
            ReadyUs = PagePerformance.Microseconds(ready),
        });
        PublishTextInputCaret();
        UpdateAccessibilityTree(_top.Document);

        // Interactive follows the script phases: the parser-blocking and the deferred scripts have run.
        if (!_interactiveSent && _top.ScriptsReady && !_navigating)
        {
            _interactiveSent = true;
            Publish(new LoadStateChanged(_id, _navigation, LoadState.Interactive));
            // Complete, if already reached, goes out with the next frame.
            _needsFrame |= _top.AllLoaded;
        }
    }

    // The protected surfaces' places in frame pixels (#1201), rounded outwards and kept inside the frame.
    private FrameHole[] FrameHoles(IReadOnlyList<SurfaceHole> holes)
    {
        if (holes.Count == 0)
        {
            return [];
        }

        var result = new List<FrameHole>(holes.Count);
        foreach (var hole in holes)
        {
            var left = Math.Clamp((int)MathF.Floor(hole.Rect.X * DeviceScale), 0, Width);
            var top = Math.Clamp((int)MathF.Floor(hole.Rect.Y * DeviceScale), 0, Height);
            var right = Math.Clamp((int)MathF.Ceiling((hole.Rect.X + hole.Rect.Width) * DeviceScale), left, Width);
            var bottom = Math.Clamp((int)MathF.Ceiling((hole.Rect.Y + hole.Rect.Height) * DeviceScale), top, Height);
            if (right > left && bottom > top)
            {
                result.Add(new FrameHole(hole.Surface.Value, left, top, right - left, bottom - top));
            }
        }

        return [.. result];
    }

    /// <summary>
    /// Lays out a context and the nested contexts of its iframes: the nested documents first, at their iframe's size of the
    /// last layout (the iframe's box hands their fragments to this layout through <see cref="IFrameLookup"/>), then the
    /// document; if that moved an iframe's content box to another size, its document is laid out at the new size and the
    /// document once more (an iframe's size never depends on its document, so this settles).
    /// </summary>
    private void LayOut(BrowsingContext context, Size viewport, bool reuseLayout = false)
    {
        context.Viewport = viewport;
        foreach (var child in context.Children)
        {
            if (child.Document is not null && child.Viewport is { Width: > 0, Height: > 0 })
            {
                LayOut(child, child.Viewport, reuseLayout);
            }
        }

        // The parent's fragments hold a copy of each iframe's content: a nested document that shows something else since the
        // parent's last layout (scrolled, selected, highlighted, laid out or restyled) lays the parent out again (#1341).
        LayOutDocument(context, reuseLayout && context.Children.All(child => FrameContentOf(child) == child.ContentInParentLayout));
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

        foreach (var child in context.Children)
        {
            child.ContentInParentLayout = FrameContentOf(child);
        }
    }

    private FrameContent? FrameContentOf(BrowsingContext child) =>
        child.Container is { } iframe && TryGetFrame(iframe, out var content) ? content : null;

    private void LayOutDocument(BrowsingContext context, bool reuseLayout = false)
    {
        var laidOut = context.Pipeline.LayOut(context.Document!, context.Viewport, DeviceScale, context.ElementScroll, context.Animations,
            reuseLayout);
        LayoutsSkipped += laidOut.LaidOut ? 0 : 1;
        _styleTime += laidOut.Style;
        _layoutTime += laidOut.Layout;
        Performance.AddLayout(laidOut.Style, laidOut.Layout, laidOut.LaidOut);
        context.Fragments = laidOut.Fragments;
        context.ScrollContainers = laidOut.ScrollContainers;
        context.DocumentSize = laidOut.Fragments.DocumentSize;
        context.Scroll = RenderingPipeline.ClampScroll(context.Scroll, laidOut.Fragments.DocumentSize, context.Viewport);
        context.Resnap();
    }

    /// <summary>
    /// Whether a timeline asked for another animation frame when the last frame was rendered (tests: an idle page asks for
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
        var document = _top.Document;
        _ = TickAsync();

        async Task TickAsync()
        {
            await Task.Delay(FrameInterval);
            _frameTickPending = false;
            if (_top.Document == document && document is not null)
            {
                _needsFrame = true;
            }
        }
    }

    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(16);

    public bool TryGetFrame(Element element, out FrameContent content)
    {
        if (_frames.TryGetValue(element, out var context) && context.Fragments is { } fragments)
        {
            content = new FrameContent(fragments, context.Scroll, context.Selection.Range, context.ElementScroll, context.FindHighlights);
            return true;
        }

        content = null!;
        return false;
    }

    public bool HasFrame(Element element) => _frames.ContainsKey(element);

    /// <summary>Called by a context for the nested context it creates for an iframe or an object showing a document.</summary>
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
            UpdateCaret();
        }

        if (_drag?.Context == context)
        {
            _drag = null;
        }

        if (_pressedContext == context)
        {
            _pressedContext = null;
            _pressedLink = null;
        }
    }

    /// <summary>
    /// Called by the top-level context when its navigation ended without a new document (a download, a failure): the shown
    /// document reports its load states again.
    /// </summary>
    internal void TopNavigationKeptDocument() => _navigating = false;

    /// <summary>Called by a context when its new document replaced the previous one.</summary>
    internal void DocumentShown(BrowsingContext context)
    {
        if (context.IsTop)
        {
            _pressedLink = null;
            _pressedContext = null;
            _focusedContext = null;
            _drag = null;
            ResetSelection();
            FindDocumentReplaced();
            InspectorDocumentReplaced();
            _publishedDocumentSize = default;
            _interactiveSent = false;
            _completeSent = false;
            _navigating = false;
        }

        if (context == (_focusedContext ?? _top))
        {
            // The focused document was replaced: its field's caret stops blinking.
            UpdateCaret();
        }

        _needsFrame = true;
    }

    internal void RequestFrame() => _needsFrame = true;

    /// <summary>
    /// How many document layouts a frame skipped because no document was dirty, or only paint-only values or canvases changed
    /// (tests).
    /// </summary>
    internal int LayoutsSkipped { get; private set; }

    // Only documents that are laid out can ask for a frame: the document of an iframe without a content box (display: none,
    // 0×0) keeps its dirty flags until its iframe gets a size.
    private bool DocumentsNeedUpdate() =>
        _top.Descendants().Any(context => context.Document is { } document && context.IsLaidOut && RenderingPipeline.NeedsUpdate(document));

    internal void AddParseTime(TimeSpan time)
    {
        _parseTime += time;
        Performance.AddParse(time);
    }

    internal void AddStyleTime(TimeSpan time)
    {
        _styleTime += time;
        Performance.AddStyle(time);
    }

    public void Dispose()
    {
        Storage.Remove(this);
        Downloads.CancelAll();
        CancelAuthentications();
        _top.Dispose();
        Canvases.Dispose();
        EndMediaCapture();
        Media.Clear();
        StopCaret();
        _surface?.Dispose();
        _surface = null;
        if (_unackedFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedFrame = null;
        }

        if (_unackedPictureInPictureFrame is { } pictureBuffer)
        {
            _connection.FrameBuffers.Release(pictureBuffer);
            _unackedPictureInPictureFrame = null;
        }

        _pictureInPicture = null;
        (_shaper as IDisposable)?.Dispose();
        _fonts.Dispose();
    }

    /// <summary>The origin of the top-level document (null before the first).</summary>
    internal Origin? TopOrigin => _top.Document?.Origin;

    internal void Publish(EngineMessage message) => _connection.Publish(message);
}
