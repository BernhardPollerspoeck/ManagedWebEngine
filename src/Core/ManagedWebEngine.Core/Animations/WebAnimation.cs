using System.Globalization;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core.Animations;

/// <summary>The phase of an animation effect (Web Animations 1, §4.6.3).</summary>
internal enum EffectPhase : byte { Before, Active, After }

/// <summary>How an effect's value combines with the underlying value (Web Animations 1, §4.7.3).</summary>
internal enum CompositeMode : byte { Replace, Add, Accumulate }

/// <summary>
/// An effect's timing at one local time: its phase, active time, the transformed progress (eased, directed) and the current
/// iteration; null where unresolved (Web Animations 1, §4.6 to §4.9).
/// </summary>
internal readonly record struct EffectSample(EffectPhase Phase, double? LocalTime, double? ActiveTime, double? Progress, double? CurrentIteration,
    bool Before);

/// <summary>The timing of an animation effect (Web Animations 1, EffectTiming), times in ms; fill null is "auto".</summary>
internal sealed class EffectTiming
{
    public double Delay { get; set; }

    public double EndDelay { get; set; }

    public AnimationFillMode? Fill { get; set; }

    public double IterationStart { get; set; }

    public double Iterations { get; set; } = 1;

    /// <summary>The iteration duration; null is "auto" (0 for a keyframe effect).</summary>
    public double? Duration { get; set; }

    public AnimationDirection Direction { get; set; }

    public EasingFunction Easing { get; set; } = EasingFunction.Linear;

    public string EasingText { get; set; } = "linear";

    public double IterationDuration => Duration ?? 0;

    public double ActiveDuration => IterationDuration == 0 || Iterations == 0 ? 0 : IterationDuration * Iterations;

    public double EndTime => Math.Max(Delay + ActiveDuration + EndDelay, 0);

    /// <summary>
    /// The calculations of Web Animations 1, §4.6 to §4.9 at <paramref name="localTime"/>; <paramref name="backwards"/> is
    /// the animation direction (a negative playback rate).
    /// </summary>
    public EffectSample Sample(double? localTime, bool backwards)
    {
        if (localTime is not { } local)
        {
            return new EffectSample(EffectPhase.Before, null, null, null, null, false);
        }

        var activeDuration = ActiveDuration;
        var endTime = EndTime;
        var beforeBoundary = Math.Max(Math.Min(Delay, endTime), 0);
        var afterBoundary = Math.Max(Math.Min(Delay + activeDuration, endTime), 0);
        var phase = local < beforeBoundary || (backwards && local == beforeBoundary) ? EffectPhase.Before
            : local > afterBoundary || (!backwards && local == afterBoundary) ? EffectPhase.After
            : EffectPhase.Active;
        var fill = Fill ?? AnimationFillMode.None;
        double? activeTime = phase switch
        {
            EffectPhase.Before => fill is AnimationFillMode.Backwards or AnimationFillMode.Both ? Math.Max(local - Delay, 0) : null,
            EffectPhase.Active => local - Delay,
            _ => fill is AnimationFillMode.Forwards or AnimationFillMode.Both ? Math.Max(Math.Min(local - Delay, activeDuration), 0) : null,
        };
        if (activeTime is not { } active)
        {
            return new EffectSample(phase, local, null, null, null, false);
        }

        var duration = IterationDuration;
        var overall = duration == 0
            ? phase == EffectPhase.Before ? IterationStart : IterationStart + Iterations
            : IterationStart + active / duration;
        var simple = double.IsInfinity(overall) ? IterationStart % 1 : overall % 1;
        if (simple == 0 && phase is EffectPhase.Active or EffectPhase.After && active == activeDuration && Iterations != 0 && overall != 0)
        {
            simple = 1;
        }

        double iteration = phase == EffectPhase.After && double.IsInfinity(Iterations) ? double.PositiveInfinity
            : simple == 1 ? Math.Floor(overall) - 1
            : Math.Floor(overall);
        var forwards = Direction switch
        {
            AnimationDirection.Reverse => false,
            AnimationDirection.Alternate => double.IsInfinity(iteration) || iteration % 2 == 0,
            AnimationDirection.AlternateReverse => !double.IsInfinity(iteration) && iteration % 2 != 0,
            _ => true,
        };
        var directed = forwards ? simple : 1 - simple;
        var before = (phase == EffectPhase.Before && forwards) || (phase == EffectPhase.After && !forwards);
        return new EffectSample(phase, local, active, Css2Easing(directed, before), iteration, before);
    }

    private double Css2Easing(double progress, bool before) => Animations.Easing.Apply(Easing, progress, before);

    public ScriptEffectTiming ToScript() => new(Delay, EndDelay, FillText(Fill), IterationStart, Iterations, Duration, DirectionText(Direction), EasingText);

    public static string FillText(AnimationFillMode? fill) => fill switch
    {
        AnimationFillMode.None => "none",
        AnimationFillMode.Forwards => "forwards",
        AnimationFillMode.Backwards => "backwards",
        AnimationFillMode.Both => "both",
        _ => "auto",
    };

    public static string DirectionText(AnimationDirection direction) => direction switch
    {
        AnimationDirection.Reverse => "reverse",
        AnimationDirection.Alternate => "alternate",
        AnimationDirection.AlternateReverse => "alternate-reverse",
        _ => "normal",
    };
}

/// <summary>
/// A keyframe effect (Web Animations 1, §5.3): a target element, the timing, and keyframes. A CSS animation's keyframes come
/// computed from its @keyframes rule; a script's are CSS text, computed against the target's own style when sampled.
/// </summary>
internal sealed class KeyframeEffect(AnimationTimeline timeline) : IScriptAnimationEffect
{
    private IReadOnlyList<ScriptKeyframe>? _source;
    private IReadOnlyList<ComputedKeyframe> _keyframes = [];
    private IReadOnlyList<CompositeMode?> _composites = [];
    private ComputedStyle? _computedFor;
    private Element? _target;

    /// <summary>The animation the effect belongs to, if any.</summary>
    public WebAnimation? Animation { get; set; }

    public Element? Target
    {
        get => _target;
        set
        {
            _target = value;
            _computedFor = null;
            timeline.RequestFrame();
        }
    }

    public EffectTiming Timing { get; } = new();

    public CompositeMode Composite { get; set; }

    public bool IterationAccumulate { get; set; }

    /// <summary>
    /// The easing between keyframes that set none: a CSS animation's animation-timing-function, linear for a script's.
    /// </summary>
    public EasingFunction KeyframeEasing { get; set; } = EasingFunction.Linear;

    /// <summary>True for a CSS animation's effect: missing 0% and 100% keyframes take the element's own style.</summary>
    public bool FromCss { get; private set; }

    /// <summary>A CSS animation's computed keyframes.</summary>
    public void SetComputedKeyframes(IReadOnlyList<ComputedKeyframe> keyframes)
    {
        _keyframes = keyframes;
        _composites = [];
        _source = null;
        FromCss = true;
    }

    /// <summary>The time of the effect when sampled now: its animation's current time.</summary>
    public EffectSample Sample() =>
        Timing.Sample(Animation?.CurrentTime, Animation is { } animation && animation.EffectivePlaybackRate < 0);

    /// <summary>The properties the effect animates (for the removal of replaced animations).</summary>
    public IEnumerable<PropertyId> Properties(Element element, ComputedStyle baseStyle) =>
        KeyframesFor(element, baseStyle).SelectMany(k => k.Properties).Where(Interpolation.IsAnimatable).Distinct();

    /// <summary>
    /// The keyframes' values at the sample over <paramref name="underlying"/>: per property its keyframes, missing 0% and 100%
    /// from the underlying value (from the element's own style for CSS), the segment's easing applied, composited.
    /// </summary>
    public ComputedStyle Apply(Element element, ComputedStyle baseStyle, ComputedStyle underlying, EffectSample sample)
    {
        if (sample.Progress is not { } progress)
        {
            return underlying;
        }

        var keyframes = KeyframesFor(element, baseStyle);
        var style = underlying;
        foreach (var property in keyframes.SelectMany(k => k.Properties).Where(Interpolation.IsAnimatable).Distinct())
        {
            var frames = new List<(double Offset, ComputedStyle Style, EasingFunction? Easing)>();
            for (var i = 0; i < keyframes.Count; i++)
            {
                var keyframe = keyframes[i];
                if (!keyframe.Properties.Contains(property))
                {
                    continue;
                }

                var composite = (i < _composites.Count ? _composites[i] : null) ?? Composite;
                var value = composite == CompositeMode.Replace ? keyframe.Style : Interpolation.Add(property, underlying, keyframe.Style, keyframe.Style);
                frames.Add((keyframe.Offset, value, keyframe.Easing));
            }

            var neutral = FromCss ? baseStyle : underlying;
            if (frames[0].Offset > 0)
            {
                frames.Insert(0, (0, neutral, null));
            }

            if (frames[^1].Offset < 1)
            {
                frames.Add((1, neutral, null));
            }

            var index = 0;
            if (frames.Count > 2)
            {
                while (index < frames.Count - 2 && frames[index + 1].Offset <= progress)
                {
                    index++;
                }

                // Past the last keyframe or before the first: the last (first) segment, extrapolated.
                if (progress >= 1)
                {
                    index = frames.FindLastIndex(f => f.Offset < 1) is var last and >= 0 ? Math.Min(last, frames.Count - 2) : frames.Count - 2;
                }
            }

            var (fromOffset, fromStyle, easing) = frames[index];
            var (toOffset, toStyle, _) = frames[index + 1];
            var local = toOffset > fromOffset ? (progress - fromOffset) / (toOffset - fromOffset) : 1;
            var eased = Animations.Easing.Apply(easing ?? KeyframeEasing, local, sample.Before);
            var result = Interpolation.Blend(property, fromStyle, toStyle, eased, style);
            if (IterationAccumulate && sample.CurrentIteration is { } iteration && iteration > 0 && !double.IsInfinity(iteration))
            {
                // The final keyframe's value accumulated once per finished iteration (Web Animations 1, §5.4.5).
                var end = frames[^1].Style;
                result = Interpolation.Blend(property, result, Interpolation.Add(property, result, end, result), iteration, result);
            }

            style = result;
        }

        return style;
    }

    private IReadOnlyList<ComputedKeyframe> KeyframesFor(Element element, ComputedStyle baseStyle)
    {
        if (_source is null || ReferenceEquals(_computedFor, baseStyle))
        {
            return _keyframes;
        }

        var offsets = ComputedOffsets(_source);
        var entries = new List<(float, string)>(_source.Count);
        for (var i = 0; i < _source.Count; i++)
        {
            var text = string.Join(';', _source[i].Values.Select(v => $"{v.Key}:{v.Value}"));
            if (_source[i].Easing != "linear")
            {
                text += $";animation-timing-function:{_source[i].Easing}";
            }

            entries.Add(((float)offsets[i], text));
        }

        _keyframes = timeline.StyleEngine.ComputeKeyframes(element, entries);
        _computedFor = baseStyle;
        return _keyframes;
    }

    /// <summary>The computed keyframe offsets: missing first and last are 0 and 1, missing ones between spaced evenly.</summary>
    private static double[] ComputedOffsets(IReadOnlyList<ScriptKeyframe> keyframes)
    {
        var offsets = keyframes.Select(k => k.Offset ?? k.ComputedOffset).ToArray();
        if (offsets.Length == 0)
        {
            return offsets;
        }

        if (double.IsNaN(offsets[^1]))
        {
            offsets[^1] = 1;
        }

        if (offsets.Length > 1 && double.IsNaN(offsets[0]))
        {
            offsets[0] = 0;
        }

        var previous = 0;
        for (var i = 1; i < offsets.Length; i++)
        {
            if (double.IsNaN(offsets[i]))
            {
                continue;
            }

            for (var j = previous + 1; j < i; j++)
            {
                offsets[j] = offsets[previous] + (offsets[i] - offsets[previous]) * (j - previous) / (i - previous);
            }

            previous = i;
        }

        return offsets;
    }

    ScriptEffectTiming IScriptAnimationEffect.Timing
    {
        get => Timing.ToScript();
        set
        {
            var easing = timeline.ParseEasing(value.Easing);
            Timing.Delay = value.Delay;
            Timing.EndDelay = value.EndDelay;
            Timing.Fill = value.Fill switch
            {
                "none" => AnimationFillMode.None,
                "forwards" => AnimationFillMode.Forwards,
                "backwards" => AnimationFillMode.Backwards,
                "both" => AnimationFillMode.Both,
                _ => null,
            };
            Timing.IterationStart = value.IterationStart;
            Timing.Iterations = value.Iterations;
            Timing.Duration = value.Duration;
            Timing.Direction = value.Direction switch
            {
                "reverse" => AnimationDirection.Reverse,
                "alternate" => AnimationDirection.Alternate,
                "alternate-reverse" => AnimationDirection.AlternateReverse,
                _ => AnimationDirection.Normal,
            };
            Timing.Easing = easing;
            Timing.EasingText = value.Easing;
            Animation?.EffectTimingChanged();
            timeline.RequestFrame();
        }
    }

    ScriptComputedTiming IScriptAnimationEffect.ComputedTiming
    {
        get
        {
            var sample = Sample();
            return new ScriptComputedTiming(Timing.EndTime, Timing.ActiveDuration, sample.LocalTime, sample.Progress, sample.CurrentIteration);
        }
    }

    string IScriptAnimationEffect.Composite
    {
        get => CompositeText(Composite);
        set
        {
            Composite = ParseComposite(value) ?? CompositeMode.Replace;
            timeline.RequestFrame();
        }
    }

    string IScriptAnimationEffect.IterationComposite
    {
        get => IterationAccumulate ? "accumulate" : "replace";
        set
        {
            IterationAccumulate = value == "accumulate";
            timeline.RequestFrame();
        }
    }

    IReadOnlyList<ScriptKeyframe> IScriptAnimationEffect.GetKeyframes()
    {
        if (_source is not null)
        {
            var offsets = ComputedOffsets(_source);
            return [.. _source.Select((k, i) => k with { ComputedOffset = offsets[i] })];
        }

        // A CSS animation's keyframes: the declared properties with their computed values.
        return [.. _keyframes.Select(k => new ScriptKeyframe(k.Offset, "linear", "auto",
            [.. k.Properties.Where(Interpolation.IsAnimatable).Select(p => new KeyValuePair<string, string>(Interpolation.NameOf(p), CssText(p, k.Style)))])
            { ComputedOffset = k.Offset })];
    }

    void IScriptAnimationEffect.SetKeyframes(IReadOnlyList<ScriptKeyframe> keyframes)
    {
        foreach (var keyframe in keyframes)
        {
            _ = timeline.ParseEasing(keyframe.Easing);
        }

        _source = keyframes;
        _composites = [.. keyframes.Select(k => ParseComposite(k.Composite))];
        _computedFor = null;
        FromCss = false;
        timeline.RequestFrame();
    }

    private static CompositeMode? ParseComposite(string text) => text switch
    {
        "replace" => CompositeMode.Replace,
        "add" => CompositeMode.Add,
        "accumulate" => CompositeMode.Accumulate,
        _ => null,
    };

    private static string CompositeText(CompositeMode mode) => mode switch
    {
        CompositeMode.Add => "add",
        CompositeMode.Accumulate => "accumulate",
        _ => "replace",
    };

    /// <summary>A computed value of an animatable property as CSS text (as getComputedStyle serializes it).</summary>
    public static string CssText(PropertyId property, ComputedStyle style)
    {
        var name = Interpolation.NameOf(property);
        var info = Array.Find(InspectorData.ComputedProperties, p => InspectorData.Kebab(p.Name) == name);
        return info?.GetValue(style) switch
        {
            null when info is null => string.Empty,
            float number when property is PropertyId.Opacity or PropertyId.FlexGrow or PropertyId.FlexShrink => Number(number),
            IReadOnlyList<TransformFunction> { Count: 0 } => "none",
            IReadOnlyList<TransformFunction> functions => string.Join(' ', functions.Select(Function)),
            TranslateTransform t => $"{Length(t.X)} {Length(t.Y)}" + (t.Z != 0 ? $" {Number(t.Z)}px" : string.Empty),
            ScaleTransform t => $"{Number(t.X)} {Number(t.Y)}" + (t.Z != 1 ? $" {Number(t.Z)}" : string.Empty),
            RotateTransform t => t is { AxisX: 0, AxisY: 0, AxisZ: 1 } ? $"{Number(t.Degrees)}deg" : $"{Number(t.AxisX)} {Number(t.AxisY)} {Number(t.AxisZ)} {Number(t.Degrees)}deg",
            var value => InspectorData.ComputedText(value),
        };
    }

    // A transform function as CSS text (CSS Transforms 1 and 2).
    private static string Function(TransformFunction function) => function switch
    {
        TranslateTransform t => t.Z != 0 ? $"translate3d({Length(t.X)}, {Length(t.Y)}, {Number(t.Z)}px)" : $"translate({Length(t.X)}, {Length(t.Y)})",
        ScaleTransform t => t.Z != 1 ? $"scale3d({Number(t.X)}, {Number(t.Y)}, {Number(t.Z)})" : $"scale({Number(t.X)}, {Number(t.Y)})",
        RotateTransform t => t is { AxisX: 0, AxisY: 0, AxisZ: 1 } ? $"rotate({Number(t.Degrees)}deg)"
            : $"rotate3d({Number(t.AxisX)}, {Number(t.AxisY)}, {Number(t.AxisZ)}, {Number(t.Degrees)}deg)",
        SkewTransform t => $"skew({Number(t.XDegrees)}deg, {Number(t.YDegrees)}deg)",
        MatrixTransform t => $"matrix({Number(t.A)}, {Number(t.B)}, {Number(t.C)}, {Number(t.D)}, {Number(t.E)}, {Number(t.F)})",
        Matrix3DTransform t => $"matrix3d({string.Join(", ", t.Values.Select(Number))})",
        PerspectiveTransform t => t.Distance is { } d ? $"perspective({Number(d)}px)" : "perspective(none)",
        _ => string.Empty,
    };

    private static string Length(LengthPercentage length) => InspectorData.ComputedText(length);

    private static string Number(float value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}

/// <summary>
/// An animation (Web Animations 1, §4.4): the playback model of an effect on the document's timeline (start time, hold
/// time, playback rate, pending play and pause tasks, the finished state). Script animations, CSS animations and CSS
/// transitions all run on it. The changes the script's promises and events follow are collected as notices
/// (<see cref="IScriptAnimation.TakeNotices"/>) while the realm listens.
/// </summary>
internal class WebAnimation : IScriptAnimation
{
    private static long s_sequence;
    private readonly List<string> _notices = [];
    private KeyframeEffect? _effect;
    private double? _startTime;
    private double? _holdTime;
    private double? _pendingRate;
    private double? _previousCurrentTime;
    private double _rate = 1;
    private PendingTask _pending;
    private bool _finishNotified;
    private bool _finishCheckQueued;

    public WebAnimation(AnimationTimeline timeline, KeyframeEffect? effect)
    {
        Timeline = timeline;
        Effect = effect;
    }

    private enum PendingTask : byte { None, Play, Pause }

    public AnimationTimeline Timeline { get; }

    /// <summary>The creation order: the composite order of script animations.</summary>
    public long Sequence { get; } = Interlocked.Increment(ref s_sequence);

    public virtual string Kind => "Animation";

    public virtual string Name => string.Empty;

    public KeyframeEffect? Effect
    {
        get => _effect;
        set
        {
            if (ReferenceEquals(value, _effect))
            {
                return;
            }

            if (value?.Animation is { } other)
            {
                other._effect = null;
            }

            _effect?.Animation = null;
            _effect = value;
            _effect?.Animation = this;
            UpdateFinishedState(didSeek: false, synchronous: false);
            Timeline.RequestFrame();
        }
    }

    /// <summary>"active", "removed" or "persisted".</summary>
    public string ReplaceState { get; set; } = "active";

    /// <summary>A script called a playback method: a CSS animation's animation-play-state no longer applies (CSS Animations 2, §4.2).</summary>
    public bool PlayStateOverridden { get; private set; }

    public ScriptCallback? Listener { get; set; }

    public double EffectivePlaybackRate => _pendingRate ?? _rate;

    public bool Pending => _pending != PendingTask.None;

    public bool HasNotices => _notices.Count > 0;

    private double EffectEnd => _effect?.Timing.EndTime ?? 0;

    public double? StartTime
    {
        get => _startTime;
        set
        {
            var previous = CurrentTime;
            ApplyPendingRate();
            _startTime = value;
            if (value is not null)
            {
                _holdTime = _rate != 0 ? null : previous;
            }
            else
            {
                _holdTime = previous;
            }

            if (_pending != PendingTask.None)
            {
                _pending = PendingTask.None;
                Notice("ready");
            }

            UpdateFinishedState(didSeek: true, synchronous: false);
            Timeline.Attach(this);
        }
    }

    public double? CurrentTime
    {
        get => _holdTime ?? (_startTime is { } start ? (Timeline.Time - start) * _rate : null);
        set
        {
            if (value is not { } seek)
            {
                if (CurrentTime is not null)
                {
                    throw new ArgumentException("The current time cannot be set to null.");
                }

                return;
            }

            SetCurrentTimeSilently(seek);
            if (_pending == PendingTask.Pause)
            {
                _holdTime = seek;
                ApplyPendingRate();
                _startTime = null;
                _pending = PendingTask.None;
                Notice("ready");
            }

            UpdateFinishedState(didSeek: true, synchronous: false);
            Timeline.Attach(this);
        }
    }

    public double PlaybackRate
    {
        get => _rate;
        set
        {
            _pendingRate = null;
            var previous = CurrentTime;
            _rate = value;
            if (previous is not null)
            {
                CurrentTime = previous;
            }

            Timeline.RequestFrame();
        }
    }

    public string PlayState
    {
        get
        {
            var current = CurrentTime;
            if (current is null && _startTime is null && _pending == PendingTask.None)
            {
                return "idle";
            }

            if (_pending == PendingTask.Pause || (_startTime is null && _pending != PendingTask.Play))
            {
                return "paused";
            }

            if (current is { } time && ((EffectivePlaybackRate > 0 && time >= EffectEnd) || (EffectivePlaybackRate < 0 && time <= 0)))
            {
                return "finished";
            }

            return "running";
        }
    }

    /// <summary>True while the animation's time moves: it needs frames.</summary>
    public bool Running => Pending || (PlayState == "running" && _effect is not null);

    /// <summary>The effect is current or in effect (Web Animations 1, §4.6.1): getAnimations returns it.</summary>
    public bool IsRelevant
    {
        get
        {
            if (_effect is null || ReplaceState == "removed")
            {
                return false;
            }

            var sample = _effect.Sample();
            if (sample.ActiveTime is not null)
            {
                return true;
            }

            return sample.LocalTime is not null && ((sample.Phase == EffectPhase.Before && EffectivePlaybackRate >= 0)
                || (sample.Phase == EffectPhase.After && EffectivePlaybackRate < 0));
        }
    }

    public void Play(bool autoRewind = true)
    {
        var abortedPause = _pending == PendingTask.Pause;
        var hasPendingReady = false;
        double? seek = null;
        var rate = EffectivePlaybackRate;
        var current = CurrentTime;
        if (rate > 0 && autoRewind && (current is null || current < 0 || current >= EffectEnd))
        {
            seek = 0;
        }
        else if (rate < 0 && autoRewind && (current is null || current <= 0 || current > EffectEnd))
        {
            if (double.IsPositiveInfinity(EffectEnd))
            {
                throw new InvalidOperationException("Cannot play reversed Animation with infinite target effect end.");
            }

            seek = EffectEnd;
        }
        else if (rate == 0 && current is null)
        {
            seek = 0;
        }

        if (seek is not null)
        {
            _startTime = null;
            _holdTime = seek;
        }
        else if (_holdTime is not null)
        {
            _startTime = null;
        }

        if (_pending != PendingTask.None)
        {
            _pending = PendingTask.None;
            hasPendingReady = true;
        }

        if (_holdTime is null && seek is null && !abortedPause && _pendingRate is null)
        {
            return;
        }

        if (!hasPendingReady)
        {
            Notice("pending");
        }

        _pending = PendingTask.Play;
        UpdateFinishedState(didSeek: false, synchronous: false);
        Timeline.Attach(this);
    }

    public void Pause()
    {
        if (_pending == PendingTask.Pause)
        {
            return;
        }

        double? seek = null;
        if (CurrentTime is null)
        {
            if (_rate >= 0)
            {
                seek = 0;
            }
            else
            {
                if (double.IsPositiveInfinity(EffectEnd))
                {
                    throw new InvalidOperationException("Cannot pause, Animation has infinite target effect end.");
                }

                seek = EffectEnd;
            }
        }

        if (seek is not null)
        {
            _holdTime = seek;
        }

        if (_pending == PendingTask.Play)
        {
            _pending = PendingTask.None;
        }
        else
        {
            Notice("pending");
        }

        _pending = PendingTask.Pause;
        UpdateFinishedState(didSeek: false, synchronous: false);
        Timeline.Attach(this);
    }

    public void Finish()
    {
        var rate = EffectivePlaybackRate;
        if (rate == 0)
        {
            throw new InvalidOperationException("Cannot finish Animation with a playbackRate of 0.");
        }

        if (rate > 0 && double.IsPositiveInfinity(EffectEnd))
        {
            throw new InvalidOperationException("Cannot finish Animation with an infinite target effect end.");
        }

        ApplyPendingRate();
        var limit = _rate > 0 ? EffectEnd : 0;
        SetCurrentTimeSilently(limit);
        if (_startTime is null)
        {
            _startTime = Timeline.Time - limit / _rate;
        }

        if (_pending == PendingTask.Pause && _startTime is not null)
        {
            _holdTime = null;
            _pending = PendingTask.None;
            Notice("ready");
        }

        if (_pending == PendingTask.Play && _startTime is not null)
        {
            _pending = PendingTask.None;
            Notice("ready");
        }

        UpdateFinishedState(didSeek: true, synchronous: true);
        Timeline.Attach(this);
    }

    public void Cancel()
    {
        if (PlayState != "idle")
        {
            _pending = PendingTask.None;
            _finishNotified = false;
            _finishCheckQueued = false;
            Notice($"cancel|{Text(Timeline.Time)}");
        }

        _holdTime = null;
        _startTime = null;
        Timeline.RequestFrame();
    }

    public void Reverse()
    {
        var original = _pendingRate;
        _pendingRate = -EffectivePlaybackRate;
        try
        {
            Play();
        }
        catch
        {
            _pendingRate = original;
            throw;
        }
    }

    public void UpdatePlaybackRate(double rate)
    {
        var previousState = PlayState;
        _pendingRate = rate;
        if (_pending != PendingTask.None)
        {
            return;
        }

        switch (previousState)
        {
            case "idle":
            case "paused":
                ApplyPendingRate();
                break;
            case "finished":
                var unconstrained = _startTime is { } start ? (Timeline.Time - start) * _rate : (double?)null;
                _startTime = rate == 0 ? Timeline.Time : unconstrained is { } time ? Timeline.Time - time / rate : null;
                ApplyPendingRate();
                UpdateFinishedState(didSeek: false, synchronous: false);
                break;
            default:
                Play(autoRewind: false);
                break;
        }

        Timeline.RequestFrame();
    }

    public void Persist()
    {
        ReplaceState = "persisted";
    }

    /// <summary>The effect's timing changed (updateTiming): the finished state follows.</summary>
    public void EffectTimingChanged() => UpdateFinishedState(didSeek: false, synchronous: false);

    /// <summary>
    /// The timeline's step of the rendering update: a pending play or pause task runs at <paramref name="readyTime"/> (the
    /// animation is ready), then the finished state is updated, its finish notification right away.
    /// </summary>
    public void Tick(double readyTime)
    {
        if (_pending == PendingTask.Play)
        {
            if (_holdTime is { } hold)
            {
                ApplyPendingRate();
                _startTime = _rate == 0 ? readyTime : readyTime - hold / _rate;
                if (_rate != 0)
                {
                    _holdTime = null;
                }
            }
            else if (_startTime is { } start && _pendingRate is not null)
            {
                var match = (readyTime - start) * _rate;
                ApplyPendingRate();
                if (_rate == 0)
                {
                    _holdTime = match;
                }
                else
                {
                    _startTime = readyTime - match / _rate;
                }
            }

            _pending = PendingTask.None;
            Notice("ready");
            UpdateFinishedState(didSeek: false, synchronous: false);
        }
        else if (_pending == PendingTask.Pause)
        {
            if (_startTime is { } start && _holdTime is null)
            {
                _holdTime = (readyTime - start) * _rate;
            }

            ApplyPendingRate();
            _startTime = null;
            _pending = PendingTask.None;
            Notice("ready");
            UpdateFinishedState(didSeek: false, synchronous: false);
        }

        UpdateFinishedState(didSeek: false, synchronous: true);
    }

    /// <summary>The animation was replaced by later fill animations (Web Animations 1, §5.5): removed, with a remove event.</summary>
    public void Remove()
    {
        ReplaceState = "removed";
        Notice($"remove|{Text(CurrentTime)}|{Text(Timeline.Time)}");
    }

    private void SetCurrentTimeSilently(double seek)
    {
        if (_holdTime is not null || _startTime is null || _rate == 0)
        {
            _holdTime = seek;
        }
        else
        {
            _startTime = Timeline.Time - seek / _rate;
        }

        _previousCurrentTime = null;
    }

    private void ApplyPendingRate()
    {
        if (_pendingRate is { } rate)
        {
            _rate = rate;
            _pendingRate = null;
        }
    }

    // Web Animations 1, §4.4.14.
    private void UpdateFinishedState(bool didSeek, bool synchronous)
    {
        var unconstrained = didSeek ? CurrentTime : _startTime is { } begin ? (Timeline.Time - begin) * _rate : CurrentTime;
        if (unconstrained is { } time && _startTime is not null && _pending == PendingTask.None)
        {
            if (_rate > 0 && time >= EffectEnd)
            {
                _holdTime = didSeek ? time : Math.Max(_previousCurrentTime ?? EffectEnd, EffectEnd);
            }
            else if (_rate < 0 && time <= 0)
            {
                _holdTime = didSeek ? time : Math.Min(_previousCurrentTime ?? 0, 0);
            }
            else if (_rate != 0 && didSeek && _holdTime is { } hold)
            {
                _startTime = Timeline.Time - hold / _rate;
                _holdTime = null;
            }
        }

        _previousCurrentTime = CurrentTime;
        var finished = PlayState == "finished";
        if (finished && !_finishNotified)
        {
            if (synchronous)
            {
                _finishNotified = true;
                _finishCheckQueued = false;
                Notice($"finish|{Text(CurrentTime)}|{Text(Timeline.Time)}");
            }
            else if (!_finishCheckQueued)
            {
                _finishCheckQueued = true;
                Notice("finishCheck");
            }
        }
        else if (!finished && _finishNotified)
        {
            _finishNotified = false;
            Notice("unfinish");
        }
    }

    private void Notice(string notice)
    {
        if (Listener is not null)
        {
            _notices.Add(notice);
        }
    }

    private static string Text(double? time) => time is { } t ? t.ToString("R", CultureInfo.InvariantCulture) : string.Empty;

    IScriptAnimationEffect? IScriptAnimation.Effect
    {
        get => _effect;
        set => Effect = value as KeyframeEffect;
    }

    void IScriptAnimation.Play()
    {
        PlayStateOverridden = true;
        Play();
    }

    void IScriptAnimation.Pause()
    {
        PlayStateOverridden = true;
        Pause();
    }

    void IScriptAnimation.Reverse()
    {
        PlayStateOverridden = true;
        Reverse();
    }

    void IScriptAnimation.Finish() => Finish();

    void IScriptAnimation.Cancel() => Cancel();

    IReadOnlyList<KeyValuePair<string, string>> IScriptAnimation.CommitStyles()
    {
        if (_effect?.Target is not { } target || ElementStyle.Of(target) is null)
        {
            throw new InvalidOperationException("Target element is not rendered.");
        }

        return Timeline.CommitStyles(this, target);
    }

    IReadOnlyList<string> IScriptAnimation.TakeNotices()
    {
        var notices = _notices.ToList();
        _notices.Clear();
        return notices;
    }

    /// <summary>The notices for the listener, taken.</summary>
    public string TakeNoticeText()
    {
        var text = string.Join(';', _notices);
        _notices.Clear();
        return text;
    }

    string? IScriptAnimation.CheckFinished()
    {
        _finishCheckQueued = false;
        if (PlayState != "finished" || _finishNotified)
        {
            return null;
        }

        _finishNotified = true;
        return $"{Text(CurrentTime)}|{Text(Timeline.Time)}";
    }
}
