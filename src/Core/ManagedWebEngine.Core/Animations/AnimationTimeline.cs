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
/// Since #1429 it is the document timeline of the Web Animations API too: CSS transitions, CSS animations and script
/// animations (<c>element.animate</c>) are all <see cref="WebAnimation"/>s with a <see cref="KeyframeEffect"/>, on one
/// playback model; per element the effect stack is the element's own style, its CSS animations, its script animations in
/// creation order, then its transitions (their cascade origin is above the animations'). Finished fill animations that
/// later ones replace entirely are removed (Web Animations 1, §5.5).
/// </summary>
internal sealed class AnimationTimeline
{
    private readonly IStyleEngine _styleEngine;
    private readonly Func<double> _clock;
    private readonly double? _fixedTime;
    private readonly Dictionary<Element, State> _states = new(ReferenceEqualityComparer.Instance);
    private readonly List<WebAnimation> _scriptAnimations = [];
    private readonly List<WebAnimation> _orphans = [];
    private bool _updating;

    public AnimationTimeline(IStyleEngine styleEngine, Func<double> clock, double? fixedTime = null)
    {
        _styleEngine = styleEngine;
        _clock = clock;
        _fixedTime = fixedTime;
    }

    /// <summary>Asks for a frame: a script changed an animation (set by the browsing context).</summary>
    public Action? FrameRequested { get; set; }

    public IStyleEngine StyleEngine => _styleEngine;

    /// <summary>The timeline's current time (document.timeline.currentTime).</summary>
    public double Time => Now;

    /// <summary>
    /// The time a pending animation becomes ready at: now, or 0 with a fixed time, so that every animation is sampled that
    /// long after it started.
    /// </summary>
    public double ReadyTime => StartTime;

    /// <summary>The events since the last <see cref="Events"/> clear, in the order they happened.</summary>
    public List<AnimationEvent> Events { get; } = [];

    /// <summary>
    /// True while a transition or an animation is running, so the page needs another frame; false when the page is idle, when
    /// every animation is paused or has ended, and always with a fixed time; true while an animation has notices for the
    /// script (its promises and events follow in the next frame's rendering steps).
    /// </summary>
    public bool NeedsFrames { get; private set; }

    public void RequestFrame()
    {
        if (!_updating)
        {
            FrameRequested?.Invoke();
        }
    }

    /// <summary>An easing's CSS text parsed; <see cref="ArgumentException"/> if it does not parse (the realm's TypeError).</summary>
    public EasingFunction ParseEasing(string text) =>
        text == "linear" ? EasingFunction.Linear
        : _styleEngine.ParseEasing(text) ?? throw new ArgumentException($"'{text}' is not a valid value for easing");

    /// <summary>A script animation joins the timeline's list (the global animation list) when it is played, paused or seeked.</summary>
    public void Attach(WebAnimation animation)
    {
        if (animation is not (CssAnimation or CssTransition) && !_scriptAnimations.Contains(animation))
        {
            _scriptAnimations.Add(animation);
        }

        RequestFrame();
    }

    /// <summary>The animations with notices for the script; the ones of elements that left the document included, once.</summary>
    public List<WebAnimation> TakeAnimationsWithNotices()
    {
        var result = _orphans.Where(a => a.HasNotices).ToList();
        _orphans.Clear();
        result.AddRange(_states.Values.SelectMany(s => s.Animations.Concat<WebAnimation>(s.Transitions.Values)).Where(a => a.HasNotices));
        result.AddRange(_scriptAnimations.Where(a => a.HasNotices));
        return result;
    }

    /// <summary>
    /// getAnimations (#1429): the relevant animations whose target is <paramref name="root"/> (or, with
    /// <paramref name="subtree"/>, an inclusive descendant): CSS transitions, then CSS animations, each in tree order, then
    /// script animations in creation order.
    /// </summary>
    public List<WebAnimation> GetAnimations(Node root, bool subtree)
    {
        bool Includes(Element? target)
        {
            if (target is null)
            {
                return false;
            }

            if (!subtree)
            {
                return ReferenceEquals(target, root);
            }

            for (Node? node = target; node is not null; node = node.ParentNode)
            {
                if (ReferenceEquals(node, root))
                {
                    return true;
                }
            }

            return false;
        }

        var result = new List<WebAnimation>();
        var elements = Elements(root.NodeDocument).Where(e => _states.ContainsKey(e) && Includes(e)).ToList();
        result.AddRange(elements.SelectMany(e => _states[e].Transitions.Values).Where(a => a.IsRelevant));
        result.AddRange(elements.SelectMany(e => _states[e].Animations).Where(a => a.IsRelevant));
        result.AddRange(_scriptAnimations.Where(a => a.IsRelevant && Includes(a.Effect?.Target)).OrderBy(a => a.Sequence));
        return result;
    }

    /// <summary>commitStyles: the effect's animated values at its current time over the target's own style, as CSS text.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> CommitStyles(WebAnimation animation, Element target)
    {
        var baseStyle = _states.TryGetValue(target, out var state) ? state.Base.Style : ElementStyle.Of(target)!.Style;
        var effect = animation.Effect!;
        var style = effect.Apply(target, baseStyle, baseStyle, effect.Sample());
        return [.. effect.Properties(target, baseStyle).Select(p => new KeyValuePair<string, string>(Interpolation.NameOf(p), KeyframeEffect.CssText(p, style)))];
    }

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
        _updating = true;
        try
        {
            return UpdateAnimations(document, restylePass);
        }
        finally
        {
            _updating = false;
        }
    }

    private TimelineUpdate UpdateAnimations(Document document, bool restylePass)
    {
        var now = Now;
        // The script animations' pending tasks run and their finished state follows the time; idle ones leave the list.
        foreach (var animation in _scriptAnimations.ToList())
        {
            animation.Tick(ReadyTime);
            if (animation.PlayState == "idle" && !animation.HasNotices)
            {
                _scriptAnimations.Remove(animation);
            }
        }

        RemoveReplacedAnimations();
        var scripted = new Dictionary<Element, List<WebAnimation>>(ReferenceEqualityComparer.Instance);
        foreach (var animation in _scriptAnimations.OrderBy(a => a.Sequence))
        {
            if (animation.Effect?.Target is { } target && animation.ReplaceState != "removed")
            {
                (scripted.TryGetValue(target, out var list) ? list : scripted[target] = []).Add(animation);
            }
        }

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
            scripted.TryGetValue(element, out var scripts);
            if (state.Transitions.Count == 0 && state.Animations.Count == 0 && scripts is null)
            {
                applied = state.Base;
            }
            else
            {
                var style = Sample(element, state, scripts, ref needsFrames);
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
                transition.Cancel();
                Orphan(transition);
            }

            foreach (var animation in state.Animations)
            {
                if (animation.LastPhase == EffectPhase.Active)
                {
                    Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationCancel, animation.Name, 0));
                }

                animation.Cancel();
                Orphan(animation);
            }

            _states.Remove(element);
        }

        needsFrames |= _scriptAnimations.Any(a => a.Running);
        NeedsFrames = (needsFrames && _fixedTime is null) || _scriptAnimations.Any(a => a.HasNotices)
            || _orphans.Any(a => a.HasNotices) || _states.Values.Any(s => s.Animations.Any(a => a.HasNotices) || s.Transitions.Values.Any(t => t.HasNotices));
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
            Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, running.Name, ElapsedOf(running)));
            running.Cancel();
            Orphan(running);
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
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, running.Name, ElapsedOf(running)));
                var progress = running.Effect?.Sample().Progress ?? 0;
                running.Cancel();
                Orphan(running);
                if (combined <= 0 || duration <= 0)
                {
                    continue;
                }

                var current = Interpolation.Blend(property, running.From, running.To, progress, after);
                CssTransition next;
                if (Interpolation.Equal(property, running.ReversingAdjustedStart, after))
                {
                    var factor = Math.Clamp(Math.Abs(progress * running.ShorteningFactor + 1 - running.ShorteningFactor), 0, 1);
                    next = new CssTransition(this, element, name, property, current, after, delay < 0 ? delay * factor : delay, duration * factor,
                        easing, running.To, factor);
                }
                else
                {
                    next = new CssTransition(this, element, name, property, current, after, delay, duration, easing, current, 1);
                }

                state.Transitions[property] = next;
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionRun, name, 0));
            }
            else if (combined > 0 && duration > 0)
            {
                state.Transitions[property] = new CssTransition(this, element, name, property, before, after, delay, duration, easing, before, 1);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionRun, name, 0));
            }
        }
    }

    // CSS Animations 1, §4.2: one animation per name of animation-name; an animation whose name stays keeps running with
    // the new parameters, a new name starts one, a removed name cancels it. Once a script played or paused a CSS animation,
    // its animation-play-state no longer applies (CSS Animations 2, §4.2).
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
            var created = animation is null;
            animation ??= new CssAnimation(this, element, name);
            var effect = animation.Effect!;
            effect.SetComputedKeyframes(keyframes);
            effect.KeyframeEasing = Item(style.AnimationTimingFunction, i);
            effect.Timing.Duration = Math.Max(0, Item(style.AnimationDuration, i));
            effect.Timing.Delay = Item(style.AnimationDelay, i);
            effect.Timing.Iterations = Item(style.AnimationIterationCount, i);
            effect.Timing.Direction = Item(style.AnimationDirection, i);
            effect.Timing.Fill = Item(style.AnimationFillMode, i);
            if (created)
            {
                if (paused)
                {
                    animation.Pause();
                }
                else
                {
                    animation.Play();
                }
            }
            else if (!animation.PlayStateOverridden && animation.PlayState != "idle")
            {
                var isPaused = animation.PlayState == "paused";
                if (paused && !isPaused)
                {
                    animation.Pause();
                }
                else if (!paused && isPaused)
                {
                    animation.Play(autoRewind: false);
                }
            }

            next.Add(animation);
        }

        foreach (var removed in previous.Where(a => !next.Contains(a)))
        {
            if (removed.LastPhase == EffectPhase.Active)
            {
                Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationCancel, removed.Name, 0));
            }

            removed.Cancel();
            Orphan(removed);
        }

        state.Animations = next;
    }

    // The element's effect stack: its own style, then its CSS animations (in animation-name order, later ones win), then its
    // script animations (in creation order), then the transitions (above the animations in the cascade, CSS Cascade 5, 6.1).
    private ComputedStyle Sample(Element element, State state, List<WebAnimation>? scripts, ref bool needsFrames)
    {
        var style = state.Base.Style;
        foreach (var animation in state.Animations)
        {
            animation.Tick(ReadyTime);
            var effect = animation.Effect!;
            var sample = effect.Sample();
            Report(element, animation, sample.Phase, sample.CurrentIteration ?? 0, effect.Timing.ActiveDuration);
            needsFrames |= animation.Running;
            style = effect.Apply(element, state.Base.Style, style, sample);
        }

        foreach (var animation in scripts ?? [])
        {
            style = animation.Effect!.Apply(element, state.Base.Style, style, animation.Effect.Sample());
        }

        foreach (var (property, transition) in state.Transitions.ToList())
        {
            transition.Tick(ReadyTime);
            var sample = transition.Effect!.Sample();
            if (sample.LocalTime is null)
            {
                // Cancelled by a script: the transition is gone.
                state.Transitions.Remove(property);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionCancel, transition.Name, 0));
                Orphan(transition);
                continue;
            }

            if (!transition.Started && sample.Phase != EffectPhase.Before)
            {
                transition.Started = true;
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionStart, transition.Name, Math.Max(0, -transition.Delay)));
            }

            if (sample.Phase == EffectPhase.After && transition.EffectivePlaybackRate >= 0)
            {
                state.Transitions.Remove(property);
                Events.Add(new AnimationEvent(element, AnimationEventKind.TransitionEnd, transition.Name, transition.Duration));
                Orphan(transition);
                continue;
            }

            needsFrames |= transition.Running;
            style = transition.Effect.Apply(element, state.Base.Style, style, sample);
        }

        return style;
    }

    private void Report(Element element, CssAnimation animation, EffectPhase phase, double iteration, double activeDuration)
    {
        if (phase == animation.LastPhase && (phase != EffectPhase.Active || iteration <= animation.LastIteration))
        {
            return;
        }

        if (animation.LastPhase == EffectPhase.Before && phase != EffectPhase.Before)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationStart, animation.Name, Math.Max(0, -animation.Effect!.Timing.Delay)));
        }
        else if (phase == EffectPhase.Active && animation.LastPhase == EffectPhase.Active && iteration > animation.LastIteration)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationIteration, animation.Name, iteration * animation.Effect!.Timing.IterationDuration));
        }

        if (phase == EffectPhase.After && animation.LastPhase != EffectPhase.After)
        {
            Events.Add(new AnimationEvent(element, AnimationEventKind.AnimationEnd, animation.Name, activeDuration));
        }

        animation.LastPhase = phase;
        animation.LastIteration = iteration;
    }

    // Web Animations 1, §5.5: a finished script animation that fills forwards is removed when, for each property it animates
    // on its target, a later replaceable animation animates the same property of the same target.
    private void RemoveReplacedAnimations()
    {
        var covered = new Dictionary<Element, HashSet<PropertyId>>(ReferenceEqualityComparer.Instance);
        foreach (var animation in _scriptAnimations.OrderByDescending(a => a.Sequence))
        {
            if (animation.ReplaceState == "removed" || animation.PlayState != "finished" || animation.Effect is not { Target: { } target } effect
                || effect.Sample().ActiveTime is null || ElementStyle.Of(target) is null)
            {
                continue;
            }

            var baseStyle = _states.TryGetValue(target, out var state) ? state.Base.Style : ElementStyle.Of(target)!.Style;
            var properties = effect.Properties(target, baseStyle).ToList();
            if (!covered.TryGetValue(target, out var set))
            {
                covered[target] = set = [];
            }

            if (animation.ReplaceState == "active" && properties.Count > 0 && properties.All(set.Contains))
            {
                animation.Remove();
                continue;
            }

            set.UnionWith(properties);
        }
    }

    // An animation that left the timeline keeps its notices for the script until the next rendering update; one without is let go.
    private void Orphan(WebAnimation animation)
    {
        if (animation.HasNotices)
        {
            _orphans.Add(animation);
        }
    }

    private static double ElapsedOf(CssTransition transition) =>
        Math.Clamp((transition.CurrentTime ?? 0) - transition.Delay, 0, transition.Duration);

    private static string NameOf(PropertyId property) => Interpolation.NameOf(property);

    // The lists of the longhands repeat to the length of transition-property or animation-name (CSS Animations 1, §4.2).
    private static T Item<T>(IReadOnlyList<T> list, int index) => list[index % list.Count];

    private sealed class State(ElementStyle style)
    {
        /// <summary>The style the style engine computed: the element's own, without animations.</summary>
        public ElementStyle Base { get; set; } = style;

        /// <summary>The style last written to the element for layout and paint (Base, or Base with the animated values).</summary>
        public ElementStyle Applied { get; set; } = style;

        /// <summary>Applied differs from Base in an inherited property.</summary>
        public bool AnimatesInherited { get; set; }

        public Dictionary<PropertyId, CssTransition> Transitions { get; } = [];

        public List<CssAnimation> Animations { get; set; } = [];
    }
}

/// <summary>
/// A CSS transition as an animation (CSS Transitions 2, CSSTransition): a keyframe effect from the old to the new value of
/// one property, the transition's delay and duration, its timing function as the effect's easing, filling backwards during
/// the delay. It starts at once (no pending play).
/// </summary>
internal sealed class CssTransition : WebAnimation
{
    public CssTransition(AnimationTimeline timeline, Element target, string name, PropertyId property, ComputedStyle from, ComputedStyle to,
        double delay, double duration, EasingFunction easing, ComputedStyle reversingAdjustedStart, double shorteningFactor)
        : base(timeline, new KeyframeEffect(timeline))
    {
        TransitionName = name;
        From = from;
        To = to;
        ReversingAdjustedStart = reversingAdjustedStart;
        ShorteningFactor = shorteningFactor;
        var effect = Effect!;
        effect.Target = target;
        effect.Timing.Delay = delay;
        effect.Timing.Duration = duration;
        effect.Timing.Fill = AnimationFillMode.Backwards;
        effect.Timing.Easing = easing;
        effect.SetComputedKeyframes([new ComputedKeyframe(0, from, new HashSet<PropertyId> { property }, null),
            new ComputedKeyframe(1, to, new HashSet<PropertyId> { property }, null)]);
        effect.KeyframeEasing = EasingFunction.Linear;
        StartTime = timeline.ReadyTime;
    }

    public override string Kind => "CSSTransition";

    public override string Name => TransitionName;

    public string TransitionName { get; }

    public ComputedStyle From { get; }

    public ComputedStyle To { get; }

    public ComputedStyle ReversingAdjustedStart { get; }

    public double ShorteningFactor { get; }

    public double Delay => Effect!.Timing.Delay;

    public double Duration => Effect!.Timing.IterationDuration;

    public bool Started { get; set; }
}

/// <summary>A CSS animation as an animation (CSS Animations 2, CSSAnimation): its @keyframes and animation-* longhands.</summary>
internal sealed class CssAnimation : WebAnimation
{
    public CssAnimation(AnimationTimeline timeline, Element target, string name) : base(timeline, new KeyframeEffect(timeline))
    {
        AnimationName = name;
        Effect!.Target = target;
    }

    public override string Kind => "CSSAnimation";

    public override string Name => AnimationName;

    public string AnimationName { get; }

    public EffectPhase LastPhase { get; set; }

    public double LastIteration { get; set; }
}
