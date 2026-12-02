using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The geometry of the thin scrollbars the engine draws inside a scroll container (overflow auto or scroll): shared by the
/// paint phase, which draws them, and Core, which hit-tests them for dragging and track clicks. All rectangles are relative
/// to the container's border box.
/// </summary>
public static class Scrollbars
{
    /// <summary>The thickness of a scrollbar (the gutter a scroll container reserves), in CSS px.</summary>
    public const float Thickness = 10;

    /// <summary>The thumb never gets shorter than this, in CSS px.</summary>
    public const float MinThumbLength = 20;

    /// <summary>The track of the vertical scrollbar; null if the box has none.</summary>
    public static Rect? VerticalTrack(BoxFragment box)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (box.VerticalScrollbarWidth <= 0)
        {
            return null;
        }

        var port = box.Scrollport;
        return new Rect(port.X + port.Width, port.Y, box.VerticalScrollbarWidth, port.Height);
    }

    /// <summary>The track of the horizontal scrollbar; null if the box has none.</summary>
    public static Rect? HorizontalTrack(BoxFragment box)
    {
        ArgumentNullException.ThrowIfNull(box);
        if (box.HorizontalScrollbarHeight <= 0)
        {
            return null;
        }

        var port = box.Scrollport;
        return new Rect(port.X, port.Y + port.Height, port.Width, box.HorizontalScrollbarHeight);
    }

    /// <summary>The thumb of the vertical scrollbar at scroll offset <paramref name="offsetY"/>; null without a bar or overflow.</summary>
    public static Rect? VerticalThumb(BoxFragment box, float offsetY)
    {
        if (VerticalTrack(box) is not { } track || box.MaxScrollOffset.Y <= 0)
        {
            return null;
        }

        var (start, length) = Thumb(track.Height, box.Scrollport.Height, box.MaxScrollOffset.Y, offsetY);
        return new Rect(track.X, track.Y + start, track.Width, length);
    }

    /// <summary>The thumb of the horizontal scrollbar at scroll offset <paramref name="offsetX"/>; null without a bar or overflow.</summary>
    public static Rect? HorizontalThumb(BoxFragment box, float offsetX)
    {
        if (HorizontalTrack(box) is not { } track || box.MaxScrollOffset.X <= 0)
        {
            return null;
        }

        var (start, length) = Thumb(track.Width, box.Scrollport.Width, box.MaxScrollOffset.X, offsetX);
        return new Rect(track.X + start, track.Y, length, track.Height);
    }

    /// <summary>
    /// How far the content scrolls when the thumb moves by one CSS px along a track of <paramref name="trackLength"/>:
    /// the scroll range divided by the room the thumb can travel.
    /// </summary>
    public static float ScrollPerThumbPixel(float trackLength, float portLength, float maxOffset)
    {
        var (_, length) = Thumb(trackLength, portLength, maxOffset, 0);
        var travel = trackLength - length;
        return travel > 0 ? maxOffset / travel : 0;
    }

    private static (float Start, float Length) Thumb(float trackLength, float portLength, float maxOffset, float offset)
    {
        var length = Math.Min(trackLength, Math.Max(MinThumbLength, trackLength * portLength / (portLength + maxOffset)));
        var start = (trackLength - length) * Math.Clamp(offset / maxOffset, 0, 1);
        return (start, length);
    }
}
