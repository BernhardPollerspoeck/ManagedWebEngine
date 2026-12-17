using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The Web Animations side of the script host (#1429): keyframe effects and animations on the document's animation
/// timeline, getAnimations with the running CSS animations and transitions, and the timeline's notices (ready, finish,
/// cancel, remove) handed to the realm in the rendering update's "update animations and send events" step.
/// </summary>
internal sealed partial class ScriptRunner
{
    IScriptAnimationEffect? IScriptHost.CreateKeyframeEffect(Element? target, IReadOnlyList<ScriptKeyframe> keyframes, ScriptEffectTiming timing)
    {
        if (_context?.Animations is not { } timeline)
        {
            return null;
        }

        IScriptAnimationEffect effect = new KeyframeEffect(timeline) { Target = target };
        effect.Timing = timing;
        effect.SetKeyframes(keyframes);
        return effect;
    }

    IScriptAnimation? IScriptHost.CreateAnimation(IScriptAnimationEffect? effect) =>
        _context?.Animations is { } timeline ? new WebAnimation(timeline, effect as KeyframeEffect) : null;

    IReadOnlyList<IScriptAnimation> IScriptHost.GetAnimations(Node root, bool subtree)
    {
        if (_context?.Animations is not { } timeline)
        {
            return [];
        }

        // Pending style changes start and cancel CSS animations and transitions first.
        UpdateLayout();
        return _context?.Animations is { } current && ReferenceEquals(current, timeline) ? timeline.GetAnimations(root, subtree) : [];
    }

    double? IScriptHost.AnimationTimelineTime => _context?.Animations?.Time;

    private void SendAnimationNotices()
    {
        if (_context?.Animations is not { } timeline)
        {
            return;
        }

        foreach (var animation in timeline.TakeAnimationsWithNotices())
        {
            var text = animation.TakeNoticeText();
            if (animation.Listener is { } listener && text.Length > 0)
            {
                Report(Timed(() => _realm.Invoke(listener, [text])));
            }
        }
    }
}
