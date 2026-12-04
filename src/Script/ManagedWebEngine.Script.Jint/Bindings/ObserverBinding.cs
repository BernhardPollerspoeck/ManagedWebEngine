using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// IntersectionObserver, ResizeObserver and requestIdleCallback (#1245). The classes are JS (<see cref="ObserverSource"/>:
/// the argument checks, rootMargin and threshold parsing, the entry objects); the observations live in the host
/// (<see cref="IScriptHost.CreateIntersectionObserver"/>, <see cref="IScriptHost.CreateResizeObserver"/>), which computes
/// them after layout in the rendering update and calls back with the entries through a native callback.
/// </summary>
internal sealed partial class DomBindings
{
    private JsValue _intersectionEntry = JsValue.Undefined;
    private JsValue _resizeEntry = JsValue.Undefined;
    private JsValue _deliverIdle = JsValue.Undefined;

    private void DefineObservers()
    {
        var native = new JsObject(Engine);
        NativeFunction(native, "domError", args => DomError(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1])).Error);
        NativeFunction(native, "ioCreate", args =>
        {
            var observer = args[0];
            var callback = args[1];
            Node? root = args[2] is NodeWrapper wrapper && wrapper.Bindings == this ? wrapper.Node : null;
            var margins = (JsArray)args[3];
            var margin = new ScriptMarginLength[4];
            for (uint i = 0; i < 4; i++)
            {
                margin[i] = new ScriptMarginLength(TypeConverter.ToNumber(margins.Get(i * 2)), TypeConverter.ToBoolean(margins.Get(i * 2 + 1)));
            }

            var list = (JsArray)args[4];
            var thresholds = new double[list.Length];
            for (uint i = 0; i < list.Length; i++)
            {
                thresholds[i] = TypeConverter.ToNumber(list.Get(i));
            }

            return Host.CreateIntersectionObserver(new ScriptIntersectionOptions(root, margin, thresholds),
                new JintRealm.JintCallback(JsValue.Undefined, [], null)
                {
                    Native = arguments => Engine.Call(callback, observer,
                        [IntersectionEntries((IReadOnlyList<ScriptIntersectionEntry>)arguments[0]!), observer]),
                });
        });
        NativeFunction(native, "ioObserve", args =>
        {
            Host.ObserveIntersection(ObserverId(args[0]), ObservedElement(args[1], "IntersectionObserver", "observe"));
            return JsValue.Undefined;
        });
        NativeFunction(native, "ioUnobserve", args =>
        {
            Host.UnobserveIntersection(ObserverId(args[0]), ObservedElement(args[1], "IntersectionObserver", "unobserve"));
            return JsValue.Undefined;
        });
        NativeFunction(native, "ioDisconnect", args =>
        {
            Host.DisconnectIntersectionObserver(ObserverId(args[0]));
            return JsValue.Undefined;
        });
        NativeFunction(native, "ioTake", args => IntersectionEntries(Host.TakeIntersectionRecords(ObserverId(args[0]))));
        NativeFunction(native, "roCreate", args =>
        {
            var observer = args[0];
            var callback = args[1];
            return Host.CreateResizeObserver(new JintRealm.JintCallback(JsValue.Undefined, [], null)
            {
                Native = arguments => Engine.Call(callback, observer, [ResizeEntries((IReadOnlyList<ScriptResizeEntry>)arguments[0]!), observer]),
            });
        });
        NativeFunction(native, "roObserve", args =>
        {
            var box = TypeConverter.ToString(args[2]) switch
            {
                "border-box" => ScriptResizeBox.BorderBox,
                "device-pixel-content-box" => ScriptResizeBox.DevicePixelContentBox,
                _ => ScriptResizeBox.ContentBox,
            };
            Host.ObserveResize(ObserverId(args[0]), ObservedElement(args[1], "ResizeObserver", "observe"), box);
            return JsValue.Undefined;
        });
        NativeFunction(native, "roUnobserve", args =>
        {
            Host.UnobserveResize(ObserverId(args[0]), ObservedElement(args[1], "ResizeObserver", "unobserve"));
            return JsValue.Undefined;
        });
        NativeFunction(native, "roDisconnect", args =>
        {
            Host.DisconnectResizeObserver(ObserverId(args[0]));
            return JsValue.Undefined;
        });
        NativeFunction(native, "ric", args =>
        {
            var callback = args[0];
            return Host.RequestIdleCallback(new JintRealm.JintCallback(JsValue.Undefined, [], null)
            {
                Native = arguments => Engine.Call(_deliverIdle, JsValue.Undefined,
                    [callback, (bool)arguments[0]!, (double)arguments[1]!]),
            }, TypeConverter.ToNumber(args[1]));
        });
        NativeFunction(native, "cic", args =>
        {
            if (TypeConverter.ToNumber(args[0]) is var id and > 0 and <= int.MaxValue)
            {
                Host.CancelIdleCallback((int)id);
            }

            return JsValue.Undefined;
        });

        var factories = (ObjectInstance)Engine.Call(Engine.Evaluate(Engine.PrepareScript(ObserverSource, SourceUrl)), JsValue.Undefined,
            [native]);
        _intersectionEntry = factories.Get("intersectionEntry");
        _resizeEntry = factories.Get("resizeEntry");
        _deliverIdle = factories.Get("deliverIdle");
    }

    private static int ObserverId(JsValue value) => (int)TypeConverter.ToNumber(value);

    private Element ObservedElement(JsValue value, string type, string method) =>
        value is NodeWrapper { Node: Element element } wrapper && wrapper.Bindings == this
            ? element
            : throw TypeError($"Failed to execute '{method}' on '{type}': parameter 1 is not of type 'Element'.");

    private JsArray IntersectionEntries(IReadOnlyList<ScriptIntersectionEntry> entries) =>
        new(Engine, entries.Select(entry => Engine.Call(_intersectionEntry, JsValue.Undefined, [
            Wrap(entry.Target), entry.Time, entry.RootBounds is { } root ? Rect(root) : JsValue.Null, Rect(entry.BoundingClientRect),
            Rect(entry.IntersectionRect), entry.IsIntersecting, entry.IntersectionRatio,
        ])).ToArray());

    private JsArray ResizeEntries(IReadOnlyList<ScriptResizeEntry> entries) =>
        new(Engine, entries.Select(entry => Engine.Call(_resizeEntry, JsValue.Undefined, [
            Wrap(entry.Target), Rect(entry.ContentRect), Sizes(entry.BorderBoxSize), Sizes(entry.ContentBoxSize),
            Sizes(entry.DevicePixelContentBoxSize),
        ])).ToArray());

    private JsArray Sizes(Size size) => new(Engine, [size.Width, size.Height]);

    // The observer classes over the native functions. Runs once per realm after the window APIs (DOMRectReadOnly).
    private const string ObserverSource = """
        (function (native) {
          const define = (name, value) =>
            Object.defineProperty(globalThis, name, { value, writable: true, configurable: true, enumerable: false });
          const isNode = (value, type) => typeof value === 'object' && value !== null && value instanceof type;

          const parseMargin = (text) => {
            const parts = String(text).trim().split(/\s+/).filter(part => part.length > 0);
            if (parts.length > 4) throw native.domError('SyntaxError', "Failed to construct 'IntersectionObserver': Extra text found at the end of rootMargin.");
            const values = (parts.length ? parts : ['0px']).map(part => {
              const match = /^(-?(?:\d+\.?\d*|\.\d+))(px|%)$/.exec(part) ?? (part === '0' ? ['0', '0', 'px'] : null);
              if (!match) throw native.domError('SyntaxError', "Failed to construct 'IntersectionObserver': rootMargin must be specified in pixels or percent.");
              return [Number(match[1]), match[2] === '%'];
            });
            const [top, right = top, bottom = top, left = right] = values;
            return [top, right, bottom, left];
          };

          class IntersectionObserverEntry {
            #data;
            constructor(data) { this.#data = data; }
            get target() { return this.#data.target; }
            get time() { return this.#data.time; }
            get rootBounds() { return this.#data.rootBounds; }
            get boundingClientRect() { return this.#data.boundingClientRect; }
            get intersectionRect() { return this.#data.intersectionRect; }
            get isIntersecting() { return this.#data.isIntersecting; }
            get intersectionRatio() { return this.#data.intersectionRatio; }
            toJSON() { return { ...this.#data }; }
          }

          class IntersectionObserver {
            #id; #root; #rootMargin; #thresholds;
            constructor(callback, options = {}) {
              if (typeof callback !== 'function') throw new TypeError("Failed to construct 'IntersectionObserver': The callback provided as parameter 1 is not a function.");
              options = options ?? {};
              const root = options.root ?? null;
              if (root !== null && !isNode(root, Element) && !isNode(root, Document)) {
                throw new TypeError("Failed to construct 'IntersectionObserver': Failed to read the 'root' property from 'IntersectionObserverInit': The provided value is not of type '(Document or Element)'.");
              }
              const margin = parseMargin(options.rootMargin ?? '0px');
              let thresholds = options.threshold ?? 0;
              thresholds = (Array.isArray(thresholds) ? thresholds : [thresholds]).map(Number);
              if (thresholds.length === 0) thresholds = [0];
              for (const value of thresholds) {
                if (!(value >= 0 && value <= 1)) throw new RangeError("Failed to construct 'IntersectionObserver': Threshold values must be numbers between 0 and 1");
              }
              thresholds.sort((a, b) => a - b);
              this.#root = root;
              this.#rootMargin = margin.map(([value, percent]) => value + (percent ? '%' : 'px')).join(' ');
              this.#thresholds = Object.freeze(thresholds);
              this.#id = native.ioCreate(this, callback, root, margin.flat(), thresholds);
            }
            get root() { return this.#root; }
            get rootMargin() { return this.#rootMargin; }
            get thresholds() { return this.#thresholds; }
            observe(target) { native.ioObserve(this.#id, target); }
            unobserve(target) { native.ioUnobserve(this.#id, target); }
            disconnect() { native.ioDisconnect(this.#id); }
            takeRecords() { return native.ioTake(this.#id); }
          }

          class ResizeObserverSize {
            #inline; #block;
            constructor(inline, block) { this.#inline = inline; this.#block = block; }
            get inlineSize() { return this.#inline; }
            get blockSize() { return this.#block; }
          }

          class ResizeObserverEntry {
            #target; #contentRect; #border; #content; #device;
            constructor(target, contentRect, border, content, device) {
              this.#target = target; this.#contentRect = contentRect;
              this.#border = Object.freeze([new ResizeObserverSize(border[0], border[1])]);
              this.#content = Object.freeze([new ResizeObserverSize(content[0], content[1])]);
              this.#device = Object.freeze([new ResizeObserverSize(device[0], device[1])]);
            }
            get target() { return this.#target; }
            get contentRect() { return this.#contentRect; }
            get borderBoxSize() { return this.#border; }
            get contentBoxSize() { return this.#content; }
            get devicePixelContentBoxSize() { return this.#device; }
          }

          class ResizeObserver {
            #id;
            constructor(callback) {
              if (typeof callback !== 'function') throw new TypeError("Failed to construct 'ResizeObserver': The callback provided as parameter 1 is not a function.");
              this.#id = native.roCreate(this, callback);
            }
            observe(target, options = {}) {
              const box = String((options ?? {}).box ?? 'content-box');
              if (box !== 'content-box' && box !== 'border-box' && box !== 'device-pixel-content-box') {
                throw new TypeError("Failed to execute 'observe' on 'ResizeObserver': The provided value '" + box + "' is not a valid enum value of type ResizeObserverBoxOptions.");
              }
              native.roObserve(this.#id, target, box);
            }
            unobserve(target) { native.roUnobserve(this.#id, target); }
            disconnect() { native.roDisconnect(this.#id); }
          }

          class IdleDeadline {
            #deadline; #didTimeout;
            constructor(deadline, didTimeout) { this.#deadline = deadline; this.#didTimeout = didTimeout; }
            get didTimeout() { return this.#didTimeout; }
            timeRemaining() { return Math.max(0, this.#deadline - performance.now()); }
          }

          define('IntersectionObserver', IntersectionObserver);
          define('IntersectionObserverEntry', IntersectionObserverEntry);
          define('ResizeObserver', ResizeObserver);
          define('ResizeObserverEntry', ResizeObserverEntry);
          define('ResizeObserverSize', ResizeObserverSize);
          define('IdleDeadline', IdleDeadline);
          define('requestIdleCallback', function requestIdleCallback(callback, options = {}) {
            if (typeof callback !== 'function') throw new TypeError("Failed to execute 'requestIdleCallback' on 'Window': The callback provided as parameter 1 is not a function.");
            const timeout = Number((options ?? {}).timeout ?? 0);
            return native.ric(callback, Number.isFinite(timeout) ? timeout : 0);
          });
          define('cancelIdleCallback', function cancelIdleCallback(id) { native.cic(Number(id)); });

          return {
            intersectionEntry: (target, time, rootBounds, boundingClientRect, intersectionRect, isIntersecting, intersectionRatio) =>
              new IntersectionObserverEntry({ target, time, rootBounds, boundingClientRect, intersectionRect, isIntersecting, intersectionRatio }),
            resizeEntry: (target, contentRect, border, content, device) => new ResizeObserverEntry(target, contentRect, border, content, device),
            deliverIdle: (callback, didTimeout, remaining) => callback(new IdleDeadline(performance.now() + remaining, didTimeout)),
          };
        })
        """;
}
