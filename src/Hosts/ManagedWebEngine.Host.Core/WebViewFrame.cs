namespace ManagedWebEngine.Host;

/// <summary>
/// The latest frame of a <see cref="WebViewCore"/>: BGRA8 premultiplied pixels, rows of <see cref="Stride"/> bytes, in device
/// pixels of the size the core reported (<see cref="Scale"/> device pixels per view unit, zoom included). The core copied it out
/// of the engine's frame buffer and acknowledged it, so the engine draws the next one; the next frame of the same size reuses
/// <see cref="Pixels"/>, so a wrapper copies them into its own bitmap when <see cref="WebViewCore.FrameReceived"/> is raised.
/// </summary>
public sealed class WebViewFrame(long frameId, int width, int height, float scale, byte[] pixels)
{
    public long FrameId { get; } = frameId;

    public int Width { get; } = width;

    public int Height { get; } = height;

    /// <summary>The device scale the engine laid the frame out with (the view's scale times the zoom).</summary>
    public float Scale { get; } = scale;

    public int Stride => Width * 4;

    public byte[] Pixels { get; } = pixels;
}

/// <summary>A rectangle in the view's coordinates (device-independent pixels from the page area's top-left corner).</summary>
public readonly record struct WebViewRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;

    public bool Contains(double x, double y) => x >= X && x < Right && y >= Y && y < Bottom;
}
