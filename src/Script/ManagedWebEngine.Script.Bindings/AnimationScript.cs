namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The Web Animations API in JavaScript, shared by both script engines (#1429, #1496): Animation, AnimationEffect,
/// KeyframeEffect, AnimationTimeline, DocumentTimeline, AnimationPlaybackEvent, CSSAnimation and CSSTransition,
/// <c>element.animate</c>, <c>element.getAnimations</c>, <c>document.getAnimations</c> and <c>document.timeline</c>, on top of
/// the realm's EventTarget, Event and DOMException. The engine passes the native operations over the host's animation
/// engine (the <c>native</c> argument); a host error comes back as <c>[<see cref="ErrorMarker"/>, name, message]</c>.
/// </summary>
public static class AnimationScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:animation-bindings";

    /// <summary>The first element of the array a native operation returns for a host error: [marker, name, message].</summary>
    public const string ErrorMarker = "\u0000err";

    /// <summary>The script: a function expression the engine evaluates once per realm with a document and calls with the native object.</summary>
    public const string Source = """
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
            // An element of any realm of the page (a same-origin iframe's too, #1640): the engine's check, not instanceof.
            if (!native.isElement(v)) throw fail(iface, member, "parameter 1 is not of type 'Element'.");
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
}
