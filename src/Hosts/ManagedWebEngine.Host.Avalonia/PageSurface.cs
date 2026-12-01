using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ManagedWebEngine.Host.Avalonia;

/// <summary>
/// The page surface of a <see cref="WebView"/>: shows the engine's frames (BGRA8 premultiplied, in device pixels) through
/// Avalonia's renderer at the window's scale factor and turns pointer, wheel and key events into input messages. Positions
/// are sent in device pixels (the window's scale, without zoom); the engine divides them by the device scale it got.
/// </summary>
internal sealed class PageSurface : Control
{
    private readonly Action<HostMessage> _send;
    private WriteableBitmap? _bitmap;

    public PageSurface(Action<HostMessage> send)
    {
        _send = send;
        Focusable = true;
        ClipToBounds = true;
    }

    public PageId Page { get; set; }

    /// <summary>Device pixels per DIP of the window (its render scaling); zoom is not part of it.</summary>
    public float Scale => (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);

    /// <summary>Copies a frame into the bitmap and redraws.</summary>
    public void ShowFrame(FrameReady frame, ReadOnlySpan<byte> pixels)
    {
        var size = new PixelSize(frame.Width, frame.Height);
        if (_bitmap is null || _bitmap.PixelSize != size)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(size, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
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
        Cursor = cursor == CursorKind.Pointer ? new Cursor(StandardCursorType.Hand) : Cursor.Default;

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
        if (_bitmap is { } bitmap)
        {
            // The frame has the surface's size in device pixels (zoom changes only the device scale the engine lays out with).
            var size = bitmap.PixelSize;
            var scale = Scale;
            context.DrawImage(bitmap, new Rect(0, 0, size.Width, size.Height), new Rect(0, 0, size.Width / scale, size.Height / scale));
        }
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

    private void Send(HostMessage message) => _send(message);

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

    // DOM key names of the keys the engine scrolls with; key and code are the same for these.
    private static string? DomKeyOf(Key key) => key switch
    {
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
