using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The page surface of a <see cref="WebView"/>: shows the engine's frames (BGRA8 premultiplied, in device pixels) through
/// Avalonia's renderer at the window's scale factor and maps pointer, wheel and key events onto the core's neutral input
/// (Tab stays in the page: the engine moves the focus between the page's links). Positions go to the core in DIPs; it sends
/// them in device pixels. While a screen reader follows the page, an
/// invisible focus proxy (a child of the surface) takes the keyboard focus for the page's focused node, so the window raises
/// the platform's focus event with that node's peer; its keys and text bubble up to the surface and go to the engine as before.
/// </summary>
internal sealed class PageSurface : Control
{
    private readonly WebViewCore _core;
    private WriteableBitmap? _bitmap;
    private Control? _automationAnchor;
    private AutomationPeer? _focusedNode;
    private FocusProxy? _focusProxy;

    /// <param name="core">The web view's core: the input goes to it (Ctrl+V raises its PasteRequested).</param>
    public PageSurface(WebViewCore core)
    {
        _core = core;
        Focusable = true;
        ClipToBounds = true;
        TextInputClient = new PageTextInputClient(this, core);
        // The IME talks to the surface through its text input method client (#1384).
        TextInputMethodClientRequested += (_, e) => e.Client = TextInputClient;
    }

    /// <summary>The surface's client of the text input method (preedit text and cursor rectangle, #1384).</summary>
    public PageTextInputClient TextInputClient { get; }

    /// <summary>The empty owner control of the web view's node automation peers, a visual child of the surface.</summary>
    public Control? AutomationAnchor
    {
        get => _automationAnchor;
        set
        {
            if (_automationAnchor is not null)
            {
                VisualChildren.Remove(_automationAnchor);
            }

            _automationAnchor = value;
            if (value is not null)
            {
                VisualChildren.Add(value);
            }
        }
    }

    /// <summary>
    /// The peer of the page's focused node (null if none has the focus). Set by the web view's automation peer, so only while a
    /// screen reader follows the page. While the keyboard focus is in the page, a new focus proxy for the node takes it.
    /// </summary>
    public AutomationPeer? FocusedNode
    {
        get => _focusedNode;
        set
        {
            if (ReferenceEquals(_focusedNode, value))
            {
                return;
            }

            _focusedNode = value;
            if (IsKeyboardFocusWithin)
            {
                FollowFocusedNode();
            }
        }
    }

    /// <summary>
    /// DIPs a wheel click scrolls (#1459): the engine's line step (40 CSS px) at zoom 100%. Wheel deltas go to the engine
    /// in pixels, as Chrome reports them to the page, so a click scrolls as far on the screen at any zoom.
    /// </summary>
    internal const double WheelClickPixels = 40;

    /// <summary>Whether wheel clicks scroll animated (#1459, <see cref="WebView.IsSmoothWheelScrollingEnabled"/>).</summary>
    public bool IsSmoothWheelScrollingEnabled { get; set; } = true;

    /// <summary>Device pixels per DIP of the window (its render scaling); zoom is not part of it.</summary>
    public float Scale => (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);

    /// <summary>Copies the core's frame into the bitmap and redraws.</summary>
    public void ShowFrame(WebViewFrame frame)
    {
        _bitmap = CopyFrame(frame, _bitmap);
        InvalidateVisual();
    }

    /// <summary>
    /// The frame's pixels in <paramref name="bitmap"/>, or in a new bitmap (the old one disposed) when the size changed; also the
    /// Picture-in-Picture window's (#1508).
    /// </summary>
    internal static WriteableBitmap CopyFrame(WebViewFrame frame, WriteableBitmap? bitmap)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        if (bitmap is null || bitmap.PixelSize != size)
        {
            bitmap?.Dispose();
            bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using (var target = bitmap.Lock())
        {
            unsafe
            {
                var rowBytes = frame.Width * 4;
                for (var y = 0; y < frame.Height; y++)
                {
                    var source = frame.Pixels.AsSpan(y * frame.Stride, rowBytes);
                    source.CopyTo(new Span<byte>((byte*)target.Address + y * target.RowBytes, rowBytes));
                }
            }
        }

        return bitmap;
    }

    /// <summary>
    /// The surface has the keyboard focus while the page does: it shares the web view's peer, so a screen reader that follows
    /// the focus reaches the page and from there its focused node.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() =>
        this.FindAncestorOfType<WebView>() is { } view ? ControlAutomationPeer.CreatePeerForElement(view) : base.OnCreateAutomationPeer();

    public void SetCursor(CursorKind cursor) =>
        Cursor = cursor == CursorKind.Default ? Cursor.Default : new Cursor(StandardCursorOf(cursor));

    /// <summary>The nearest of Avalonia's standard cursors to a CSS cursor (Avalonia has no grab or zoom cursors).</summary>
    internal static StandardCursorType StandardCursorOf(CursorKind cursor) => cursor switch
    {
        CursorKind.Pointer or CursorKind.Grab or CursorKind.Grabbing => StandardCursorType.Hand,
        CursorKind.None => StandardCursorType.None,
        CursorKind.Help => StandardCursorType.Help,
        CursorKind.Progress => StandardCursorType.AppStarting,
        CursorKind.Wait => StandardCursorType.Wait,
        CursorKind.Cell or CursorKind.Crosshair => StandardCursorType.Cross,
        CursorKind.Text or CursorKind.VerticalText => StandardCursorType.Ibeam,
        CursorKind.Alias => StandardCursorType.DragLink,
        CursorKind.Copy => StandardCursorType.DragCopy,
        CursorKind.Move or CursorKind.AllScroll => StandardCursorType.SizeAll,
        CursorKind.NoDrop or CursorKind.NotAllowed => StandardCursorType.No,
        CursorKind.ColResize or CursorKind.EwResize => StandardCursorType.SizeWestEast,
        CursorKind.RowResize or CursorKind.NsResize => StandardCursorType.SizeNorthSouth,
        CursorKind.NResize => StandardCursorType.TopSide,
        CursorKind.EResize => StandardCursorType.RightSide,
        CursorKind.SResize => StandardCursorType.BottomSide,
        CursorKind.WResize => StandardCursorType.LeftSide,
        CursorKind.NeResize or CursorKind.NeswResize => StandardCursorType.TopRightCorner,
        CursorKind.NwResize or CursorKind.NwseResize => StandardCursorType.TopLeftCorner,
        CursorKind.SeResize => StandardCursorType.BottomRightCorner,
        CursorKind.SwResize => StandardCursorType.BottomLeftCorner,
        _ => StandardCursorType.Arrow,
    };

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (_bitmap is { } bitmap)
        {
            // The frame has the surface's size in device pixels (zoom changes only the device scale the engine lays out with).
            var size = bitmap.PixelSize;
            var scale = Scale;
            context.DrawImage(bitmap, new Rect(0, 0, size.Width, size.Height), new Rect(0, 0, size.Width / scale, size.Height / scale));
            FrameRendered?.Invoke();
        }
    }

    /// <summary>The surface drew its frame (#1460): the end of the host part of the input latency (WebViewCore.FramePresented).</summary>
    public event Action? FrameRendered;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SendPointer(PointerAction.Move, e, MouseButton.None);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // The focus proxy keeps the focus: the engine moves it to the clicked node, if that is focusable.
        if (!IsKeyboardFocusWithin)
        {
            Focus();
        }

        SendPointer(PointerAction.Down, e, ButtonOf(e.GetCurrentPoint(this).Properties.PointerUpdateKind));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        SendPointer(PointerAction.Up, e, ButtonOf(e.InitialPressMouseButton));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        SendPointer(PointerAction.Leave, e, MouseButton.None);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var point = e.GetPosition(this);
        // Avalonia's wheel delta counts wheel clicks with positive Y meaning up; the DOM's positive DeltaY scrolls down. Avalonia
        // has no flag for a touchpad (#1459): on X11 a wheel click is a whole ±1 (a core button 4 to 7, or one increment of
        // XInput2's scroll valuator), a touchpad's smooth scroll a fraction of an increment ((old - new) / increment in its
        // XI2Manager), as on Windows a precise wheel's or touchpad's part of WHEEL_DELTA. Whole clicks animate, fractions are
        // precise and apply at once. Both go as device pixels.
        var whole = e.Delta.X == Math.Round(e.Delta.X) && e.Delta.Y == Math.Round(e.Delta.Y);
        var pixels = WheelClickPixels * Scale;
        _core.SendWheel(new WebViewWheelInput(point.X, point.Y, -e.Delta.X * pixels, -e.Delta.Y * pixels, WheelDeltaMode.Pixel,
            ModifiersOf(e.KeyModifiers), (long)e.Timestamp, whole && IsSmoothWheelScrollingEnabled));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (DomKeyOf(e.Key, e.KeyModifiers) is { } key)
        {
            _core.SendKey(new WebViewKeyInput(KeyAction.Down, key, key, ModifiersOf(e.KeyModifiers)));
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (DomKeyOf(e.Key, e.KeyModifiers) is { } key)
        {
            _core.SendKey(new WebViewKeyInput(KeyAction.Up, key, key, ModifiersOf(e.KeyModifiers)));
            e.Handled = true;
        }
    }

    /// <summary>
    /// Committed text goes to the page's focused text field: typed text as such, the text an IME commits as the end of its
    /// composition (#1384).
    /// </summary>
    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (!string.IsNullOrEmpty(e.Text))
        {
            if (TextInputClient.Composing)
            {
                TextInputClient.Commit(e.Text);
            }
            else
            {
                _core.SendText(e.Text);
            }

            e.Handled = true;
        }
    }

    /// <summary>The surface got the focus (a click, Tab into the view): the focused node of the page, if any, takes it.</summary>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        if (e.Source == this && _focusedNode is not null)
        {
            FollowFocusedNode();
        }
    }

    /// <summary>
    /// Gives the keyboard focus to a new focus proxy for the focused node (Avalonia keeps a control's peer for good, so every node
    /// gets a proxy of its own), or back to the surface when the page has no focused node.
    /// </summary>
    private void FollowFocusedNode()
    {
        var old = _focusProxy;
        if (_focusedNode is null)
        {
            _focusProxy = null;
            if (old is not null)
            {
                Focus();
                VisualChildren.Remove(old);
            }

            return;
        }

        if (old is not null && ReferenceEquals(old.Node, _focusedNode) && old.IsFocused)
        {
            return;
        }

        _focusProxy = new FocusProxy(_focusedNode);
        VisualChildren.Add(_focusProxy);
        _focusProxy.Focus();
        if (old is not null)
        {
            VisualChildren.Remove(old);
        }
    }

    private void SendPointer(PointerAction action, PointerEventArgs e, MouseButton button)
    {
        var point = e.GetCurrentPoint(this);
        var properties = point.Properties;
        var buttons = (properties.IsLeftButtonPressed ? MouseButtons.Left : 0)
            | (properties.IsRightButtonPressed ? MouseButtons.Right : 0)
            | (properties.IsMiddleButtonPressed ? MouseButtons.Middle : 0);
        _core.SendPointer(new WebViewPointerInput(action, point.Position.X, point.Position.Y, button, buttons, ModifiersOf(e.KeyModifiers),
            (long)e.Timestamp));
    }

    private static MouseButton ButtonOf(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed => MouseButton.Left,
        PointerUpdateKind.RightButtonPressed => MouseButton.Right,
        PointerUpdateKind.MiddleButtonPressed => MouseButton.Middle,
        PointerUpdateKind.XButton1Pressed => MouseButton.Back,
        PointerUpdateKind.XButton2Pressed => MouseButton.Forward,
        _ => MouseButton.None,
    };

    private static MouseButton ButtonOf(global::Avalonia.Input.MouseButton button) => button switch
    {
        global::Avalonia.Input.MouseButton.Left => MouseButton.Left,
        global::Avalonia.Input.MouseButton.Right => MouseButton.Right,
        global::Avalonia.Input.MouseButton.Middle => MouseButton.Middle,
        global::Avalonia.Input.MouseButton.XButton1 => MouseButton.Back,
        global::Avalonia.Input.MouseButton.XButton2 => MouseButton.Forward,
        _ => MouseButton.None,
    };

    private static Modifiers ModifiersOf(KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Shift) ? Modifiers.Shift : 0)
        | (modifiers.HasFlag(KeyModifiers.Control) ? Modifiers.Control : 0)
        | (modifiers.HasFlag(KeyModifiers.Alt) ? Modifiers.Alt : 0)
        | (modifiers.HasFlag(KeyModifiers.Meta) ? Modifiers.Meta : 0);

    // DOM key names of the keys the engine handles: scrolling, Tab and Shift+Tab (focus), Enter (a focused link), and A and C
    // for select all and copy (with Ctrl); key and code are the same for these. Marking Tab handled keeps Avalonia from
    // moving its own focus out of the page.
    // Letters are keys only with Ctrl (shortcuts); typed letters arrive as text input.
    private static string? DomKeyOf(Key key, KeyModifiers modifiers) => key switch
    {
        Key.A or Key.C or Key.V or Key.X when !modifiers.HasFlag(KeyModifiers.Control) => null,
        Key.Back => "Backspace",
        Key.Delete => "Delete",
        Key.Tab => "Tab",
        Key.Enter => "Enter",
        Key.Down => "ArrowDown",
        Key.Up => "ArrowUp",
        Key.Left => "ArrowLeft",
        Key.Right => "ArrowRight",
        Key.PageDown => "PageDown",
        Key.PageUp => "PageUp",
        Key.Home => "Home",
        Key.End => "End",
        Key.Space => " ",
        // The context menu key and Shift+F10 open the host's context menu (#1296).
        Key.Apps => "ContextMenu",
        Key.F10 => "F10",
        Key.A => "a",
        Key.C => "c",
        Key.V => "v",
        Key.X => "x",
        _ => null,
    };

    /// <summary>
    /// Stands for one node of the page while it has the focus: no size, no hit testing, no tab stop; its peer is the node's
    /// peer, so the window's focus event names the node. Keys and text input bubble up to the surface.
    /// </summary>
    private sealed class FocusProxy : Control
    {
        public FocusProxy(AutomationPeer node)
        {
            Node = node;
            Width = 0;
            Height = 0;
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Left;
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Top;
            IsHitTestVisible = false;
            Focusable = true;
            KeyboardNavigation.SetIsTabStop(this, false);
        }

        public AutomationPeer Node { get; }

        protected override AutomationPeer OnCreateAutomationPeer() => Node;
    }
}
