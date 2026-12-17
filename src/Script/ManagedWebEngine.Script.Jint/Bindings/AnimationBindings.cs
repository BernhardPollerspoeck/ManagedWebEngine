using System.Globalization;
using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Web Animations API of a realm with a document (#1429): Animation, AnimationEffect, KeyframeEffect, AnimationTimeline,
/// DocumentTimeline, AnimationPlaybackEvent, CSSAnimation and CSSTransition, <c>element.animate</c>,
/// <c>element.getAnimations</c>, <c>document.getAnimations</c> and <c>document.timeline</c>, over the host's animation
/// engine (<see cref="IScriptHost.CreateKeyframeEffect"/>, <see cref="IScriptHost.CreateAnimation"/>,
/// <see cref="IScriptHost.GetAnimations"/>). The interfaces are written in JavaScript (<see cref="Source"/>); the ready and
/// finished promises and the finish, cancel and remove events follow the animation's notices
/// (<see cref="IScriptAnimation.TakeNotices"/>), taken after every call and sent by the host in the rendering update.
/// </summary>
internal sealed class AnimationBindings
{
    /// <summary>The script URL of the animation interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:animation-bindings";

    private const string Error = "\u0000err";

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const priv = new WeakMap();
          let internal = false;
          const P = (o) => { const s = priv.get(o); if (s === undefined) throw new TypeError('Illegal invocation'); return s; };
          const ok = (r) => {
            if (Array.isArray(r) && r[0] === '\u0000err') {
              if (r[1] === 'TypeError') throw new TypeError(r[2]);
              throw new DOMException(r[2], r[1]);
            }
            return r;
          };
          const fail = (iface, member, message) => new TypeError(`Failed to execute '${member}' on '${iface}': ${message}`);

          const cssName = (p) => p === 'cssFloat' ? 'float' : p === 'cssOffset' ? 'offset' : p.startsWith('--') ? p : p.replace(/[A-Z]/g, (c) => '-' + c.toLowerCase());
          const jsName = (n) => n === 'float' ? 'cssFloat' : n === 'offset' ? 'cssOffset' : n.startsWith('--') ? n : n.replace(/-([a-z])/g, (_, c) => c.toUpperCase());
          const RESERVED = new Set(['offset', 'easing', 'composite']);
          const COMPOSITES = ['replace', 'add', 'accumulate'];
          const compositeOf = (v, auto) => {
            if (v === undefined || v === null) return auto ? 'auto' : 'replace';
            v = String(v);
            if (!COMPOSITES.includes(v) && !(auto && v === 'auto')) throw new TypeError(`The provided value '${v}' is not a valid enum value of type CompositeOperation.`);
            return v;
          };
          const element = (v, iface, member) => {
            if (v === null || v === undefined) return null;
            if (!(v instanceof Element)) throw fail(iface, member, "parameter 1 is not of type 'Element'.");
            return v;
          };

          // Web Animations 1, §6.6: the keyframes argument, in either form, as [offset, computedOffset, easing, composite, name, value, ...].
          function processKeyframes(keyframes, iface, member) {
            if (keyframes === null || keyframes === undefined) return [];
            if (typeof keyframes !== 'object') throw fail(iface, member, 'The provided value is not of type \'(sequence<object> or object)\'.');
            const method = keyframes[Symbol.iterator];
            const out = [];
            if (method !== undefined && method !== null) {
              if (typeof method !== 'function') throw fail(iface, member, 'Keyframes must be an iterable.');
              for (const k of keyframes) {
                if (k !== null && k !== undefined && typeof k !== 'object') throw fail(iface, member, 'Keyframes must be objects, or null or undefined.');
                const frame = k || {};
                let offset = frame.offset;
                offset = offset === undefined || offset === null ? null : Number(offset);
                if (offset !== null && !Number.isFinite(offset)) throw fail(iface, member, 'Non-finite offset.');
                const easing = frame.easing === undefined ? 'linear' : String(frame.easing);
                const composite = compositeOf(frame.composite, true);
                const values = [];
                for (const name of Object.keys(frame).sort()) {
                  if (RESERVED.has(name)) continue;
                  values.push(cssName(name), String(frame[name]));
                }
                out.push([offset, NaN, easing, composite, ...values]);
              }
              let previous = -Infinity;
              for (const k of out) {
                if (k[0] === null) continue;
                if (k[0] < 0 || k[0] > 1) throw fail(iface, member, 'Offsets must be null or in the range [0,1].');
                if (k[0] < previous) throw fail(iface, member, 'Offsets must be montonically non-decreasing.');
                previous = k[0];
              }
              return out;
            }
            // The property-indexed form: one keyframe per value, spaced evenly per property, merged by offset.
            const byOffset = new Map();
            for (const name of Object.keys(keyframes).sort()) {
              if (RESERVED.has(name)) continue;
              const raw = keyframes[name];
              const list = Array.isArray(raw) ? raw.map(String) : [String(raw)];
              list.forEach((value, i) => {
                const at = list.length === 1 ? 1 : i / (list.length - 1);
                if (!byOffset.has(at)) byOffset.set(at, []);
                byOffset.get(at).push(cssName(name), value);
              });
            }
            const offsets = [...byOffset.keys()].sort((a, b) => a - b);
            const listOf = (v) => v === undefined ? [] : Array.isArray(v) ? v : [v];
            const explicit = listOf(keyframes.offset).map((v) => v === null || v === undefined ? null : Number(v));
            const easings = listOf(keyframes.easing).map(String);
            const composites = listOf(keyframes.composite).map((v) => compositeOf(v, true));
            if (explicit.length > offsets.length) throw fail(iface, member, 'Too many offsets.');
            offsets.forEach((at, i) => {
              const offset = i < explicit.length ? explicit[i] : null;
              out.push([offset, offset === null ? at : NaN, easings.length ? easings[i % easings.length] : 'linear',
                composites.length ? composites[i % composites.length] : 'auto', ...byOffset.get(at)]);
            });
            if (offsets.length === 0 && easings.length) out.length = 0;
            return out;
          }

          const FILLS = ['none', 'forwards', 'backwards', 'both', 'auto'];
          const DIRECTIONS = ['normal', 'reverse', 'alternate', 'alternate-reverse'];
          // EffectTiming from options (a number is the duration), merged over base.
          function processTiming(options, base, iface, member) {
            const t = Object.assign({ delay: 0, endDelay: 0, fill: 'auto', iterationStart: 0, iterations: 1, duration: 'auto', direction: 'normal', easing: 'linear' }, base);
            if (typeof options === 'number' || options instanceof Number) {
              t.duration = Number(options);
            } else if (options !== undefined && options !== null) {
              if (typeof options !== 'object') throw fail(iface, member, 'The provided value is not of type \'(unrestricted double or KeyframeEffectOptions)\'.');
              for (const name of ['delay', 'endDelay', 'iterationStart', 'iterations']) if (options[name] !== undefined) t[name] = Number(options[name]);
              if (options.duration !== undefined) t.duration = typeof options.duration === 'string' ? options.duration : Number(options.duration);
              if (options.fill !== undefined) t.fill = String(options.fill);
              if (options.direction !== undefined) t.direction = String(options.direction);
              if (options.easing !== undefined) t.easing = String(options.easing);
            }
            if (!Number.isFinite(t.delay)) throw fail(iface, member, 'delay must be a finite number.');
            if (!Number.isFinite(t.endDelay)) throw fail(iface, member, 'endDelay must be a finite number.');
            if (!Number.isFinite(t.iterationStart) || t.iterationStart < 0) throw fail(iface, member, 'iterationStart must be non-negative.');
            if (Number.isNaN(t.iterations) || t.iterations < 0) throw fail(iface, member, 'iterationCount must be non-negative.');
            if (typeof t.duration === 'string' ? t.duration !== 'auto' : (Number.isNaN(t.duration) || t.duration < 0)) throw fail(iface, member, 'duration must be non-negative or auto.');
            if (!FILLS.includes(t.fill)) throw new TypeError(`The provided value '${t.fill}' is not a valid enum value of type FillMode.`);
            if (!DIRECTIONS.includes(t.direction)) throw new TypeError(`The provided value '${t.direction}' is not a valid enum value of type PlaybackDirection.`);
            return t;
          }
          const timingArgs = (t) => [t.delay, t.endDelay, t.fill, t.iterationStart, t.iterations, t.duration === 'auto' ? null : t.duration, t.direction, t.easing];

          class AnimationTimeline {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            get currentTime() { P(this); return native.timelineTime(); }
          }
          tag(AnimationTimeline, 'AnimationTimeline');
          define('AnimationTimeline', AnimationTimeline);

          class DocumentTimeline extends AnimationTimeline {
            constructor(options) {
              internal = true;
              try { super(); } finally { internal = false; }
              const origin = options && options.originTime !== undefined ? Number(options.originTime) : 0;
              priv.set(this, { origin });
            }
            get currentTime() { const s = P(this); const t = native.timelineTime(); return t === null ? null : t - s.origin; }
          }
          tag(DocumentTimeline, 'DocumentTimeline');
          define('DocumentTimeline', DocumentTimeline);
          let documentTimeline = null;
          const timelineOf = () => documentTimeline || (documentTimeline = new DocumentTimeline());

          class AnimationEffect {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); }
            getTiming() {
              const [delay, endDelay, fill, iterationStart, iterations, duration, direction, easing] = native.timing(P(this).h);
              return { delay, endDelay, fill, iterationStart, iterations, duration: duration === null ? 'auto' : duration, direction, easing };
            }
            getComputedTiming() {
              const t = this.getTiming();
              const [endTime, activeDuration, localTime, progress, currentIteration] = native.computed(P(this).h);
              return Object.assign(t, { fill: t.fill === 'auto' ? 'none' : t.fill, duration: t.duration === 'auto' ? 0 : t.duration,
                endTime, activeDuration, localTime, progress, currentIteration });
            }
            updateTiming(timing = {}) {
              const s = P(this);
              const t = processTiming(timing, this.getTiming(), 'AnimationEffect', 'updateTiming');
              ok(native.setTiming(s.h, ...timingArgs(t)));
              if (s.animation) drain(s.animation);
            }
          }
          tag(AnimationEffect, 'AnimationEffect');
          define('AnimationEffect', AnimationEffect);

          class KeyframeEffect extends AnimationEffect {
            constructor(target, keyframes, options) {
              internal = true;
              try { super(); } finally { internal = false; }
              if (target instanceof KeyframeEffect && arguments.length === 1) {
                const source = target;
                const h = ok(native.effect(source.target, native.keyframes(P(source).h), ...timingArgs(processTiming(source.getTiming(), undefined, 'KeyframeEffect', 'constructor'))));
                priv.set(this, { h, animation: null });
                native.setComposite(h, 0, source.composite);
                native.setComposite(h, 1, source.iterationComposite);
                return;
              }
              target = element(target, 'KeyframeEffect', 'constructor');
              const frames = processKeyframes(keyframes, 'KeyframeEffect', 'constructor');
              const t = processTiming(options, undefined, 'KeyframeEffect', 'constructor');
              const h = ok(native.effect(target, frames, ...timingArgs(t)));
              if (h === null) throw new DOMException('Animations are not available.', 'NotSupportedError');
              priv.set(this, { h, animation: null });
              if (options && typeof options === 'object') {
                if (options.composite !== undefined) native.setComposite(h, 0, compositeOf(options.composite, false));
                if (options.iterationComposite !== undefined) native.setComposite(h, 1, String(options.iterationComposite) === 'accumulate' ? 'accumulate' : 'replace');
              }
            }
            get target() { return native.target(P(this).h); }
            set target(v) { native.setTarget(P(this).h, element(v, 'KeyframeEffect', 'target')); }
            get pseudoElement() { P(this); return null; }
            set pseudoElement(v) { P(this); }
            get composite() { return native.composite(P(this).h, 0); }
            set composite(v) { native.setComposite(P(this).h, 0, compositeOf(v, false)); }
            get iterationComposite() { return native.composite(P(this).h, 1); }
            set iterationComposite(v) { v = String(v); if (v === 'replace' || v === 'accumulate') native.setComposite(P(this).h, 1, v); }
            getKeyframes() {
              return native.keyframes(P(this).h).map(([offset, computedOffset, easing, composite, ...values]) => {
                const k = { offset, computedOffset, easing, composite };
                for (let i = 0; i < values.length; i += 2) k[jsName(values[i])] = values[i + 1];
                return k;
              });
            }
            setKeyframes(keyframes) {
              ok(native.setKeyframes(P(this).h, processKeyframes(keyframes, 'KeyframeEffect', 'setKeyframes')));
            }
          }
          tag(KeyframeEffect, 'KeyframeEffect');
          define('KeyframeEffect', KeyframeEffect);
          const effects = new WeakMap();
          const effectOf = (h) => {
            if (h === null) return null;
            let e = effects.get(h);
            if (e === undefined) {
              internal = true;
              try { e = Object.create(KeyframeEffect.prototype); } finally { internal = false; }
              priv.set(e, { h, animation: null });
              effects.set(h, e);
            }
            return e;
          };

          class AnimationPlaybackEvent extends Event {
            constructor(type, init = {}) {
              super(type, init);
              priv.set(this, { currentTime: init.currentTime ?? null, timelineTime: init.timelineTime ?? null });
            }
            get currentTime() { return P(this).currentTime; }
            get timelineTime() { return P(this).timelineTime; }
          }
          tag(AnimationPlaybackEvent, 'AnimationPlaybackEvent');
          define('AnimationPlaybackEvent', AnimationPlaybackEvent);

          const deferred = (settled, value) => {
            const d = { settled };
            d.promise = new Promise((resolve, reject) => { d.resolve = resolve; d.reject = reject; });
            if (settled) d.resolve(value);
            return d;
          };
          const settle = (d, value) => { if (!d.settled) { d.settled = true; d.resolve(value); } };
          const abort = (d) => {
            if (d.settled) return;
            d.settled = true;
            d.promise.catch(() => {});
            d.reject(new DOMException('The user aborted a request.', 'AbortError'));
          };
          const time = (v) => v === '' || v === undefined ? null : Number(v);
          const fire = (animation, type, currentTime, timelineTime) => {
            setTimeout(() => animation.dispatchEvent(new AnimationPlaybackEvent(type, { currentTime, timelineTime })), 0);
          };

          // The animation's notices (IScriptAnimation.TakeNotices): its promises and events follow them.
          function apply(animation, notices) {
            const s = P(animation);
            for (const notice of notices) {
              const [kind, a, b] = notice.split('|');
              switch (kind) {
                case 'pending': if (s.ready.settled) s.ready = deferred(false); break;
                case 'ready': settle(s.ready, animation); break;
                case 'finish': settle(s.finished, animation); fire(animation, 'finish', time(a), time(b)); break;
                case 'finishCheck':
                  queueMicrotask(() => {
                    const r = native.checkFinished(s.h);
                    if (r !== null) { const [c, t] = r.split('|'); settle(s.finished, animation); fire(animation, 'finish', time(c), time(t)); }
                  });
                  break;
                case 'unfinish': if (s.finished.settled) s.finished = deferred(false); break;
                case 'cancel':
                  abort(s.ready);
                  s.ready = deferred(true, animation);
                  abort(s.finished);
                  s.finished = deferred(false);
                  fire(animation, 'cancel', null, time(a));
                  break;
                case 'remove': fire(animation, 'remove', time(a), time(b)); break;
              }
            }
          }
          const drain = (animation) => apply(animation, native.take(P(animation).h));
          const run = (animation, method, arg) => { const s = P(animation); ok(native.call(s.h, method, arg)); drain(animation); };

          function init(animation, h) {
            const s = { h, id: '', ready: deferred(true, animation), finished: deferred(false), handlers: {} };
            priv.set(animation, s);
            animations.set(h, animation);
            native.listen(h, (text) => apply(animation, text.split(';')));
            const e = native.effectOf(h);
            if (e !== null) P(effectOf(e)).animation = animation;
          }

          class Animation extends EventTarget {
            constructor(effect = null, timeline = undefined) {
              super();
              if (internal) return;
              if (effect !== null && !(effect instanceof AnimationEffect)) throw fail('Animation', 'constructor', "parameter 1 is not of type 'AnimationEffect'.");
              const h = native.animation(effect === null ? null : P(effect).h);
              if (h === null) throw new DOMException('Animations are not available.', 'NotSupportedError');
              init(this, h);
            }
            get id() { return P(this).id; }
            set id(v) { P(this).id = String(v); }
            get effect() { return effectOf(native.effectOf(P(this).h)); }
            set effect(v) {
              const s = P(this);
              if (v !== null && !(v instanceof AnimationEffect)) throw new TypeError("Failed to set the 'effect' property on 'Animation': The provided value is not of type 'AnimationEffect'.");
              const old = this.effect;
              if (old) P(old).animation = null;
              if (v) {
                const other = P(v).animation;
                if (other && other !== this) drain(other);
                P(v).animation = this;
              }
              native.setEffect(s.h, v === null ? null : P(v).h);
              drain(this);
            }
            get timeline() { P(this); return timelineOf(); }
            set timeline(v) { P(this); }
            get startTime() { return native.get(P(this).h, 'startTime'); }
            set startTime(v) { const s = P(this); ok(native.set(s.h, 'startTime', v === null ? null : Number(v))); drain(this); }
            get currentTime() { return native.get(P(this).h, 'currentTime'); }
            set currentTime(v) {
              const s = P(this);
              if (v !== null && !Number.isFinite(Number(v))) throw new TypeError("Failed to set the 'currentTime' property on 'Animation': The provided double value is non-finite.");
              ok(native.set(s.h, 'currentTime', v === null ? null : Number(v)));
              drain(this);
            }
            get playbackRate() { return native.get(P(this).h, 'playbackRate'); }
            set playbackRate(v) {
              v = Number(v);
              if (!Number.isFinite(v)) throw new TypeError("Failed to set the 'playbackRate' property on 'Animation': The provided double value is non-finite.");
              ok(native.set(P(this).h, 'playbackRate', v));
              drain(this);
            }
            get playState() { return native.get(P(this).h, 'playState'); }
            get pending() { return native.get(P(this).h, 'pending'); }
            get replaceState() { return native.get(P(this).h, 'replaceState'); }
            get ready() { return P(this).ready.promise; }
            get finished() { return P(this).finished.promise; }
            play() { run(this, 'play'); }
            pause() { run(this, 'pause'); }
            reverse() { run(this, 'reverse'); }
            finish() { run(this, 'finish'); }
            cancel() { run(this, 'cancel'); }
            persist() { run(this, 'persist'); }
            updatePlaybackRate(rate) {
              rate = Number(rate);
              if (!Number.isFinite(rate)) throw fail('Animation', 'updatePlaybackRate', 'The provided double value is non-finite.');
              run(this, 'updatePlaybackRate', rate);
            }
            commitStyles() {
              const s = P(this);
              const values = ok(native.commit(s.h));
              const target = this.effect && this.effect.target;
              for (let i = 0; i < values.length; i += 2) target.style.setProperty(values[i], values[i + 1]);
            }
          }
          for (const type of ['finish', 'cancel', 'remove']) {
            Object.defineProperty(Animation.prototype, 'on' + type, {
              get() { const h = P(this).handlers[type]; return h ? h.fn : null; },
              set(v) {
                const s = P(this);
                const old = s.handlers[type];
                if (old) this.removeEventListener(type, old.listener);
                if (typeof v === 'function') {
                  const listener = (e) => v.call(this, e);
                  s.handlers[type] = { fn: v, listener };
                  this.addEventListener(type, listener);
                } else {
                  delete s.handlers[type];
                }
              },
              enumerable: true, configurable: true,
            });
          }
          tag(Animation, 'Animation');
          define('Animation', Animation);

          class CSSAnimation extends Animation {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); super(); }
            get animationName() { return native.name(P(this).h); }
          }
          tag(CSSAnimation, 'CSSAnimation');
          define('CSSAnimation', CSSAnimation);

          class CSSTransition extends Animation {
            constructor() { if (!internal) throw new TypeError('Illegal constructor'); super(); }
            get transitionProperty() { return native.name(P(this).h); }
          }
          tag(CSSTransition, 'CSSTransition');
          define('CSSTransition', CSSTransition);

          const animations = new WeakMap();
          const wrap = (h) => {
            let a = animations.get(h);
            if (a === undefined) {
              const kind = native.kind(h);
              internal = true;
              try { a = kind === 'CSSAnimation' ? new CSSAnimation() : kind === 'CSSTransition' ? new CSSTransition() : new Animation(); } finally { internal = false; }
              init(a, h);
            }
            return a;
          };

          Object.assign(Element.prototype, {
            animate(keyframes, options) {
              const effect = new KeyframeEffect(this, keyframes, options);
              const animation = new Animation(effect);
              if (options && typeof options === 'object' && options.id !== undefined) animation.id = String(options.id);
              animation.play();
              return animation;
            },
            getAnimations(options) {
              return native.getAnimations(this, !!(options && options.subtree)).map(wrap);
            },
          });
          for (const name of ['animate', 'getAnimations']) Object.defineProperty(Element.prototype, name, { enumerable: true });
          Object.defineProperty(Document.prototype, 'getAnimations', {
            value() { return native.getAnimations(this, true).map(wrap); },
            writable: true, enumerable: true, configurable: true,
          });
          Object.defineProperty(Document.prototype, 'timeline', {
            get() { return timelineOf(); },
            enumerable: true, configurable: true,
          });
        })
        """;

    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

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
