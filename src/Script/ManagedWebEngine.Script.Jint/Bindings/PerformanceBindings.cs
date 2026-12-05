using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The <c>performance</c> object of windows and workers (#1288): High Resolution Time (<c>now</c>, <c>timeOrigin</c>,
/// <c>toJSON</c>), the Performance Timeline (<c>getEntries*</c>, PerformanceEntry, PerformanceObserver with its entry
/// list) and User Timing Level 3 (<c>mark</c>, <c>measure</c>, <c>clearMarks</c>, <c>clearMeasures</c>, PerformanceMark
/// and PerformanceMeasure). The interfaces are written in JavaScript (<see cref="Source"/>); this class gives them the
/// realm's clock, its structured clone for <c>detail</c>, a task for the observers' callbacks and the report of a
/// callback's exception. Only <c>mark</c> and <c>measure</c> entries exist: no navigation, resource or paint timing.
/// </summary>
internal sealed class PerformanceBindings
{
    /// <summary>The script URL of the performance interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:performance-bindings";

    private readonly Engine _engine;

    public PerformanceBindings(Engine engine, IScriptHost host, JintRealm realm, Action<JavaScriptException> reportUncaught, bool window)
    {
        _engine = engine;

        // The time origin: when the realm was created (a worker's realm when the worker starts), as a monotonic clock for
        // now() and as Unix milliseconds for timeOrigin.
        var origin = System.Diagnostics.Stopwatch.GetTimestamp();
        var timeOrigin = (DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalMilliseconds;

        var native = new JsObject(engine);
        native.Set("now", Function("now", (_, _) => System.Diagnostics.Stopwatch.GetElapsedTime(origin).TotalMilliseconds));
        native.Set("timeOrigin", timeOrigin);
        native.Set("window", window);
        native.Set("clone", Function("clone", (_, args) =>
        {
            try
            {
                return realm.DeserializeValue(realm.SerializeValue(args[0], []), out JsValue[] _);
            }
            catch (DomException exception)
            {
                // A DataCloneError DOMException; a plain Error in a realm without DOMException (test262's).
                throw _engine.GetValue("DOMException") is global::Jint.Native.Function.Function constructor
                    ? new JavaScriptException(_engine.Construct(constructor, new JsString(exception.Message), new JsString(exception.Name)))
                    : new JavaScriptException(_engine.Intrinsics.Error, exception.Message);
            }
        }));
        native.Set("queueTask", Function("queueTask", (_, args) =>
        {
            // The performance timeline task source: a task of the realm's event loop, after the running script.
            host.SetTimer(new JintRealm.JintCallback(args[0], [], null), 0, repeat: false);
            return JsValue.Undefined;
        }));
        native.Set("invoke", Function("invoke", (_, args) =>
        {
            // An observer's callback that throws is reported and does not stop the other observers' callbacks.
            try
            {
                _engine.Call(args[0], args[1], [args[2], args[1], args[3]]);
            }
            catch (JavaScriptException exception)
            {
                reportUncaught(exception);
            }

            return JsValue.Undefined;
        }));
        engine.Call(engine.Evaluate(Prepared), JsValue.Undefined, [native]);
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, body);

    // Parsed once per process: every realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const KEY = {};
          const g = globalThis;
          const define = (name, value) =>
            Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const domException = (message, name) => typeof g.DOMException === 'function' ? new g.DOMException(message, name) : new Error(message);
          const Base = typeof g.EventTarget === 'function' ? g.EventTarget : Object;

          // The read-only attributes of PerformanceTiming: no mark of a window may have their names (User Timing 3, 3.1.1).
          const timingNames = ['navigationStart', 'unloadEventStart', 'unloadEventEnd', 'redirectStart', 'redirectEnd', 'fetchStart',
            'domainLookupStart', 'domainLookupEnd', 'connectStart', 'connectEnd', 'secureConnectionStart', 'requestStart', 'responseStart',
            'responseEnd', 'domLoading', 'domInteractive', 'domContentLoadedEventStart', 'domContentLoadedEventEnd', 'domComplete',
            'loadEventStart', 'loadEventEnd'];
          const supported = Object.freeze(['mark', 'measure']);

          // The performance entry buffer (marks and measures, unlimited), the registered observers and the task flag.
          let buffer = [];
          const observers = [];
          let taskQueued = false;

          const byStartTime = (list) => list.map((e, i) => [e, i]).sort((a, b) => a[0].startTime - b[0].startTime || a[1] - b[1]).map((p) => p[0]);
          const filter = (list, name, type) => byStartTime(list.filter((e) =>
            (name === undefined || e.name === name) && (type === undefined || e.entryType === type)));
          const timeStamp = (value, what) => {
            const number = Number(value);
            if (!Number.isFinite(number)) throw new TypeError(`Failed to execute '${what}': The provided double value is non-finite.`);
            return number;
          };

          const entryState = new WeakMap();
          const state = (entry) => {
            const s = entryState.get(entry);
            if (!s) throw new TypeError('Illegal invocation');
            return s;
          };

          class PerformanceEntry {
            constructor(key, name, entryType, startTime, duration, detail) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              entryState.set(this, { name, entryType, startTime, duration, detail });
            }
            get name() { return state(this).name; }
            get entryType() { return state(this).entryType; }
            get startTime() { return state(this).startTime; }
            get duration() { return state(this).duration; }
            toJSON() {
              const s = state(this);
              return { name: s.name, entryType: s.entryType, startTime: s.startTime, duration: s.duration };
            }
          }

          const markEntry = (name, options, what) => {
            name = String(name);
            if (native.window && timingNames.includes(name)) {
              throw domException(`Failed to execute '${what}': '${name}' is part of the PerformanceTiming interface, and cannot be used as a mark name.`, 'SyntaxError');
            }
            options = options ?? {};
            let startTime;
            if (options.startTime !== undefined) {
              startTime = timeStamp(options.startTime, what);
              if (startTime < 0) throw new TypeError(`Failed to execute '${what}': '${name}' cannot have a negative start time.`);
            } else {
              startTime = native.now();
            }
            const detail = options.detail === undefined || options.detail === null ? null : native.clone(options.detail);
            return [name, startTime, detail];
          };

          class PerformanceMark extends PerformanceEntry {
            constructor(markName, markOptions) {
              if (arguments.length === 0) throw new TypeError("Failed to construct 'PerformanceMark': 1 argument required, but only 0 present.");
              const [name, startTime, detail] = markEntry(markName, markOptions, "construct 'PerformanceMark");
              super(KEY, name, 'mark', startTime, 0, detail);
            }
            get detail() { return state(this).detail; }
          }

          class PerformanceMeasure extends PerformanceEntry {
            constructor(key, name, startTime, duration, detail) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super(KEY, name, 'measure', startTime, duration, detail);
            }
            get detail() { return state(this).detail; }
          }

          class PerformanceObserverEntryList {
            #entries;
            constructor(key, entries) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              this.#entries = entries;
            }
            getEntries() { return filter(this.#entries); }
            getEntriesByType(type) { return filter(this.#entries, undefined, String(type)); }
            getEntriesByName(name, type) { return filter(this.#entries, String(name), type === undefined ? undefined : String(type)); }
          }

          // Queue the PerformanceObserver task (Performance Timeline, 4.1): one task delivers every observer's buffer.
          const queueObserverTask = () => {
            if (taskQueued) return;
            taskQueued = true;
            native.queueTask(() => {
              taskQueued = false;
              for (const observer of observers.slice()) {
                const s = observerState.get(observer);
                if (s.buffer.length === 0) continue;
                const entries = s.buffer;
                s.buffer = [];
                const options = {};
                if (s.dropped !== null) {
                  options.droppedEntriesCount = s.dropped;
                  s.dropped = null;
                }
                native.invoke(s.callback, observer, new PerformanceObserverEntryList(KEY, entries), options);
              }
            });
          };

          // Queue a PerformanceEntry (Performance Timeline, 4.2), and add it to the performance entry buffer.
          const queueEntry = (entry) => {
            for (const observer of observers) {
              const s = observerState.get(observer);
              if (s.options.some((o) => o.type === entry.entryType || (o.entryTypes && o.entryTypes.includes(entry.entryType)))) {
                s.buffer.push(entry);
              }
            }
            buffer.push(entry);
            queueObserverTask();
          };

          const observerState = new WeakMap();
          const observerOf = (observer) => {
            const s = observerState.get(observer);
            if (!s) throw new TypeError('Illegal invocation');
            return s;
          };

          class PerformanceObserver {
            constructor(callback) {
              if (typeof callback !== 'function') {
                throw new TypeError("Failed to construct 'PerformanceObserver': The callback provided as parameter 1 is not a function.");
              }
              observerState.set(this, { callback, buffer: [], options: [], kind: null, dropped: null });
            }
            static get supportedEntryTypes() { return supported; }
            observe(options) {
              const s = observerOf(this);
              options = options ?? {};
              const what = "Failed to execute 'observe' on 'PerformanceObserver': ";
              const hasTypes = options.entryTypes !== undefined;
              const hasType = options.type !== undefined;
              if (!hasTypes && !hasType) throw new TypeError(what + "either an 'entryTypes' or 'type' member must be present.");
              if (hasTypes && (hasType || options.buffered !== undefined)) {
                throw new TypeError(what + "An observe() call must not include both entryTypes and type or buffered arguments.");
              }
              const kind = hasTypes ? 'multiple' : 'single';
              if (s.kind !== null && s.kind !== kind) {
                throw domException(what + 'You cannot change the type of a PerformanceObserver from ' +
                  (s.kind === 'single' ? "'type' to 'entryTypes'." : "'entryTypes' to 'type'."), 'InvalidModificationError');
              }
              if (kind === 'multiple') {
                const types = Array.from(options.entryTypes, String).filter((t) => supported.includes(t));
                if (types.length === 0) return;
                s.kind = kind;
                s.options = [{ entryTypes: types }];
              } else {
                const type = String(options.type);
                if (!supported.includes(type)) return;
                s.kind = kind;
                const index = s.options.findIndex((o) => o.type === type);
                if (index >= 0) s.options[index] = { type };
                else s.options.push({ type });
                // The buffered entries only when the type is new for this observer: observing it again does not repeat them.
                if (options.buffered && index < 0) {
                  s.buffer.push(...filter(buffer, undefined, type));
                  s.dropped = 0;
                  queueObserverTask();
                }
              }
              if (!observers.includes(this)) observers.push(this);
            }
            disconnect() {
              const s = observerOf(this);
              const index = observers.indexOf(this);
              if (index >= 0) observers.splice(index, 1);
              s.buffer = [];
              s.options = [];
              s.kind = null;
            }
            takeRecords() {
              const s = observerOf(this);
              const records = s.buffer;
              s.buffer = [];
              return records;
            }
          }

          // Convert a mark to a timestamp (User Timing 3, 3.1.4).
          const markTime = (mark) => {
            if (typeof mark === 'number') {
              if (mark < 0) throw new TypeError(`Failed to execute 'measure' on 'Performance': '${mark}' cannot be negative.`);
              return mark;
            }
            const name = String(mark);
            if (native.window && timingNames.includes(name)) {
              if (name === 'navigationStart') return 0;
              throw domException(`Failed to execute 'measure' on 'Performance': '${name}' is empty: either the event hasn't happened yet, or it would provide cross-origin timing information.`, 'InvalidAccessError');
            }
            for (let i = buffer.length - 1; i >= 0; i--) {
              const e = buffer[i];
              if (e.entryType === 'mark' && e.name === name) return e.startTime;
            }
            throw domException(`Failed to execute 'measure' on 'Performance': The mark '${name}' does not exist.`, 'SyntaxError');
          };
          const union = (value) => typeof value === 'number' || typeof value === 'boolean' ? Number(value) : String(value);

          class Performance extends Base {
            constructor(key) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
            }
            now() { return native.now(); }
            get timeOrigin() { return native.timeOrigin; }
            toJSON() { return { timeOrigin: native.timeOrigin }; }
            getEntries() { return filter(buffer); }
            getEntriesByType(type) { return filter(buffer, undefined, String(type)); }
            getEntriesByName(name, type) { return filter(buffer, String(name), type === undefined ? undefined : String(type)); }
            mark(markName, markOptions) {
              if (arguments.length === 0) throw new TypeError("Failed to execute 'mark' on 'Performance': 1 argument required, but only 0 present.");
              const [name, startTime, detail] = markEntry(markName, markOptions, "mark' on 'Performance");
              const entry = Reflect.construct(PerformanceEntry, [KEY, name, 'mark', startTime, 0, detail], PerformanceMark);
              queueEntry(entry);
              return entry;
            }
            measure(measureName, startOrMeasureOptions = {}, endMark) {
              if (arguments.length === 0) throw new TypeError("Failed to execute 'measure' on 'Performance': 1 argument required, but only 0 present.");
              const name = String(measureName);
              const isOptions = startOrMeasureOptions === null || typeof startOrMeasureOptions === 'object' || typeof startOrMeasureOptions === 'function';
              const options = isOptions ? (startOrMeasureOptions ?? {}) : null;
              const start = options?.start, end = options?.end, duration = options?.duration, detail = options?.detail;
              const nonEmpty = options !== null && (start !== undefined || end !== undefined || duration !== undefined || detail !== undefined);
              const what = "Failed to execute 'measure' on 'Performance': ";
              if (nonEmpty) {
                if (endMark !== undefined) throw new TypeError(what + "If a non-empty PerformanceMeasureOptions object was passed, |end_mark| must not be passed.");
                if (start === undefined && end === undefined) throw new TypeError(what + "If a non-empty PerformanceMeasureOptions object was passed, at least one of its 'start' or 'end' properties must be present.");
                if (start !== undefined && end !== undefined && duration !== undefined) throw new TypeError(what + "If a non-empty PerformanceMeasureOptions object was passed, it must not have all of its 'start', 'duration', and 'end' properties defined");
              }
              const durationOf = () => {
                const d = timeStamp(duration, "measure' on 'Performance");
                if (d < 0) throw new TypeError(what + "'duration' cannot be negative.");
                return d;
              };
              let endTime;
              if (endMark !== undefined) endTime = markTime(String(endMark));
              else if (nonEmpty && end !== undefined) endTime = markTime(union(end));
              else if (nonEmpty && start !== undefined && duration !== undefined) endTime = markTime(union(start)) + durationOf();
              else endTime = native.now();
              let startTime;
              if (nonEmpty && start !== undefined) startTime = markTime(union(start));
              else if (nonEmpty && duration !== undefined && end !== undefined) startTime = endTime - durationOf();
              else if (!isOptions) startTime = markTime(String(startOrMeasureOptions));
              else startTime = 0;
              const cloned = nonEmpty && detail !== undefined && detail !== null ? native.clone(detail) : null;
              const entry = new PerformanceMeasure(KEY, name, startTime, endTime - startTime, cloned);
              queueEntry(entry);
              return entry;
            }
            clearMarks(markName) {
              buffer = buffer.filter((e) => e.entryType !== 'mark' || (markName !== undefined && e.name !== String(markName)));
            }
            clearMeasures(measureName) {
              buffer = buffer.filter((e) => e.entryType !== 'measure' || (measureName !== undefined && e.name !== String(measureName)));
            }
          }

          for (const [name, value] of Object.entries({ Performance, PerformanceEntry, PerformanceMark, PerformanceMeasure,
            PerformanceObserver, PerformanceObserverEntryList })) {
            Object.defineProperty(value.prototype, Symbol.toStringTag, { value: name, configurable: true });
            define(name, value);
          }
          Object.defineProperty(g, 'performance', { value: new Performance(KEY), writable: true, enumerable: true, configurable: true });
        })
        """;
}
