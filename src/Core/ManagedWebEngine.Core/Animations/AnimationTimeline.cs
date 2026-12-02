using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Core.Animations;

/// <summary>What an animation event reports (CSS Transitions 1, §6; CSS Animations 1, §5).</summary>
internal enum AnimationEventKind : byte
{
    TransitionRun, TransitionStart, TransitionEnd, TransitionCancel,
    AnimationStart, AnimationIteration, AnimationEnd, AnimationCancel,
}

/// <summary>
/// One animation event as data: the element, the kind, the property name (transitions) or the animation name, and the
/// elapsed time in ms. They are collected until a later ticket dispatches them as DOM events.
/// </summary>
internal readonly record struct AnimationEvent(Element Target, AnimationEventKind Kind, string Name, double ElapsedTime);

/// <summary>
/// The outcome of one timeline update: whether an animated value changed, whether a changed property needs layout, whether
/// an inherited property changed (the children need a second style pass), and per element whose change needs only paint its
/// style before and after.
/// </summary>
internal sealed record TimelineUpdate(bool Changed, bool NeedsLayout, bool NeedsRestyle,
    IReadOnlyDictionary<Element, (ComputedStyle Old, ComputedStyle New)> PaintChanged)
{
    public static TimelineUpdate None { get; } = new(false, false, false, new Dictionary<Element, (ComputedStyle, ComputedStyle)>());
}

/// <summary>
/// The animation timeline of one document (#1184): CSS transitions started by changes of the computed values (CSS
/// Transitions 1) and CSS animations from animation-name and @keyframes (CSS Animations 1). It runs right after the style
/// engine: it notices new computed styles, starts, updates and cancels transitions and animations, and writes the animated
/// style over each animated element's computed style before layout and paint. Time is in ms on the page's clock; with a
/// fixed time (the headless host's --animation-time) every transition and animation is sampled that long after it started.
/// </summary>
internal sealed class AnimationTimeline
{
    private readonly IStyleEngine _styleEngine;
    private readonly Func<double> _clock;
    private readonly double? _fixedTime;
    private readonly Dictionary<Element, State> _states = new(ReferenceEqualityComparer.Instance);

    public AnimationTimeline(IStyleEngine styleEngine, Func<double> clock, double? fixedTime = null)
    {
        _styleEngine = styleEngine;
        _clock = clock;
        _fixedTime = fixedTime;
    }

    /// <summary>The events since the last <see cref="Events"/> clear, in the order they happened.</summary>
    public List<AnimationEvent> Events { get; } = [];

    /// <summary>
    /// True while a transition or an animation is running, so the page needs another frame; false when the page is idle, when
    /// every animation is paused or has ended, and always with a fixed time.
    /// </summary>
    public bool NeedsFrames { get; private set; }

    private double Now => _fixedTime ?? _clock();

    // With a fixed time every transition and animation starts at 0 and is sampled at the fixed time.
    private double StartTime => _fixedTime is null ? _clock() : 0;

    /// <summary>
    /// Puts every animated element's own style back into <see cref="Element.StyleData"/>; runs right before the style
    /// engine's update, so the style engine compares a new style with the element's own one, not with an animated value
    /// that happens to be equal to it. <see cref="Update"/> writes the animated styles again. An element with an animated
    /// inherited value keeps it, so that restyled children inherit the animated value.
    /// </summary>
    public void RestoreBaseStyles()
    {
        foreach (var (element, state) in _states)
        {
            if (!ReferenceEquals(state.Applied, state.Base) && !state.AnimatesInherited && ReferenceEquals(element.StyleData, state.Applied))
            {
                element.StyleData = state.Base;
            }
        }
    }

    /// <summary>
    /// Runs after the style engine's update. <paramref name="restylePass"/> is the second pass after the children of an
    /// element with an animated inherited property were restyled: then new computed styles start no transitions.
    /// </summary>
    public TimelineUpdate Update(Document document, bool restylePass = false)
    {
        var now = Now;
        var changed = false;
        var needsLayout = false;
        var needsRestyle = false;
        var needsFrames = false;
        Dictionary<Element, (ComputedStyle, ComputedStyle)>? paintChanged = null;
        var seen = new HashSet<Element>(ReferenceEqualityComparer.Instance);
        foreach (var element in Elements(document))
        {
            if (ElementStyle.Of(element) is not { } current)
            {
                continue;
            }

            seen.Add(element);
            if (!_states.TryGetValue(element, out var state))
            {
                state = new State(current);
                _states[element] = state;
                UpdateAnimations(element, state, current.Style, now);
            }
            else if (!ReferenceEquals(current, state.Base) && !ReferenceEquals(current, state.Applied))
            {
                // The style engine computed a new style: the element's own (base) style changed.
                if (!restylePass)
                {
                    UpdateTransitions(element, state, state.Base.Style, current.Style, now);
                }

                state.Base = current;
                UpdateAnimations(element, state, current.Style, now);

                // A style the style engine changed (a state change, a class) may change anything: lay out again.
                changed = true;
                needsLayout = true;
            }

            var previous = state.Applied.Style;
            ElementStyle applied;
            if (state.Transitions.Count == 0 && state.Animations.Count == 0)
            {
                applied = state.Base;
            }
            else
            {
                var style = Sample(element, state, now, ref needsFrames);
                applied = Equals(style, state.Base.Style) ? state.Base : new ElementStyle(style, state.Base.Before, state.Base.After);
            }

            // Always written: RestoreBaseStyles put the base style back before the style engine ran.
            element.StyleData = applied;
            if (!ReferenceEquals(applied, state.Applied))
            {
                state.Applied = applied;
                state.AnimatesInherited = !ReferenceEquals(applied, state.Base) && Interpolation.All.Any(property =>
                    ComputedStyle.IsInherited(property) && !Interpolation.Equal(property, state.Base.Style, applied.Style));
                if (!ReferenceEquals(previous, applied.Style) && !Equals(previous, applied.Style))
                {
                    changed = true;
                    var paintOnly = previous.HasTransform == applied.Style.HasTransform;
                    foreach (var property in Interpolation.All)
                    {
                        if (Interpolation.Equal(property, previous, applied.Style))
                        {
                            continue;
                        }

                        paintOnly &= Interpolation.IsPaintOnly(property);
                        if (ComputedStyle.IsInherited(property) && MarkChildren(element))
                        {
                            needsRestyle = true;
                        }
                    }

                    if (paintOnly)
                    {
                        (paintChanged ??= new(ReferenceEqualityComparer.Instance))[element] = (previous, applied.Style);
                    }
                    else
                    {
                        needsLayout = true;
                    }
                }
            }
        }

        // Elements that left the document cancel their transitions and animations.
        foreach (var (element, state) in _states.Where(pair => !seen.Contains(pair.Key)).ToList())
        {
            foreach (var transition in state.Transitions.Values)
            {
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, transition.Name, 0));
            }

            foreach (var animation in state.Animations.Where(a => a.LastPhase == Phase.Active))
            {
                Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationCancel, animation.Name, 0));
            }

            _states.Remove(element);
        }

        NeedsFrames = needsFrames && _fixedTime is null;
        return changed || needsRestyle
            ? new TimelineUpdate(changed, needsLayout, needsRestyle,
                paintChanged ?? new Dictionary<Element, (ComputedStyle, ComputedStyle)>(ReferenceEqualityComparer.Instance))
            : TimelineUpdate.None;
    }

    private static IEnumerable<Element> Elements(Node node)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is Element element)
            {
                yield return element;
                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }

    private static bool MarkChildren(Element element)
    {
        var any = false;
        foreach (var child in element.ChildNodes)
        {
            if (child is Element childElement)
            {
                childElement.MarkSubtreeStyleDirty();
                any = true;
            }
        }

        return any;
    }

    // CSS Transitions 1, §3: a change of a computed value whose property matches transition-property starts a transition
    // from the old to the new value; a change back to the start of a running transition reverses it, shortened.
    private void UpdateTransitions(Element element, State state, ComputedStyle before, ComputedStyle after, double now)
    {
        var matched = new Dictionary<PropertyId, int>();
        for (var i = 0; i < after.TransitionProperty.Count; i++)
        {
            foreach (var property in Interpolation.Longhands(after.TransitionProperty[i]))
            {
                matched[property] = i;
            }
        }

        foreach (var (property, running) in state.Transitions.Where(pair => !matched.ContainsKey(pair.Key)).ToList())
        {
            state.Transitions.Remove(property);
            Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, running.Name, ElapsedOf(running, now)));
        }

        foreach (var (property, index) in matched)
        {
            var duration = Math.Max(0, Item(after.TransitionDuration, index));
            var delay = Item(after.TransitionDelay, index);
            var easing = Item(after.TransitionTimingFunction, index);
            var name = after.TransitionProperty[index] == "all" ? NameOf(property) : after.TransitionProperty[index];
            if (Interpolation.Equal(property, before, after))
            {
                continue;
            }

            state.Transitions.TryGetValue(property, out var running);
            if (running is not null && Interpolation.Equal(property, running.To, after))
            {
                continue;
            }

            var combined = duration + delay;
            if (running is not null)
            {
                state.Transitions.Remove(property);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, running.Name, ElapsedOf(running, now)));
                if (combined <= 0 || duration <= 0)
                {
                    continue;
                }

                var progress = Progress(running, now);
                var current = Interpolation.Blend(property, running.From, running.To, progress, after);
                Transition next;
                if (Interpolation.Equal(property, running.ReversingAdjustedStart, after))
                {
                    var factor = Math.Clamp(Math.Abs(progress * running.ShorteningFactor + 1 - running.ShorteningFactor), 0, 1);
                    next = new Transition(name, property, current, after, StartTime, delay < 0 ? delay * factor : delay, duration * factor,
                        easing, running.To, factor);
                }
                else
                {
                    next = new Transition(name, property, current, after, StartTime, delay, duration, easing, current, 1);
                }

                state.Transitions[property] = next;
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionRun, name, 0));
            }
            else if (combined > 0 && duration > 0)
            {
                state.Transitions[property] = new Transition(name, property, before, after, StartTime, delay, duration, easing, before, 1);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionRun, name, 0));
            }
        }
    }

    // CSS Animations 1, §4.2: one animation per name of animation-name; an animation whose name stays keeps running with
    // the new parameters, a new name starts one, a removed name cancels it.
    private void UpdateAnimations(Element element, State state, ComputedStyle style, double now)
    {
        var previous = state.Animations;
        var next = new List<CssAnimation>();
        for (var i = 0; i < style.AnimationName.Count; i++)
        {
            if (style.AnimationName[i] is not { } name)
            {
                continue;
            }

            var keyframes = _styleEngine.ResolveKeyframes(element, name);
            if (keyframes.Count == 0)
            {
                continue;
            }

            var paused = Item(style.AnimationPlayState, i) == AnimationPlayState.Paused;
            var animation = previous.FirstOrDefault(a => a.Name == name && !next.Contains(a));
            if (animation is null)
            {
                animation = new CssAnimation(name) { Start = StartTime, Paused = paused, PausedAt = Now };
            }
            else if (paused != animation.Paused)
            {
                if (paused)
                {
                    animation.PausedAt = now;
                }
                else
                {
                    animation.Start += now - animation.PausedAt;
                }

                animation.Paused = paused;
            }

            animation.Keyframes = keyframes;
            animation.Duration = Math.Max(0, Item(style.AnimationDuration, i));
            animation.Delay = Item(style.AnimationDelay, i);
            animation.Iterations = Item(style.AnimationIterationCount, i);
            animation.Easing = Item(style.AnimationTimingFunction, i);
            animation.Direction = Item(style.AnimationDirection, i);
            animation.Fill = Item(style.AnimationFillMode, i);
            next.Add(animation);
        }

        foreach (var removed in previous.Where(a => !next.Contains(a) && a.LastPhase == Phase.Active))
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationCancel, removed.Name, 0));
        }

        state.Animations = next;
    }

    // The element's base style with the animations (in animation-name order, later ones win) and then the transitions
    // (above the animations in the cascade, CSS Cascade 5, 6.1) applied.
    private ComputedStyle Sample(Element element, State state, double now, ref bool needsFrames)
    {
        var style = state.Base.Style;
        foreach (var animation in state.Animations)
        {
            style = Sample(element, animation, state.Base.Style, style, now, ref needsFrames);
        }

        foreach (var (property, transition) in state.Transitions.ToList())
        {
            var local = now - transition.Start - transition.Delay;
            if (!transition.Started && local >= 0)
            {
                transition.Started = true;
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionStart, transition.Name, Math.Max(0, -transition.Delay)));
            }

            if (local >= transition.Duration)
            {
                state.Transitions.Remove(property);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionEnd, transition.Name, transition.Duration));
                continue;
            }

            needsFrames = true;
            style = Interpolation.Blend(property, transition.From, transition.To, Progress(transition, now), style);
        }

        return style;
    }

    private ComputedStyle Sample(Element element, CssAnimation animation, ComputedStyle baseStyle, ComputedStyle style, double now,
        ref bool needsFrames)
    {
        var elapsed = (animation.Paused ? animation.PausedAt : now) - animation.Start;
        var activeDuration = animation.Duration == 0 ? 0 : animation.Duration * animation.Iterations;
        var t = elapsed - animation.Delay;
        var phase = t < 0 ? Phase.Before : t >= activeDuration ? Phase.After : Phase.Active;
        double? activeTime = phase switch
        {
            Phase.Before => animation.Fill is AnimationFillMode.Backwards or AnimationFillMode.Both ? 0 : null,
            Phase.Active => t,
            _ => animation.Fill is AnimationFillMode.Forwards or AnimationFillMode.Both ? activeDuration : null,
        };

        double overall = 0;
        if (activeTime is { } active)
        {
            overall = animation.Duration == 0
                ? phase == Phase.After && !double.IsInfinity(animation.Iterations) ? animation.Iterations : 0
                : active / animation.Duration;
        }

        var iteration = Math.Floor(overall);
        var iterationProgress = overall - iteration;
        if (iterationProgress == 0 && phase == Phase.After && overall != 0)
        {
            iterationProgress = 1;
            iteration--;
        }

        Report(element, animation, phase, iteration, activeDuration);
        if (phase != Phase.After && !animation.Paused)
        {
            needsFrames = true;
        }

        if (activeTime is null)
        {
            return style;
        }

        var reversed = animation.Direction switch
        {
            AnimationDirection.Reverse => true,
            AnimationDirection.Alternate => iteration % 2 == 1,
            AnimationDirection.AlternateReverse => iteration % 2 == 0,
            _ => false,
        };
        var progress = reversed ? 1 - iterationProgress : iterationProgress;
        return Apply(animation, baseStyle, style, progress, phase == Phase.Before);
    }

    private void Report(Element element, CssAnimation animation, Phase phase, double iteration, double activeDuration)
    {
        if (phase == animation.LastPhase && (phase != Phase.Active || iteration <= animation.LastIteration))
        {
            return;
        }

        if (animation.LastPhase == Phase.Before && phase != Phase.Before)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationStart, animation.Name, Math.Max(0, -animation.Delay)));
        }
        else if (phase == Phase.Active && animation.LastPhase == Phase.Active && iteration > animation.LastIteration)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationIteration, animation.Name, iteration * animation.Duration));
        }

        if (phase == Phase.After && animation.LastPhase != Phase.After)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationEnd, animation.Name, activeDuration));
        }

        animation.LastPhase = phase;
        animation.LastIteration = iteration;
    }

    // The keyframes' values at the directed progress: per property its keyframes, with 0% and 100% from the element's own
    // style where the rule has none (CSS Animations 1, §3), the segment's easing applied.
    private static ComputedStyle Apply(CssAnimation animation, ComputedStyle baseStyle, ComputedStyle style, double progress, bool before)
    {
        var properties = animation.Keyframes.SelectMany(k => k.Properties).Where(Interpolation.IsAnimatable).Distinct();
        foreach (var property in properties)
        {
            var frames = new List<(double Offset, ComputedStyle Style, EasingFunction? Easing)>();
            foreach (var keyframe in animation.Keyframes)
            {
                if (keyframe.Properties.Contains(property))
                {
                    frames.Add((keyframe.Offset, keyframe.Style, keyframe.Easing));
                }
            }

            if (frames[0].Offset > 0)
            {
                frames.Insert(0, (0, baseStyle, null));
            }

            if (frames[^1].Offset < 1)
            {
                frames.Add((1, baseStyle, null));
            }

            var index = 0;
            while (index < frames.Count - 2 && frames[index + 1].Offset <= progress)
            {
                index++;
            }

            var (fromOffset, fromStyle, easing) = frames[index];
            var (toOffset, toStyle, _) = frames[index + 1];
            var local = toOffset > fromOffset ? (progress - fromOffset) / (toOffset - fromOffset) : 1;
            var eased = Easing.Apply(easing ?? animation.Easing, local, before);
            style = Interpolation.Blend(property, fromStyle, toStyle, eased, style);
        }

        return style;
    }

    private static double Progress(Transition transition, double now)
    {
        var local = now - transition.Start - transition.Delay;
        return local <= 0 ? 0 : Easing.Apply(transition.Easing, Math.Min(1, local / transition.Duration), before: false);
    }

    private static double ElapsedOf(Transition transition, double now) =>
        Math.Clamp(now - transition.Start - transition.Delay, 0, transition.Duration);

    private static string NameOf(PropertyId property) => Interpolation.NameOf(property);

    // The lists of the longhands repeat to the length of transition-property or animation-name (CSS Animations 1, §4.2).
    private static T Item<T>(IReadOnlyList<T> list, int index) => list[index % list.Count];

    private enum Phase : byte { Before, Active, After }

    private sealed class State(ElementStyle style)
    {
        /// <summary>The style the style engine computed: the element's own, without animations.</summary>
        public ElementStyle Base { get; set; } = style;

        /// <summary>The style last written to the element for layout and paint (Base, or Base with the animated values).</summary>
        public ElementStyle Applied { get; set; } = style;

        /// <summary>Applied differs from Base in an inherited property.</summary>
        public bool AnimatesInherited { get; set; }

        public Dictionary<PropertyId, Transition> Transitions { get; } = [];

        public List<CssAnimation> Animations { get; set; } = [];
    }

    private sealed class Transition(string name, PropertyId property, ComputedStyle from, ComputedStyle to, double start, double delay,
        double duration, EasingFunction easing, ComputedStyle reversingAdjustedStart, double shorteningFactor)
    {
        public string Name { get; } = name;
        public PropertyId Property { get; } = property;
        public ComputedStyle From { get; } = from;
        public ComputedStyle To { get; } = to;
        public double Start { get; } = start;
        public double Delay { get; } = delay;
        public double Duration { get; } = duration;
        public EasingFunction Easing { get; } = easing;
        public ComputedStyle ReversingAdjustedStart { get; } = reversingAdjustedStart;
        public double ShorteningFactor { get; } = shorteningFactor;
        public bool Started { get; set; }
    }

    private sealed class CssAnimation(string name)
    {
        public string Name { get; } = name;
        public double Start { get; set; }
        public bool Paused { get; set; }
        public double PausedAt { get; set; }
        public IReadOnlyList<ComputedKeyframe> Keyframes { get; set; } = [];
        public double Duration { get; set; }
        public double Delay { get; set; }
        public double Iterations { get; set; } = 1;
        public EasingFunction Easing { get; set; } = EasingFunction.Ease;
        public AnimationDirection Direction { get; set; }
        public AnimationFillMode Fill { get; set; }
        public Phase LastPhase { get; set; }
        public double LastIteration { get; set; }
    }
}
