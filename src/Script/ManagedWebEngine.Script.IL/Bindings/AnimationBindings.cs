using System.Globalization;
using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The Web Animations API of a realm with a document (#1429, #1496): the JavaScript of <see cref="AnimationScript"/>, the
/// same Jint runs, over the host's animation engine (<see cref="IScriptHost.CreateKeyframeEffect"/>,
/// <see cref="IScriptHost.CreateAnimation"/>, <see cref="IScriptHost.GetAnimations"/>). This class gives the script its
/// native operations; effects and animations cross as handles (plain objects, one per host object). Engine thread only.
/// </summary>
internal sealed class AnimationBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;
    private readonly ConditionalWeakTable<JsObject, IScriptAnimation> _animations = new();
    private readonly ConditionalWeakTable<IScriptAnimation, JsObject> _animationHandles = new();
    private readonly ConditionalWeakTable<JsObject, IScriptAnimationEffect> _effects = new();
    private readonly ConditionalWeakTable<IScriptAnimationEffect, JsObject> _effectHandles = new();

    public AnimationBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        _dom = dom;
        var host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        void Set(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => body(args)), PropertyFlags.All));

        Set("isElement", args => WebIdl.Arg(args, 0) is HostObject { Target: Element });
        Set("timelineTime", _ => host.AnimationTimelineTime is { } t ? t : null!);
        Set("effect", args => Guard(() =>
        {
            var effect = host.CreateKeyframeEffect(ElementOf(WebIdl.Arg(args, 0)), Keyframes(WebIdl.Arg(args, 1)), Timing(args, 2));
            return effect is null ? null! : Handle(effect);
        }));
        Set("animation", args => host.CreateAnimation(EffectOrNull(WebIdl.Arg(args, 0))) is { } a ? Handle(a) : null!);
        Set("getAnimations", args => WebIdl.Arg(args, 0) is HostObject { Target: Node node } wrapper && wrapper.Bindings == dom
            ? Runtime.CreateArray([.. host.GetAnimations(node, Operations.ToBoolean(WebIdl.Arg(args, 1))).Select(a => (object)Handle(a))])
            : Runtime.CreateArray([]));

        // Effects.
        Set("target", args => WrapTarget(EffectOf(args).Target));
        Set("setTarget", args =>
        {
            EffectOf(args).Target = ElementOf(WebIdl.Arg(args, 1));
            return Undefined.Value;
        });
        Set("timing", args =>
        {
            var t = EffectOf(args).Timing;
            return Runtime.CreateArray([t.Delay, t.EndDelay, t.Fill, t.IterationStart, t.Iterations, t.Duration is { } d ? d : null!, t.Direction, t.Easing]);
        });
        Set("setTiming", args => Guard(() =>
        {
            EffectOf(args).Timing = Timing(args, 1);
            return null!;
        }));
        Set("computed", args =>
        {
            var c = EffectOf(args).ComputedTiming;
            return Runtime.CreateArray([c.EndTime, c.ActiveDuration, Nullable(c.LocalTime), Nullable(c.Progress), Nullable(c.CurrentIteration)]);
        });
        Set("keyframes", args => Runtime.CreateArray([.. EffectOf(args).GetKeyframes().Select(k => Runtime.CreateArray(
            [Nullable(k.Offset), k.ComputedOffset, k.Easing, k.Composite, .. k.Values.SelectMany(v => (object[])[v.Key, v.Value])]))]));
        Set("setKeyframes", args => Guard(() =>
        {
            EffectOf(args).SetKeyframes(Keyframes(WebIdl.Arg(args, 1)));
            return null!;
        }));
        Set("composite", args => Operations.ToNumber(WebIdl.Arg(args, 1)) == 0 ? EffectOf(args).Composite : EffectOf(args).IterationComposite);
        Set("setComposite", args =>
        {
            var value = Operations.ToString(WebIdl.Arg(args, 2));
            if (Operations.ToNumber(WebIdl.Arg(args, 1)) == 0)
            {
                EffectOf(args).Composite = value;
            }
            else
            {
                EffectOf(args).IterationComposite = value;
            }

            return Undefined.Value;
        });

        // Animations.
        Set("listen", args =>
        {
            AnimationOf(args).Listener = WebIdl.Arg(args, 1) is JsFunction listener ? realm.CallbackOf(listener) : null;
            return Undefined.Value;
        });
        Set("kind", args => AnimationOf(args).Kind);
        Set("name", args => AnimationOf(args).Name);
        Set("effectOf", args => AnimationOf(args).Effect is { } effect ? Handle(effect) : null!);
        Set("setEffect", args =>
        {
            AnimationOf(args).Effect = EffectOrNull(WebIdl.Arg(args, 1));
            return Undefined.Value;
        });
        Set("get", args =>
        {
            var a = AnimationOf(args);
            return Operations.ToString(WebIdl.Arg(args, 1)) switch
            {
                "startTime" => Nullable(a.StartTime),
                "currentTime" => Nullable(a.CurrentTime),
                "playbackRate" => a.PlaybackRate,
                "playState" => a.PlayState,
                "pending" => a.Pending,
                "replaceState" => a.ReplaceState,
                _ => Undefined.Value,
            };
        });
        Set("set", args => Guard(() =>
        {
            var a = AnimationOf(args);
            double? value = WebIdl.Arg(args, 2) is null ? null : Operations.ToNumber(WebIdl.Arg(args, 2));
            switch (Operations.ToString(WebIdl.Arg(args, 1)))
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

            return null!;
        }));
        Set("call", args => Guard(() =>
        {
            var a = AnimationOf(args);
            switch (Operations.ToString(WebIdl.Arg(args, 1)))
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
                    a.UpdatePlaybackRate(Operations.ToNumber(WebIdl.Arg(args, 2)));
                    break;
            }

            return null!;
        }));
        Set("take", args => Runtime.CreateArray([.. AnimationOf(args).TakeNotices().Select(n => (object)n)]));
        Set("checkFinished", args => AnimationOf(args).CheckFinished() is { } text ? text : null!);
        Set("commit", args => Guard(() =>
            Runtime.CreateArray([.. AnimationOf(args).CommitStyles().SelectMany(v => (object[])[v.Key, v.Value])])));

        realm.RunBindingScript(AnimationScript.Source, AnimationScript.SourceUrl, [native]);
    }

    private static object Nullable(double? value) => value is { } v ? v : null!;

    // An element of any realm of the page (a same-origin iframe's too, #1640), as in Jint.
    private Element? ElementOf(object value)
    {
        if (value is not HostObject { Target: Element element } wrapper)
        {
            return null;
        }

        if (wrapper.Bindings != _dom)
        {
            // An element of another realm keeps its own wrapper as the effect's target, so target === element there too.
            _foreignWrappers.AddOrUpdate(element, wrapper);
        }

        return element;
    }

    // The wrappers of targets that are elements of another realm (a same-origin iframe's, #1640), by element.
    private readonly ConditionalWeakTable<Element, HostObject> _foreignWrappers = new();

    private object WrapTarget(Element? target) =>
        target is not null && _foreignWrappers.TryGetValue(target, out var wrapper) ? wrapper : _dom.Wrap(target);

    private JsObject Handle(IScriptAnimation animation) => _animationHandles.GetValue(animation, a =>
    {
        var handle = new JsObject(_realm.ObjectPrototype);
        _animations.AddOrUpdate(handle, a);
        return handle;
    });

    private JsObject Handle(IScriptAnimationEffect effect) => _effectHandles.GetValue(effect, e =>
    {
        var handle = new JsObject(_realm.ObjectPrototype);
        _effects.AddOrUpdate(handle, e);
        return handle;
    });

    private IScriptAnimationEffect? EffectOrNull(object value) =>
        value is JsObject handle && _effects.TryGetValue(handle, out var effect) ? effect : null;

    private IScriptAnimation AnimationOf(object[] args) =>
        WebIdl.Arg(args, 0) is JsObject handle && _animations.TryGetValue(handle, out var animation)
            ? animation : throw Operations.TypeError("Illegal invocation");

    private IScriptAnimationEffect EffectOf(object[] args) =>
        WebIdl.Arg(args, 0) is JsObject handle && _effects.TryGetValue(handle, out var effect)
            ? effect : throw Operations.TypeError("Illegal invocation");

    // The timing as the script's eight arguments: delay, endDelay, fill, iterationStart, iterations, duration (null: auto), direction, easing.
    private static ScriptEffectTiming Timing(object[] args, int first) => new(
        Operations.ToNumber(WebIdl.Arg(args, first)), Operations.ToNumber(WebIdl.Arg(args, first + 1)), Operations.ToString(WebIdl.Arg(args, first + 2)),
        Operations.ToNumber(WebIdl.Arg(args, first + 3)), Operations.ToNumber(WebIdl.Arg(args, first + 4)),
        WebIdl.Arg(args, first + 5) is null ? null : Operations.ToNumber(WebIdl.Arg(args, first + 5)),
        Operations.ToString(WebIdl.Arg(args, first + 6)), Operations.ToString(WebIdl.Arg(args, first + 7)));

    // The keyframes as the script passes them: [offset, computedOffset, easing, composite, name, value, ...] each.
    private static List<ScriptKeyframe> Keyframes(object value)
    {
        var result = new List<ScriptKeyframe>();
        if (value is not JsObject list)
        {
            return result;
        }

        var count = (int)Operations.ToNumber(Operations.Get(list, "length"));
        for (var i = 0; i < count; i++)
        {
            var frame = (JsObject)Operations.Get(list, i.ToString(CultureInfo.InvariantCulture));
            var length = (int)Operations.ToNumber(Operations.Get(frame, "length"));
            object At(int index) => Operations.Get(frame, index.ToString(CultureInfo.InvariantCulture));
            var values = new List<KeyValuePair<string, string>>();
            for (var j = 4; j + 1 < length; j += 2)
            {
                values.Add(new(Operations.ToString(At(j)), Operations.ToString(At(j + 1))));
            }

            result.Add(new ScriptKeyframe(At(0) is null ? null : Operations.ToNumber(At(0)), Operations.ToString(At(2)),
                Operations.ToString(At(3)), values) { ComputedOffset = Operations.ToNumber(At(1)) });
        }

        return result;
    }

    // The host's errors as [marker, name, message] for the script to throw: TypeError for bad input, InvalidStateError otherwise.
    private static object Guard(Func<object> action)
    {
        try
        {
            return action();
        }
        catch (ArgumentException e)
        {
            return Runtime.CreateArray([AnimationScript.ErrorMarker, "TypeError", e.Message]);
        }
        catch (InvalidOperationException e)
        {
            return Runtime.CreateArray([AnimationScript.ErrorMarker, "InvalidStateError", e.Message]);
        }
    }
}
