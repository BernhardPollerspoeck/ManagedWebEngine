using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Key = System.Windows.Input.Key;
using WpfCursor = System.Windows.Input.Cursor;

namespace ManagedWebEngine.Host.Wpf;

/// <summary>
/// The page surface of a <see cref="WebView"/>: shows the engine's frames (BGRA8 premultiplied, in device pixels) in a
/// <see cref="WriteableBitmap"/> at the window's device scale (per-monitor DPI) and maps mouse, wheel, key and text input onto
/// the core's neutral input (Tab stays in the page: the engine moves the focus between the page's links). Positions go to the
/// core in DIPs; it sends them in device pixels. The IME is on: WPF's text composition (TextCompositionManager) raises the
/// composition (TextInputStart, TextInputUpdate) and the committed text (TextInput); both go to the page, which shows the
/// composition inline (#1384), and the IME's windows are placed at the page's caret.
/// </summary>
internal sealed class PageSurface : FrameworkElement
{
    private readonly WebViewCore _core;
    private WriteableBitmap? _bitmap;
    private bool _composing;

    /// <param name="core">The web view's core: the input goes to it (Ctrl+V raises its PasteRequested).</param>
    public PageSurface(WebViewCore core)
    {
        _core = core;
        Focusable = true;
        ClipToBounds = true;
        InputMethod.SetIsInputMethodEnabled(this, true);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.None);
        // The IME's composition goes to the page, shown inline in its focused text field (#1384).
        AddHandler(TextCompositionManager.TextInputStartEvent, new TextCompositionEventHandler(OnComposition), true);
        AddHandler(TextCompositionManager.TextInputUpdateEvent, new TextCompositionEventHandler(OnComposition), true);
        core.TextInputCaretChanged += (_, _) => PlaceImeWindows();
    }

    /// <summary>Places the IME's windows at a caret rectangle in device px of the window; tests watch it.</summary>
    internal Action<nint, Int32Rect> ImeWindowPlacer = PlaceImeWindows;

    // TextInputStart and TextInputUpdate: the IME's composition text so far (an empty one while composing: all deleted). WPF's
    // TextComposition has no cursor inside the composition, so the page's caret stays at its end (moving between clauses with
    // the arrow keys is not shown).
    private void OnComposition(object sender, TextCompositionEventArgs e)
    {
        var text = e.TextComposition.CompositionText is { Length: > 0 } composition ? composition : e.Text;
        if (string.IsNullOrEmpty(text) && !_composing)
        {
            return;
        }

        if (!_composing)
        {
            _composing = true;
            PlaceImeWindows();
        }

        _core.UpdateComposition(text ?? string.Empty, text?.Length ?? 0, text?.Length ?? 0);
        e.Handled = true;
    }

    // The caret of the page's focused text field, in device px of the window, places the IME's windows.
    private void PlaceImeWindows()
    {
        if (_core.TextInputCaret is not { } caret || PresentationSource.FromVisual(this) is not HwndSource { RootVisual: { } root } source)
        {
            return;
        }

        var toDevice = source.CompositionTarget.TransformToDevice;
        var topLeft = toDevice.Transform(TransformToAncestor(root).Transform(new Point(caret.X, caret.Y)));
        var bottomRight = toDevice.Transform(TransformToAncestor(root).Transform(new Point(caret.X + caret.Width, caret.Y + caret.Height)));
        ImeWindowPlacer(source.Handle, new Int32Rect((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y),
            Math.Max(1, (int)Math.Round(bottomRight.X - topLeft.X)), Math.Max(1, (int)Math.Round(bottomRight.Y - topLeft.Y))));
    }

    /// <summary>The composition window at the caret and the candidate window below it, never over it (Imm32).</summary>
    private static void PlaceImeWindows(nint window, Int32Rect caret)
    {
        var context = ImmGetContext(window);
        if (context == 0)
        {
            return;
        }

        try
        {
            var composition = new CompositionForm { Style = CfsPoint, X = caret.X, Y = caret.Y };
            ImmSetCompositionWindow(context, ref composition);
            var candidate = new CandidateForm
            {
                Style = CfsExclude, X = caret.X, Y = caret.Y + caret.Height,
                Left = caret.X, Top = caret.Y, Right = caret.X + caret.Width, Bottom = caret.Y + caret.Height,
            };
            ImmSetCandidateWindow(context, ref candidate);
        }
        finally
        {
            ImmReleaseContext(window, context);
        }
    }

    private const int CfsPoint = 0x0002;
    private const int CfsExclude = 0x0080;

    [DllImport("imm32.dll")]
    private static extern nint ImmGetContext(nint window);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmReleaseContext(nint window, nint context);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCompositionWindow(nint context, ref CompositionForm form);

    [DllImport("imm32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ImmSetCandidateWindow(nint context, ref CandidateForm form);

    // COMPOSITIONFORM: the style, the current position and the area (unused with CFS_POINT).
    [StructLayout(LayoutKind.Sequential)]
    private struct CompositionForm
    {
        public int Style;
        public int X;
        public int Y;
        public int AreaLeft;
        public int AreaTop;
        public int AreaRight;
        public int AreaBottom;
    }

    // CANDIDATEFORM: the candidate list's index (0), the style, the current position and the area to keep free (CFS_EXCLUDE).
    [StructLayout(LayoutKind.Sequential)]
    private struct CandidateForm
    {
        public int Index;
        public int Style;
        public int X;
        public int Y;
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>The bitmap of the last frame (null before the first one).</summary>
    internal WriteableBitmap? Bitmap => _bitmap;

    /// <summary>Copies the core's frame into the bitmap and redraws.</summary>
    public void ShowFrame(WebViewFrame frame)
    {
        if (_bitmap is null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
        {
            _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Pbgra32, null);
        }

        _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Stride, 0);
        InvalidateVisual();
    }

    /// <summary>
    /// The surface has the keyboard focus while the page does: it shares the web view's peer, so a screen reader that follows
    /// the focus reaches the page and from there its focused node.
    /// </summary>
    protected override AutomationPeer OnCreateAutomationPeer() =>
        Parent is FrameworkElement { Parent: WebView view } ? UIElementAutomationPeer.CreatePeerForElement(view) : base.OnCreateAutomationPeer();

    /// <summary>The nearest of WPF's standard cursors to a CSS cursor (WPF has no grab, zoom or resize-edge cursors).</summary>
    internal static WpfCursor? CursorOf(CursorKind cursor) => cursor switch
    {
        CursorKind.Default => null,
        CursorKind.Pointer or CursorKind.Grab or CursorKind.Grabbing => Cursors.Hand,
        CursorKind.None => Cursors.None,
        CursorKind.Help => Cursors.Help,
        CursorKind.Progress => Cursors.AppStarting,
        CursorKind.Wait => Cursors.Wait,
        CursorKind.Cell or CursorKind.Crosshair => Cursors.Cross,
        CursorKind.Text or CursorKind.VerticalText => Cursors.IBeam,
        CursorKind.Move or CursorKind.AllScroll => Cursors.SizeAll,
        CursorKind.NoDrop or CursorKind.NotAllowed => Cursors.No,
        CursorKind.ColResize or CursorKind.EwResize or CursorKind.EResize or CursorKind.WResize => Cursors.SizeWE,
        CursorKind.RowResize or CursorKind.NsResize or CursorKind.NResize or CursorKind.SResize => Cursors.SizeNS,
        CursorKind.NeResize or CursorKind.SwResize or CursorKind.NeswResize => Cursors.SizeNESW,
        CursorKind.NwResize or CursorKind.SeResize or CursorKind.NwseResize => Cursors.SizeNWSE,
        _ => Cursors.Arrow,
    };

    protected override void OnRender(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        if (_bitmap is { } bitmap)
        {
            // The frame has the surface's size in device pixels (zoom changes only the device scale the engine lays out with).
            var scale = _core.Scale > 0 ? _core.Scale : 1;
            context.DrawImage(bitmap, new Rect(0, 0, bitmap.PixelWidth / scale, bitmap.PixelHeight / scale));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SendPointer(PointerAction.Move, e, MouseButton.None);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        CaptureMouse();
        SendPointer(PointerAction.Down, e, ButtonOf(e.ChangedButton));
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        SendPointer(PointerAction.Up, e, ButtonOf(e.ChangedButton));
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released
            && e.MiddleButton == MouseButtonState.Released)
        {
            ReleaseMouseCapture();
        }

        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SendPointer(PointerAction.Leave, e, MouseButton.None);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var point = e.GetPosition(this);
        _core.SendWheel(WheelOf(point.X, point.Y, e.Delta, ModifiersOf(Keyboard.Modifiers), e.Timestamp));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (DomKeyOf(KeyOf(e), Keyboard.Modifiers) is { } key)
        {
            _core.SendKey(new WebViewKeyInput(KeyAction.Down, key, key, ModifiersOf(Keyboard.Modifiers), e.IsRepeat, e.Timestamp));
            // Space stays unhandled: WPF translates only an unhandled key-down into a character (TranslateMessage, then
            // TextInput), and a focused text field of the page takes the space as that text, as in the Avalonia control.
            e.Handled = key != " ";
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (DomKeyOf(KeyOf(e), Keyboard.Modifiers) is { } key)
        {
            _core.SendKey(new WebViewKeyInput(KeyAction.Up, key, key, ModifiersOf(Keyboard.Modifiers), false, e.Timestamp));
            e.Handled = true;
        }
    }

    /// <summary>
    /// Committed text goes to the page's focused text field (#1384): typed text as such; while the IME composes (WPF raised
    /// TextInputStart and TextInputUpdate, sent as the composition), the result commits the composition, and an empty result
    /// cancels it.
    /// </summary>
    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (_composing)
        {
            _composing = false;
            if (string.IsNullOrEmpty(e.Text))
            {
                _core.CancelComposition();
            }
            else
            {
                _core.CommitComposition(e.Text);
            }

            e.Handled = true;
        }
        else if (!string.IsNullOrEmpty(e.Text))
        {
            _core.SendText(e.Text);
            e.Handled = true;
        }
    }

    /// <summary>A wheel turn as the core's wheel input: WPF's delta is 120 per notch with positive up; the DOM's positive DeltaY scrolls down.</summary>
    internal static WebViewWheelInput WheelOf(double x, double y, int delta, Modifiers modifiers, long timestamp) =>
        new(x, y, 0, -delta / 120.0, WheelDeltaMode.Line, modifiers, timestamp);

    internal static MouseButton ButtonOf(System.Windows.Input.MouseButton button) => button switch
    {
        System.Windows.Input.MouseButton.Left => MouseButton.Left,
        System.Windows.Input.MouseButton.Right => MouseButton.Right,
        System.Windows.Input.MouseButton.Middle => MouseButton.Middle,
        System.Windows.Input.MouseButton.XButton1 => MouseButton.Back,
        System.Windows.Input.MouseButton.XButton2 => MouseButton.Forward,
        _ => MouseButton.None,
    };

    internal static Modifiers ModifiersOf(ModifierKeys modifiers) =>
        (modifiers.HasFlag(ModifierKeys.Shift) ? Modifiers.Shift : 0)
        | (modifiers.HasFlag(ModifierKeys.Control) ? Modifiers.Control : 0)
        | (modifiers.HasFlag(ModifierKeys.Alt) ? Modifiers.Alt : 0)
        | (modifiers.HasFlag(ModifierKeys.Windows) ? Modifiers.Meta : 0);

    // DOM key names of the keys the engine handles: scrolling, Tab and Shift+Tab (focus), Enter (a focused link), Backspace
    // and Delete in text fields, and A, C, V and X for select all, copy, paste and cut (with Ctrl); key and code are the same
    // for these, as in the Avalonia control. Marking Tab handled keeps WPF from moving its own focus out of the page.
    // Letters are keys only with Ctrl (shortcuts); typed letters arrive as text input.
    internal static string? DomKeyOf(Key key, ModifierKeys modifiers) => key switch
    {
        Key.A or Key.C or Key.V or Key.X when !modifiers.HasFlag(ModifierKeys.Control) => null,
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

    /// <summary>The key itself: WPF reports Key.System for keys with Alt and Key.ImeProcessed for keys the IME takes.</summary>
    private static Key KeyOf(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => Key.None,
        _ => e.Key,
    };

    private void SendPointer(PointerAction action, MouseEventArgs e, MouseButton button)
    {
        var point = e.GetPosition(this);
        var buttons = (e.LeftButton == MouseButtonState.Pressed ? MouseButtons.Left : 0)
            | (e.RightButton == MouseButtonState.Pressed ? MouseButtons.Right : 0)
            | (e.MiddleButton == MouseButtonState.Pressed ? MouseButtons.Middle : 0);
        _core.SendPointer(new WebViewPointerInput(action, point.X, point.Y, button, buttons, ModifiersOf(Keyboard.Modifiers), e.Timestamp));
    }
}
