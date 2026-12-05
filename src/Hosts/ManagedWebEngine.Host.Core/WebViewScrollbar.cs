namespace ManagedWebEngine.Host;

/// <summary>The parts of the vertical scrollbar a point falls on.</summary>
public enum ScrollbarPart : byte { None, TrackAbove, Thumb, TrackBelow }

/// <summary>
/// The vertical scrollbar of a <see cref="WebViewCore"/> in CSS px of the page: the range (<see cref="Maximum"/>, the
/// <see cref="ViewportSize"/>), the position (<see cref="Value"/>, the page's scroll offset) and the steps. A wrapper with a
/// native scrollbar control copies these values into it and calls <see cref="WebViewCore.ScrollTo"/> when the person moves it;
/// a wrapper that draws the scrollbar itself takes the thumb's geometry, hit testing and dragging from here, for a track of
/// its own size.
/// </summary>
public sealed class WebViewScrollbar
{
    /// <summary>The smallest thumb, in view units.</summary>
    public const double MinThumbLength = 16;

    private readonly Action<double> _scrollTo;
    private (double Pointer, double Value)? _drag;

    internal WebViewScrollbar(Action<double> scrollTo) => _scrollTo = scrollTo;

    /// <summary>The page's vertical scroll offset in CSS px.</summary>
    public double Value { get; internal set; }

    /// <summary>The largest scroll offset: the document's height minus the viewport's.</summary>
    public double Maximum { get; internal set; }

    /// <summary>The viewport's height in CSS px.</summary>
    public double ViewportSize { get; internal set; }

    /// <summary>A page step (Page Down, a click on the track).</summary>
    public double LargeChange { get; internal set; }

    /// <summary>A line step (an arrow button).</summary>
    public double SmallChange { get; internal set; }

    /// <summary>A drag of the thumb is running.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>The thumb in a vertical track (empty when there is nothing to scroll).</summary>
    public WebViewRect ThumbBounds(WebViewRect track)
    {
        if (Maximum <= 0 || track.Height <= 0)
        {
            return default;
        }

        var length = ThumbLength(track);
        var top = track.Y + (track.Height - length) * Math.Clamp(Value / Maximum, 0, 1);
        return new WebViewRect(track.X, top, track.Width, length);
    }

    /// <summary>The part of the scrollbar under a point of a vertical track.</summary>
    public ScrollbarPart HitTest(WebViewRect track, double x, double y)
    {
        if (!track.Contains(x, y) || Maximum <= 0)
        {
            return ScrollbarPart.None;
        }

        var thumb = ThumbBounds(track);
        return y < thumb.Y ? ScrollbarPart.TrackAbove : y >= thumb.Bottom ? ScrollbarPart.TrackBelow : ScrollbarPart.Thumb;
    }

    /// <summary>
    /// A press on the track: on the thumb a drag starts, above or below it the page scrolls one page step. Returns the part hit.
    /// </summary>
    public ScrollbarPart Press(WebViewRect track, double x, double y)
    {
        var part = HitTest(track, x, y);
        switch (part)
        {
            case ScrollbarPart.Thumb:
                _drag = (y, Value);
                break;
            case ScrollbarPart.TrackAbove:
                _scrollTo(Math.Max(0, Value - LargeChange));
                break;
            case ScrollbarPart.TrackBelow:
                _scrollTo(Math.Min(Maximum, Value + LargeChange));
                break;
        }

        return part;
    }

    /// <summary>The pointer moved while the thumb is dragged: the page scrolls by the share of the track it moved.</summary>
    public void Drag(WebViewRect track, double y)
    {
        if (_drag is not { } drag)
        {
            return;
        }

        var free = track.Height - ThumbLength(track);
        if (free <= 0)
        {
            return;
        }

        _scrollTo(Math.Clamp(drag.Value + (y - drag.Pointer) * Maximum / free, 0, Maximum));
    }

    /// <summary>The pointer was released: the drag ends.</summary>
    public void Release() => _drag = null;

    private double ThumbLength(WebViewRect track) =>
        Math.Min(track.Height, Math.Max(MinThumbLength, track.Height * ViewportSize / (Maximum + ViewportSize)));
}
