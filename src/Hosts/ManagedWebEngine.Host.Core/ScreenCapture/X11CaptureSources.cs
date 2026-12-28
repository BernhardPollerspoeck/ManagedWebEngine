namespace ManagedWebEngine.Host.ScreenCapture;

/// <summary>A monitor of the X11 screen (XRandR): its name and its area in the root window.</summary>
internal sealed record X11Monitor(string Name, int X, int Y, int Width, int Height, bool Primary);

/// <summary>A client window of the X11 screen: its title, its size and whether it is shown (viewable).</summary>
internal sealed record X11Window(string Title, int Width, int Height, bool Viewable);

/// <summary>What the source list reads of an X11 display; <see cref="X11Display"/> over Xlib, a fake in the tests.</summary>
internal interface IX11Source
{
    ulong Root { get; }

    int RootWidth { get; }

    int RootHeight { get; }

    /// <summary>The monitors (XRRGetMonitors); empty when RandR is missing.</summary>
    IReadOnlyList<X11Monitor> Monitors();

    /// <summary>The window manager's client windows (_NET_CLIENT_LIST), oldest first.</summary>
    IReadOnlyList<ulong> ClientWindows();

    /// <summary>A client window's title and attributes; null when it is gone.</summary>
    X11Window? Window(ulong window);

    /// <summary>The preview of an area of a drawable (XGetImage) at most <paramref name="maxWidth"/> × <paramref name="maxHeight"/>; null when it cannot be read.</summary>
    ScreenCaptureThumbnail? Thumbnail(ulong drawable, int x, int y, int width, int height, int maxWidth, int maxHeight);
}

/// <summary>
/// The sources of an X11 session for the own dialog (#1513): the monitors (XRandR; the whole root window without it) and the
/// shown client windows with a title (_NET_CLIENT_LIST, newest first), each with a preview.
/// </summary>
internal static class X11CaptureSources
{
    public const int ThumbnailWidth = 320;
    public const int ThumbnailHeight = 180;

    public static IReadOnlyList<ScreenCaptureCandidate> List(IX11Source source, ScreenCaptureOptions options)
    {
        var candidates = new List<ScreenCaptureCandidate>();
        if (options.Monitors)
        {
            var monitors = source.Monitors();
            if (monitors.Count == 0)
            {
                monitors = [new X11Monitor("Screen", 0, 0, source.RootWidth, source.RootHeight, true)];
            }

            foreach (var monitor in monitors.OrderByDescending(monitor => monitor.Primary).ThenBy(monitor => monitor.X).ThenBy(monitor => monitor.Y))
            {
                candidates.Add(new ScreenCaptureCandidate(ScreenCaptureKind.Monitor, source.Root, monitor.Name, monitor.X, monitor.Y, monitor.Width,
                    monitor.Height, source.Thumbnail(source.Root, monitor.X, monitor.Y, monitor.Width, monitor.Height, ThumbnailWidth, ThumbnailHeight)));
            }
        }

        if (options.Windows)
        {
            foreach (var id in source.ClientWindows().Reverse())
            {
                if (source.Window(id) is not { Viewable: true, Width: > 0, Height: > 0 } window || string.IsNullOrWhiteSpace(window.Title))
                {
                    continue;
                }

                candidates.Add(new ScreenCaptureCandidate(ScreenCaptureKind.Window, id, window.Title, 0, 0, window.Width, window.Height,
                    source.Thumbnail(id, 0, 0, window.Width, window.Height, ThumbnailWidth, ThumbnailHeight)));
            }
        }

        return candidates;
    }

    /// <summary>
    /// Scales a BGRA picture (rows <paramref name="stride"/> bytes apart) down to fit <paramref name="maxWidth"/> ×
    /// <paramref name="maxHeight"/> with its aspect ratio (nearest pixel, never up) and makes it opaque: XGetImage leaves the
    /// alpha byte of a 24-bit visual undefined.
    /// </summary>
    public static ScreenCaptureThumbnail Scale(ReadOnlySpan<byte> bgra, int width, int height, int stride, int maxWidth, int maxHeight)
    {
        var factor = Math.Min(1, Math.Min((double)maxWidth / width, (double)maxHeight / height));
        var w = Math.Max(1, (int)Math.Round(width * factor));
        var h = Math.Max(1, (int)Math.Round(height * factor));
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var row = Math.Min(height - 1, (int)((y + 0.5) * height / h)) * stride;
            for (var x = 0; x < w; x++)
            {
                var from = row + Math.Min(width - 1, (int)((x + 0.5) * width / w)) * 4;
                var to = (y * w + x) * 4;
                pixels[to] = bgra[from];
                pixels[to + 1] = bgra[from + 1];
                pixels[to + 2] = bgra[from + 2];
                pixels[to + 3] = 255;
            }
        }

        return new ScreenCaptureThumbnail(w, h, pixels);
    }
}
