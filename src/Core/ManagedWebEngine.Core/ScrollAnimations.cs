using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The smooth scrolls of a browsing context (#1292), per scroller: the viewport (keyed by its document) and each scroll
/// container (keyed by its element). A scroll is a time-based ease-in-out from where the scroller is to its target, its
/// duration growing with the square root of the distance up to <see cref="MaxDuration"/>, close to Chrome's programmatic
/// smooth scrolls. A new target while one runs retargets it: a new animation from the current position. Core asks for
/// the positions once per frame (<see cref="Tick"/>); the clock is in milliseconds. A wheel click (#1459) is a short ease-out
/// of <see cref="WheelDuration"/> instead (<see cref="StartWheel"/>), as Chrome animates its wheel scrolls.
/// </summary>
internal sealed class ScrollAnimations(Func<double> now)
{
    /// <summary>The longest smooth scroll, ms.</summary>
    internal const double MaxDuration = 700;

    // Milliseconds per square root of a CSS px: 100 px take 150 ms, 1000 px about 475 ms; from about 2200 px the cap.
    private const double DurationPerRootPixel = 15;

    /// <summary>The duration of a wheel click's scroll, ms (#1459: about 100 to 150 ms, as in Chrome).</summary>
    internal const double WheelDuration = 130;

    private readonly Dictionary<Node, ScrollAnimation> _running = [];

    /// <summary>Whether any scroller animates (the frame clock keeps ticking while it does).</summary>
    public bool Running => _running.Count > 0;

    /// <summary>Whether <paramref name="scroller"/> animates.</summary>
    public bool IsAnimating(Node scroller) => _running.ContainsKey(scroller);

    /// <summary>The position <paramref name="scroller"/> animates to; null if it does not animate.</summary>
    public Point? TargetOf(Node scroller) => _running.TryGetValue(scroller, out var animation) ? animation.To : null;

    /// <summary>
    /// Animates <paramref name="scroller"/> from <paramref name="from"/> (where it is now) to <paramref name="to"/>,
    /// replacing a running animation of it (retargeting); nothing animates when it is already there.
    /// </summary>
    public void Start(Node scroller, Point from, Point to)
    {
        var distance = Math.Sqrt(Math.Pow(to.X - from.X, 2) + Math.Pow(to.Y - from.Y, 2));
        if (distance < 0.5)
        {
            _running.Remove(scroller);
            return;
        }

        _running[scroller] = new ScrollAnimation(from, to, now(), DurationFor(distance), EasingFunction.EaseInOut);
    }

    /// <summary>
    /// Animates a wheel click of <paramref name="scroller"/> from <paramref name="from"/> (where it is now) to
    /// <paramref name="to"/> with a short ease-out, replacing a running animation of it: the caller passes the running
    /// animation's target plus the click as <paramref name="to"/>, so quick clicks extend the scroll instead of jumping.
    /// </summary>
    public void StartWheel(Node scroller, Point from, Point to)
    {
        if (Math.Abs(to.X - from.X) < 0.5 && Math.Abs(to.Y - from.Y) < 0.5)
        {
            _running.Remove(scroller);
            return;
        }

        _running[scroller] = new ScrollAnimation(from, to, now(), WheelDuration, EasingFunction.EaseOut);
    }

    /// <summary>Stops the animation of <paramref name="scroller"/> where it is (an instant scroll takes over).</summary>
    public void Cancel(Node scroller) => _running.Remove(scroller);

    /// <summary>Forgets every animation (a new document).</summary>
    public void Clear() => _running.Clear();

    /// <summary>The duration of a smooth scroll over <paramref name="distance"/> CSS px, ms.</summary>
    public static double DurationFor(double distance) => Math.Min(MaxDuration, Math.Sqrt(Math.Abs(distance)) * DurationPerRootPixel);

    /// <summary>
    /// The position of every animating scroller now, with whether its animation has ended (it is then forgotten, at its
    /// target).
    /// </summary>
    public List<(Node Scroller, Point Position, bool Ended)> Tick()
    {
        var result = new List<(Node, Point, bool)>(_running.Count);
        if (_running.Count == 0)
        {
            return result;
        }

        var time = now();
        foreach (var (scroller, animation) in _running.ToList())
        {
            var (position, ended) = animation.At(time);
            if (ended)
            {
                _running.Remove(scroller);
            }

            result.Add((scroller, position, ended));
        }

        return result;
    }

    private sealed record ScrollAnimation(Point From, Point To, double Start, double Duration, EasingFunction Easing)
    {
        public (Point Position, bool Ended) At(double time)
        {
            var progress = Duration <= 0 ? 1 : Math.Clamp((time - Start) / Duration, 0, 1);
            if (progress >= 1)
            {
                return (To, true);
            }

            var eased = (float)Animations.Easing.Apply(Easing, progress);
            return (new Point(From.X + (To.X - From.X) * eased, From.Y + (To.Y - From.Y) * eased), false);
        }
    }
}
