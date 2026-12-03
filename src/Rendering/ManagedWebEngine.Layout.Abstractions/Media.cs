using ManagedWebEngine.Dom;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>Implemented by Core: what layout needs to know about &lt;video&gt; and &lt;audio&gt; elements (#1202).</summary>
public interface IMediaLookup
{
    /// <summary>The state of the media element <paramref name="element"/>; false if Core keeps none for it (not loaded yet).</summary>
    bool TryGetMedia(Element element, out MediaContent content);
}

/// <summary>
/// A media element as layout and paint see it: the external surface its frames are drawn from (null before the first
/// frame; then the poster shows), the video's natural size, and whether its surface is protected (a hole for the host).
/// </summary>
public sealed record MediaContent(SurfaceId? Surface, Size? VideoSize)
{
    public bool Protected { get; init; }

    /// <summary>The state the engine-drawn controls show.</summary>
    public MediaControlsState Controls { get; init; } = new(true, 0, double.NaN, [], false, 1);

    /// <summary>A notice drawn over the element instead of a black box (#1203): "Media not available", a missing codec plugin.</summary>
    public MediaNotice? Notice { get; init; }
}

/// <summary>
/// A notice over a media element (#1203): <paramref name="Message"/>, and, if not null, the absolute URL of
/// <paramref name="Link"/> on a second line, which a click on the notice follows (the installation page of a missing plugin).
/// </summary>
public sealed record MediaNotice(string Message, string? Link = null);

/// <summary>What the controls show: paused or playing, position and duration in seconds, buffered ranges, mute and volume.</summary>
public sealed record MediaControlsState(bool Paused, double CurrentTime, double Duration, IReadOnlyList<(double Start, double End)> Buffered,
    bool Muted, double Volume);

/// <summary>The parts of the engine-drawn media controls.</summary>
public enum MediaControlPart : byte { PlayPause, Timeline, Time, Mute, Volume, Fullscreen }

/// <summary>
/// The geometry of the engine-drawn controls of a media element (#1202), shared by the paint phase (which draws them) and
/// Core (which hit-tests a click on them): a bar of <see cref="BarHeight"/> px at the bottom of the content box with, from left
/// to right, play/pause, the time, the timeline (buffered ranges and position), mute, volume and, for video, fullscreen.
/// </summary>
public static class MediaControlsLayout
{
    public const float BarHeight = 40;

    private const float Button = 32;
    private const float Gap = 4;
    private const float TimeWidth = 84;
    private const float VolumeWidth = 48;

    /// <summary>
    /// The bar's rectangle in a content box of <paramref name="box"/> (relative to its top-left corner): the bottom
    /// <see cref="BarHeight"/> px of a video, the whole box of an audio element.
    /// </summary>
    public static Rect Bar(Size box, bool video)
    {
        var height = video ? Math.Min(BarHeight, box.Height) : box.Height;
        return new Rect(0, box.Height - height, box.Width, height);
    }

    /// <summary>The parts' rectangles, relative to the content box; parts that do not fit are left out.</summary>
    public static IReadOnlyList<(MediaControlPart Part, Rect Rect)> Parts(Size box, bool video)
    {
        var bar = Bar(box, video);
        var top = bar.Y + (bar.Height - Button) / 2;
        var parts = new List<(MediaControlPart, Rect)>();
        var left = Gap;
        var right = box.Width - Gap;
        parts.Add((MediaControlPart.PlayPause, new Rect(left, top, Button, Button)));
        left += Button + Gap;
        if (video)
        {
            right -= Button;
            parts.Add((MediaControlPart.Fullscreen, new Rect(right, top, Button, Button)));
            right -= Gap;
        }

        right -= VolumeWidth;
        var volume = new Rect(right, top, VolumeWidth, Button);
        right -= Gap + Button;
        var mute = new Rect(right, top, Button, Button);
        right -= Gap;
        var time = new Rect(left, top, TimeWidth, Button);
        left += TimeWidth + Gap;
        if (right - left >= 16)
        {
            parts.Add((MediaControlPart.Time, time));
            parts.Add((MediaControlPart.Timeline, new Rect(left, top, right - left, Button)));
            parts.Add((MediaControlPart.Mute, mute));
            parts.Add((MediaControlPart.Volume, volume));
        }

        return parts;
    }

    /// <summary>The height of a line of a <see cref="MediaNotice"/> (12 px text).</summary>
    public const float NoticeLineHeight = 16;

    /// <summary>
    /// The panel of a <see cref="MediaNotice"/> with <paramref name="lines"/> lines, relative to the content box. On a video it
    /// is as wide as the box less 8 px each side, centred in the part above the controls bar (in the whole box of a video too
    /// low for both). On an audio element, whose box is the controls bar, it takes the place of the time and the timeline,
    /// which are then not drawn; play/pause, mute and volume stay.
    /// </summary>
    public static Rect Notice(Size box, bool video, int lines)
    {
        if (!video)
        {
            var parts = Parts(box, video: false);
            var left = Button + 2 * Gap;
            var right = box.Width - Gap;
            if (parts.Any(p => p.Part == MediaControlPart.Time) && parts.Any(p => p.Part == MediaControlPart.Timeline))
            {
                left = parts.First(p => p.Part == MediaControlPart.Time).Rect.X;
                var timeline = parts.First(p => p.Part == MediaControlPart.Timeline).Rect;
                right = timeline.X + timeline.Width;
            }

            var barHeight = Math.Min(box.Height, lines * NoticeLineHeight + 8);
            return new Rect(left, (box.Height - barHeight) / 2, Math.Max(0, right - left), barHeight);
        }

        var areaHeight = box.Height >= BarHeight * 2 ? box.Height - BarHeight : box.Height;
        var height = Math.Min(areaHeight, lines * NoticeLineHeight + 8);
        return new Rect(8, (areaHeight - height) / 2, Math.Max(0, box.Width - 16), height);
    }

    /// <summary>The part under <paramref name="point"/> (relative to the content box); null outside every part.</summary>
    public static MediaControlPart? HitTest(Size box, bool video, Point point)
    {
        foreach (var (part, rect) in Parts(box, video))
        {
            if (point.X >= rect.X && point.X < rect.X + rect.Width && point.Y >= rect.Y && point.Y < rect.Y + rect.Height)
            {
                return part;
            }
        }

        return null;
    }

    /// <summary>
    /// Where along a slider part (timeline, volume) <paramref name="point"/> lies, from 0 at its left to 1 at its right.
    /// </summary>
    public static double Fraction(Rect part, Point point) =>
        part.Width <= 0 ? 0 : Math.Clamp((point.X - part.X) / part.Width, 0, 1);

    /// <summary>The time as the controls show it: "m:ss / m:ss" ("--:--" for an unknown duration).</summary>
    public static string TimeText(double current, double duration) => $"{Format(current)} / {Format(duration)}";

    private static string Format(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds))
        {
            return "--:--";
        }

        var total = (int)Math.Floor(Math.Max(0, seconds));
        return total >= 3600
            ? $"{total / 3600}:{total / 60 % 60:00}:{total % 60:00}"
            : $"{total / 60}:{total % 60:00}";
    }
}

/// <summary>
/// What the box tree builder resolved for a media element: its state (null before Core keeps one), whether it is a video,
/// whether the frame shows instead of the poster, whether controls are drawn, and their time label, shaped.
/// </summary>
public sealed record MediaBoxContent(MediaContent? Content, bool IsVideo, bool ShowsVideo, bool HasControls)
{
    public ShapedText? TimeLabel { get; init; }

    /// <summary>The ascent of the 12 px font of the time label and the notice lines.</summary>
    public float TimeLabelAscent { get; init; }

    /// <summary>The lines of the content's <see cref="MediaContent.Notice"/>, shaped (message, then link); empty without one.</summary>
    public IReadOnlyList<ShapedText> NoticeLines { get; init; } = [];
}

/// <summary>
/// The content of a media element's content box, laid out by layout: the rectangle the video is drawn into (object-fit
/// resolved, relative to the fragment), the media state, whether controls are drawn, and the time label shaped for them.
/// </summary>
public sealed class MediaFragment : Fragment
{
    public MediaFragment(Point offset, Size size, Node? node, Css.ComputedStyle style, MediaContent? content, Rect videoRect)
        : base(offset, size, node)
    {
        Style = style;
        Content = content;
        VideoRect = videoRect;
    }

    public Css.ComputedStyle Style { get; }

    /// <summary>Null before Core keeps a state for the element (the controls show their initial state).</summary>
    public MediaContent? Content { get; }

    public Rect VideoRect { get; }

    /// <summary>True for &lt;video&gt;: a video surface and a fullscreen button.</summary>
    public bool IsVideo { get; init; }

    /// <summary>True when the frame (not the poster) shows.</summary>
    public bool ShowsVideo { get; init; }

    /// <summary>The controls attribute is present.</summary>
    public bool HasControls { get; init; }

    /// <summary>The time label of the controls, shaped; null without controls.</summary>
    public ShapedText? TimeLabel { get; init; }

    /// <summary>The ascent of the time label's font, for its baseline (the notice lines use the same font).</summary>
    public float TimeLabelAscent { get; init; }

    /// <summary>The lines of the notice, shaped (message, then link); empty without a notice.</summary>
    public IReadOnlyList<ShapedText> NoticeLines { get; init; } = [];
}
