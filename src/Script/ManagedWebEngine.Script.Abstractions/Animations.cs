using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script;

/// <summary>
/// One keyframe of the Web Animations API (#1429): its offset (null: spaced), its easing and composite ("auto": the
/// effect's) as CSS text, and the property values as CSS names and CSS text. <see cref="ComputedOffset"/> is filled in by
/// <see cref="IScriptAnimationEffect.GetKeyframes"/>; on input it is the offset of a keyframe without one that the
/// property-indexed form spaced already, NaN (the default) to space it evenly.
/// </summary>
public sealed record ScriptKeyframe(double? Offset, string Easing, string Composite, IReadOnlyList<KeyValuePair<string, string>> Values)
{
    public double ComputedOffset { get; init; } = double.NaN;
}

/// <summary>
/// The timing of an animation effect (Web Animations 1, EffectTiming): times in ms, <see cref="Duration"/> null for "auto",
/// fill, direction and easing as their CSS keywords and text.
/// </summary>
public sealed record ScriptEffectTiming(double Delay, double EndDelay, string Fill, double IterationStart, double Iterations, double? Duration,
    string Direction, string Easing);

/// <summary>
/// The calculated timing of an animation effect (Web Animations 1, ComputedEffectTiming): null where the spec's value is
/// unresolved.
/// </summary>
public sealed record ScriptComputedTiming(double EndTime, double ActiveDuration, double? LocalTime, double? Progress, double? CurrentIteration);

/// <summary>A keyframe effect of the document's animation engine (KeyframeEffect, #1429).</summary>
public interface IScriptAnimationEffect
{
    Element? Target { get; set; }

    /// <summary>The timing as set (getTiming/updateTiming); setting it throws <see cref="ArgumentException"/> for a bad easing.</summary>
    ScriptEffectTiming Timing { get; set; }

    /// <summary>getComputedTiming: the timing at the current time of the animation the effect belongs to.</summary>
    ScriptComputedTiming ComputedTiming { get; }

    /// <summary>"replace", "add" or "accumulate".</summary>
    string Composite { get; set; }

    /// <summary>"replace" or "accumulate".</summary>
    string IterationComposite { get; set; }

    /// <summary>The keyframes as set, with their computed offsets.</summary>
    IReadOnlyList<ScriptKeyframe> GetKeyframes();

    /// <summary>Replaces the keyframes; throws <see cref="ArgumentException"/> for a bad easing.</summary>
    void SetKeyframes(IReadOnlyList<ScriptKeyframe> keyframes);
}

/// <summary>
/// An animation of the document's animation engine (Animation, CSSAnimation and CSSTransition, #1429): the playback model
/// of Web Animations 1. Changes the realm has to reflect (its promises and events) are collected as notices: the realm
/// takes them with <see cref="TakeNotices"/> after each call, and the host hands them to <see cref="Listener"/> in the
/// rendering update for changes that came from the timeline. A procedure the spec lets throw an InvalidStateError throws
/// <see cref="InvalidOperationException"/>.
/// </summary>
public interface IScriptAnimation
{
    /// <summary>"Animation", "CSSAnimation" or "CSSTransition".</summary>
    string Kind { get; }

    /// <summary>The animation-name of a CSS animation, the transition-property of a CSS transition, empty otherwise.</summary>
    string Name { get; }

    IScriptAnimationEffect? Effect { get; set; }

    double? StartTime { get; set; }

    /// <summary>Setting null throws <see cref="ArgumentException"/> when the current time is resolved.</summary>
    double? CurrentTime { get; set; }

    double PlaybackRate { get; set; }

    /// <summary>"idle", "running", "paused" or "finished".</summary>
    string PlayState { get; }

    bool Pending { get; }

    /// <summary>"active", "removed" or "persisted".</summary>
    string ReplaceState { get; }

    void Play();

    void Pause();

    void Reverse();

    void Finish();

    void Cancel();

    void UpdatePlaybackRate(double rate);

    void Persist();

    /// <summary>
    /// The values commitStyles writes to the target's inline style: the animated values of the effect's properties at the
    /// current time, as CSS names and text. Throws <see cref="InvalidOperationException"/> without a rendered target.
    /// </summary>
    IReadOnlyList<KeyValuePair<string, string>> CommitStyles();

    /// <summary>
    /// The notices since the last call, oldest first: "ready", "pending" (a new ready promise), "finish|currentTime|timelineTime",
    /// "finishCheck" (check with <see cref="CheckFinished"/> in a microtask), "unfinish" (a new finished promise),
    /// "cancel|timelineTime", "remove|currentTime|timelineTime". Times are empty when unresolved.
    /// </summary>
    IReadOnlyList<string> TakeNotices();

    /// <summary>
    /// The finish notification steps (Web Animations 1, §4.4.15) run in a microtask: "currentTime|timelineTime" if the
    /// animation is still finished and was not notified yet (it is now), null otherwise.
    /// </summary>
    string? CheckFinished();

    /// <summary>The realm's handler of notices that came from the timeline: called with one argument, the notices joined by ';'.</summary>
    ScriptCallback? Listener { get; set; }
}
