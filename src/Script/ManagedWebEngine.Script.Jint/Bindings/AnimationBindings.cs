using System.Globalization;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Web Animations API of a realm with a document (#1429): Animation, AnimationEffect, KeyframeEffect, AnimationTimeline,
/// DocumentTimeline, AnimationPlaybackEvent, CSSAnimation and CSSTransition, <c>element.animate</c>,
/// <c>element.getAnimations</c>, <c>document.getAnimations</c> and <c>document.timeline</c>, over the host's animation
/// engine (<see cref="IScriptHost.CreateKeyframeEffect"/>, <see cref="IScriptHost.CreateAnimation"/>,
/// <see cref="IScriptHost.GetAnimations"/>). The interfaces are written in JavaScript (<see cref="AnimationScript"/>, shared
/// with the own engine since #1496); the ready and finished promises and the finish, cancel and remove events follow the
/// animation's notices (<see cref="IScriptAnimation.TakeNotices"/>), taken after every call and sent by the host in the
/// rendering update.
/// </summary>
internal sealed class AnimationBindings
{
    /// <summary>The script URL of the animation interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = AnimationScript.SourceUrl;

    private const string Error = AnimationScript.ErrorMarker;

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(AnimationScript.Source, SourceUrl);

    private readonly ConditionalWeakTable<ObjectInstance, IScriptAnimation> _animations = new();
    private readonly ConditionalWeakTable<IScriptAnimation, JsObject> _animationHandles = new();
    private readonly ConditionalWeakTable<ObjectInstance, IScriptAnimationEffect> _effects = new();
    private readonly ConditionalWeakTable<IScriptAnimationEffect, JsObject> _effectHandles = new();
    private readonly Engine _engine;

    public AnimationBindings(Engine engine, IScriptHost host, DomBindings dom)
    {
        _engine = engine;
        var native = new JsObject(engine);
        void Set(string name, Func<JsValue[], JsValue> body) => native.Set(name, new ClrFunction(engine, name, (_, args) => body(args)));

        Set("isElement", args => args.At(0) is NodeWrapper { Node: Element });
        Set("timelineTime", _ => host.AnimationTimelineTime is { } t ? t : JsValue.Null);
        Set("effect", args => Guard(() =>
        {
            var target = args.At(0) is NodeWrapper { Node: Element element } ? element : null;
            var effect = host.CreateKeyframeEffect(target, Keyframes(args.At(1)), Timing(args, 2));
            return effect is null ? JsValue.Null : Handle(effect);
        }));
        Set("animation", args => host.CreateAnimation(args.At(0) is ObjectInstance h && _effects.TryGetValue(h, out var e) ? e : null) is { } a
            ? Handle(a) : JsValue.Null);
        Set("getAnimations", args => args.At(0) is NodeWrapper { Node: { } node }
            ? new JsArray(engine, [.. host.GetAnimations(node, TypeConverter.ToBoolean(args.At(1))).Select(a => (JsValue)Handle(a))])
            : new JsArray(engine));

        // Effects.
        Set("target", args => dom.Wrap(EffectOf(args).Target));
        Set("setTarget", args =>
        {
            EffectOf(args).Target = args.At(1) is NodeWrapper { Node: Element element } ? element : null;
            return JsValue.Undefined;
        });
        Set("timing", args =>
        {
            var t = EffectOf(args).Timing;
            return new JsArray(engine, [t.Delay, t.EndDelay, t.Fill, t.IterationStart, t.Iterations, t.Duration is { } d ? d : JsValue.Null, t.Direction, t.Easing]);
        });
        Set("setTiming", args => Guard(() =>
        {
            EffectOf(args).Timing = Timing(args, 1);
            return JsValue.Null;
        }));
        Set("computed", args =>
        {
            var c = EffectOf(args).ComputedTiming;
            return new JsArray(engine, [c.EndTime, c.ActiveDuration, Nullable(c.LocalTime), Nullable(c.Progress), Nullable(c.CurrentIteration)]);
        });
        Set("keyframes", args => new JsArray(engine, [.. EffectOf(args).GetKeyframes().Select(k => (JsValue)new JsArray(engine,
            [Nullable(k.Offset), k.ComputedOffset, k.Easing, k.Composite, .. k.Values.SelectMany(v => (JsValue[])[v.Key, v.Value])]))]));
        Set("setKeyframes", args => Guard(() =>
        {
            EffectOf(args).SetKeyframes(Keyframes(args.At(1)));
            return JsValue.Null;
        }));
        Set("composite", args => TypeConverter.ToNumber(args.At(1)) == 0 ? EffectOf(args).Composite : EffectOf(args).IterationComposite);
        Set("setComposite", args =>
        {
            var value = TypeConverter.ToString(args.At(2));
            if (TypeConverter.ToNumber(args.At(1)) == 0)
            {
                EffectOf(args).Composite = value;
            }
            else
            {
                EffectOf(args).IterationComposite = value;
            }

            return JsValue.Undefined;
        });

        // Animations.
        Set("listen", args =>
        {
            AnimationOf(args).Listener = new JintRealm.JintCallback(args.At(1), [], null);
            return JsValue.Undefined;
        });
        Set("kind", args => AnimationOf(args).Kind);
        Set("name", args => AnimationOf(args).Name);
        Set("effectOf", args => AnimationOf(args).Effect is { } effect ? Handle(effect) : JsValue.Null);
        Set("setEffect", args =>
        {
            AnimationOf(args).Effect = args.At(1) is ObjectInstance h && _effects.TryGetValue(h, out var e) ? e : null;
            return JsValue.Undefined;
        });
        Set("get", args =>
        {
            var a = AnimationOf(args);
            return TypeConverter.ToString(args.At(1)) switch
            {
                "startTime" => Nullable(a.StartTime),
                "currentTime" => Nullable(a.CurrentTime),
                "playbackRate" => a.PlaybackRate,
                "playState" => a.PlayState,
                "pending" => a.Pending,
                "replaceState" => a.ReplaceState,
                _ => JsValue.Undefined,
            };
        });
        Set("set", args => Guard(() =>
        {
            var a = AnimationOf(args);
            double? value = args.At(2).IsNull() ? null : TypeConverter.ToNumber(args.At(2));
            switch (TypeConverter.ToString(args.At(1)))
            {
                case "startTime":
                    a.StartTime = value;
                    break;
                case "currentTime":
                    a.CurrentTime = value;
                    break;
                case "playbackRate":
                    a.PlaybackRate = value ?? 1;
                    break;
            }

            return JsValue.Null;
        }));
        Set("call", args => Guard(() =>
        {
            var a = AnimationOf(args);
            switch (TypeConverter.ToString(args.At(1)))
            {
                case "play":
                    a.Play();
                    break;
                case "pause":
                    a.Pause();
                    break;
                case "reverse":
                    a.Reverse();
                    break;
                case "finish":
                    a.Finish();
                    break;
                case "cancel":
                    a.Cancel();
                    break;
                case "persist":
                    a.Persist();
                    break;
                case "updatePlaybackRate":
                    a.UpdatePlaybackRate(TypeConverter.ToNumber(args.At(2)));
                    break;
            }

            return JsValue.Null;
        }));
        Set("take", args => new JsArray(engine, [.. AnimationOf(args).TakeNotices().Select(n => (JsValue)n)]));
        Set("checkFinished", args => AnimationOf(args).CheckFinished() is { } text ? text : JsValue.Null);
        Set("commit", args => Guard(() =>
            new JsArray(engine, [.. AnimationOf(args).CommitStyles().SelectMany(v => (JsValue[])[v.Key, v.Value])])));

        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    private static JsValue Nullable(double? value) => value is { } v ? v : JsValue.Null;

    private JsObject Handle(IScriptAnimation animation) => _animationHandles.GetValue(animation, a =>
    {
        var handle = new JsObject(_engine);
        _animations.AddOrUpdate(handle, a);
        return handle;
    });

    private JsObject Handle(IScriptAnimationEffect effect) => _effectHandles.GetValue(effect, e =>
    {
        var handle = new JsObject(_engine);
        _effects.AddOrUpdate(handle, e);
        return handle;
    });

    private IScriptAnimation AnimationOf(JsValue[] args) =>
        args.At(0) is ObjectInstance handle && _animations.TryGetValue(handle, out var animation)
            ? animation : throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");

    private IScriptAnimationEffect EffectOf(JsValue[] args) =>
        args.At(0) is ObjectInstance handle && _effects.TryGetValue(handle, out var effect)
            ? effect : throw new JavaScriptException(_engine.Intrinsics.TypeError, "Illegal invocation");

    // The timing as the script's eight arguments: delay, endDelay, fill, iterationStart, iterations, duration (null: auto), direction, easing.
    private static ScriptEffectTiming Timing(JsValue[] args, int first) => new(
        TypeConverter.ToNumber(args.At(first)), TypeConverter.ToNumber(args.At(first + 1)), TypeConverter.ToString(args.At(first + 2)),
        TypeConverter.ToNumber(args.At(first + 3)), TypeConverter.ToNumber(args.At(first + 4)),
        args.At(first + 5).IsNull() ? null : TypeConverter.ToNumber(args.At(first + 5)),
        TypeConverter.ToString(args.At(first + 6)), TypeConverter.ToString(args.At(first + 7)));

    // The keyframes as the script passes them: [offset, computedOffset, easing, composite, name, value, ...] each.
    private static List<ScriptKeyframe> Keyframes(JsValue value)
    {
        var result = new List<ScriptKeyframe>();
        if (value is not ObjectInstance list)
        {
            return result;
        }

        var count = (int)TypeConverter.ToNumber(list.Get("length"));
        for (var i = 0; i < count; i++)
        {
            var frame = (ObjectInstance)list.Get(i.ToString(CultureInfo.InvariantCulture));
            var length = (int)TypeConverter.ToNumber(frame.Get("length"));
            JsValue At(int index) => frame.Get(index.ToString(CultureInfo.InvariantCulture));
            var values = new List<KeyValuePair<string, string>>();
            for (var j = 4; j + 1 < length; j += 2)
            {
                values.Add(new(TypeConverter.ToString(At(j)), TypeConverter.ToString(At(j + 1))));
            }

            result.Add(new ScriptKeyframe(At(0).IsNull() ? null : TypeConverter.ToNumber(At(0)), TypeConverter.ToString(At(2)),
                TypeConverter.ToString(At(3)), values) { ComputedOffset = TypeConverter.ToNumber(At(1)) });
        }

        return result;
    }

    // The host's errors as [marker, name, message] for the script to throw: TypeError for bad input, InvalidStateError otherwise.
    private JsValue Guard(Func<JsValue> action)
    {
        try
        {
            return action();
        }
        catch (ArgumentException e)
        {
            return new JsArray(_engine, [Error, "TypeError", e.Message]);
        }
        catch (InvalidOperationException e)
        {
            return new JsArray(_engine, [Error, "InvalidStateError", e.Message]);
        }
    }
}
