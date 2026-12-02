using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// The page surface: shows the engine's frames (BGRA8 premultiplied, in device pixels) through Avalonia's Skia renderer at
/// the window's scale factor, reports its size in device pixels, and turns pointer, wheel and key events into input
/// messages (Tab stays in the page: the engine moves the focus between the page's links). Knows only the host messages, so it can later move into ManagedWebEngine.Host.Avalonia.
/// </summary>
internal sealed class PageView : Control
{
    private WriteableBitmap? _bitmap;
    private float _frameScale = 1;
    private (int Width, int Height, float Scale) _reportedViewport;

    public PageView()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    /// <summary>The page's size in device pixels and the scale changed.</summary>
    public event Action<int, int, float>? ViewportChanged;

    public IEngineConnection? Connection { get; set; }

    public PageId Page { get; set; }

    public float Scale => (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);

    /// <summary>Copies a frame into the bitmap and redraws.</summary>
    public void ShowFrame(FrameReady frame, ReadOnlySpan<byte> pixels)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        if (_bitmap is null || _bitmap.PixelSize != size || _frameScale != frame.DeviceScale)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(size, new Vector(96 * frame.DeviceScale, 96 * frame.DeviceScale), PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            _frameScale = frame.DeviceScale;
        }

        using (var target = _bitmap.Lock())
        {
            unsafe
            {
                var rowBytes = frame.Width * 4;
                for (var y = 0; y < frame.Height; y++)
                {
                    var source = pixels.Slice(y * frame.Buffer.Stride, rowBytes);
                    source.CopyTo(new Span<byte>((byte*)target.Address + y * target.RowBytes, rowBytes));
                }
            }
        }

        InvalidateVisual();
    }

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

    /// <summary>Reports the viewport again (size or scale may have changed).</summary>
    public void ReportViewport()
    {
        var scale = Scale;
        var viewport = ((int)Math.Ceiling(Bounds.Width * scale), (int)Math.Ceiling(Bounds.Height * scale), scale);
        if (viewport.Item1 <= 0 || viewport.Item2 <= 0 || viewport == _reportedViewport)
        {
            return;
        }

        _reportedViewport = viewport;
        ViewportChanged?.Invoke(viewport.Item1, viewport.Item2, viewport.scale);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (_bitmap is { } bitmap)
        {
            var size = bitmap.PixelSize;
            context.DrawImage(bitmap, new Rect(0, 0, size.Width, size.Height),
                new Rect(0, 0, size.Width / _frameScale, size.Height / _frameScale));
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ReportViewport();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        SendPointer(PointerAction.Move, e, MouseButton.None);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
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
        var scale = Scale;
        // Avalonia's wheel delta is in lines with positive Y meaning up; the DOM's positive DeltaY scrolls down.
        Send(new WheelInput(Page, (float)point.X * scale, (float)point.Y * scale, (float)-e.Delta.X, (float)-e.Delta.Y,
            WheelDeltaMode.Line, ModifiersOf(e.KeyModifiers), (long)e.Timestamp));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (DomKeyOf(e.Key) is { } key)
        {
            Send(new KeyInput(Page, KeyAction.Down, key, key, ModifiersOf(e.KeyModifiers), false, 0));
            e.Handled = true;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (DomKeyOf(e.Key) is { } key)
        {
            Send(new KeyInput(Page, KeyAction.Up, key, key, ModifiersOf(e.KeyModifiers), false, 0));
            e.Handled = true;
        }
    }

    private void SendPointer(PointerAction action, PointerEventArgs e, MouseButton button)
    {
        var point = e.GetCurrentPoint(this);
        var scale = Scale;
        var properties = point.Properties;
        var buttons = (properties.IsLeftButtonPressed ? MouseButtons.Left : 0)
            | (properties.IsRightButtonPressed ? MouseButtons.Right : 0)
            | (properties.IsMiddleButtonPressed ? MouseButtons.Middle : 0);
        Send(new PointerInput(Page, action, (float)point.Position.X * scale, (float)point.Position.Y * scale, button, buttons,
            ModifiersOf(e.KeyModifiers), (long)e.Timestamp));
    }

    private void Send(HostMessage message)
    {
        if (Connection is { } connection)
        {
            _ = connection.SendAsync(message).AsTask();
        }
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

    private static MouseButton ButtonOf(Avalonia.Input.MouseButton button) => button switch
    {
        Avalonia.Input.MouseButton.Left => MouseButton.Left,
        Avalonia.Input.MouseButton.Right => MouseButton.Right,
        Avalonia.Input.MouseButton.Middle => MouseButton.Middle,
        Avalonia.Input.MouseButton.XButton1 => MouseButton.Back,
        Avalonia.Input.MouseButton.XButton2 => MouseButton.Forward,
        _ => MouseButton.None,
    };

    private static Modifiers ModifiersOf(KeyModifiers modifiers) =>
        (modifiers.HasFlag(KeyModifiers.Shift) ? Modifiers.Shift : 0)
        | (modifiers.HasFlag(KeyModifiers.Control) ? Modifiers.Control : 0)
        | (modifiers.HasFlag(KeyModifiers.Alt) ? Modifiers.Alt : 0)
        | (modifiers.HasFlag(KeyModifiers.Meta) ? Modifiers.Meta : 0);

    // DOM key names of the keys the engine handles: scrolling, Tab and Shift+Tab (focus), Enter (a focused link); key and
    // code are the same for these. Marking Tab handled keeps Avalonia from moving its own focus out of the page.
    private static string? DomKeyOf(Key key) => key switch
    {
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
        _ => null,
    };
}
