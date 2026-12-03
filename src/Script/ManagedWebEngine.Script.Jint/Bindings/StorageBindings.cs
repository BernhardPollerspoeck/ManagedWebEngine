using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Web storage and cookies of a realm with a document (#1195): Storage (<c>localStorage</c>, <c>sessionStorage</c>) with
/// getItem, setItem, removeItem, clear, key, length and its items as named properties (a Proxy), StorageEvent with
/// <c>onstorage</c>, and <c>document.cookie</c>. The interfaces are written in JavaScript (<see cref="Source"/>, on top of
/// the DOM bindings' Event and DOMException); the areas, their quota and the cookies are the host's
/// (<see cref="IScriptHost.GetStorage"/>, <see cref="IScriptHost.GetCookie"/>, <see cref="IScriptHost.SetCookie"/>), and
/// the host reports the other documents' changes through <see cref="IScriptHost.SetStorageListener"/>.
/// </summary>
internal sealed class StorageBindings
{
    /// <summary>The script URL of the storage interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:storage-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    public StorageBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;

        var native = new JsObject(engine);
        native.Set("storage", Function("storage", (_, args) => Area(TypeConverter.ToBoolean(args[0]))));
        native.Set("getCookie", Function("getCookie", (_, _) => _host.GetCookie()));
        native.Set("setCookie", Function("setCookie", (_, args) =>
        {
            _host.SetCookie(TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        native.Set("listen", Function("listen", (_, args) =>
        {
            _host.SetStorageListener(new JintRealm.JintCallback(args[0], [], null));
            return JsValue.Undefined;
        }));
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, body);

    /// <summary>The area's operations as { keys(), get(key), set(key, value), remove(key), clear() }; null for none.</summary>
    private JsValue Area(bool session)
    {
        if (_host.GetStorage(session) is not { } area)
        {
            return JsValue.Null;
        }

        var operations = new JsObject(_engine);
        operations.Set("keys", Function("keys", (_, _) => new JsArray(_engine, [.. area.Keys.Select(k => (JsValue)k)])));
        operations.Set("get", Function("get", (_, args) => area.GetItem(TypeConverter.ToString(args[0])) is { } value ? value : JsValue.Null));
        operations.Set("set", Function("set", (_, args) => area.SetItem(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1]))));
        operations.Set("remove", Function("remove", (_, args) =>
        {
            area.RemoveItem(TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        operations.Set("clear", Function("clear", (_, _) =>
        {
            area.Clear();
            return JsValue.Undefined;
        }));
        return operations;
    }

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const areas = new WeakMap();
          const illegal = () => new TypeError('Illegal constructor');
          const A = (o) => { const a = areas.get(o); if (!a) throw new TypeError('Illegal invocation'); return a; };
          const need = (n, args, what) => {
            if (args.length < n) throw new TypeError(`Failed to execute '${what}' on 'Storage': ${n} argument${n > 1 ? 's' : ''} required, but only ${args.length} present.`);
          };

          // Storage: the methods on the prototype, the items as named properties of each instance (a Proxy over it).
          class Storage {
            constructor() { throw illegal(); }
            get length() { return A(this).keys().length; }
            key(index) {
              need(1, arguments, 'key');
              const keys = A(this).keys();
              index = Number(index) >>> 0;
              return index < keys.length ? keys[index] : null;
            }
            getItem(key) { need(1, arguments, 'getItem'); return A(this).get(String(key)); }
            setItem(key, value) {
              need(2, arguments, 'setItem');
              if (!A(this).set(String(key), String(value))) {
                throw new DOMException(`Failed to execute 'setItem' on 'Storage': Setting the value of '${String(key)}' exceeded the quota.`, 'QuotaExceededError');
              }
            }
            removeItem(key) { need(1, arguments, 'removeItem'); A(this).remove(String(key)); }
            clear() { A(this).clear(); }
          }
          Object.defineProperty(Storage.prototype, Symbol.toStringTag, { value: 'Storage', configurable: true });

          const isItem = (target, key) => typeof key === 'string' && !(key in Storage.prototype) && !(key in Object.prototype) && !Object.prototype.hasOwnProperty.call(target, key);
          function createStorage(area) {
            const target = Object.create(Storage.prototype);
            areas.set(target, area);
            const proxy = new Proxy(target, {
              get(t, key, receiver) {
                if (isItem(t, key)) { const value = area.get(key); if (value !== null) return value; }
                return Reflect.get(t, key, receiver === proxy ? t : receiver);
              },
              set(t, key, value, receiver) {
                if (typeof key !== 'string' || key in Storage.prototype && !Object.prototype.hasOwnProperty.call(t, key)) return Reflect.set(t, key, value, receiver === proxy ? t : receiver);
                Storage.prototype.setItem.call(proxy, key, value);
                return true;
              },
              has(t, key) { return (typeof key === 'string' && area.get(key) !== null) || Reflect.has(t, key); },
              deleteProperty(t, key) {
                if (typeof key === 'string' && area.get(key) !== null) { area.remove(key); return true; }
                return Reflect.deleteProperty(t, key);
              },
              ownKeys(t) { return [...new Set([...area.keys(), ...Reflect.ownKeys(t)])]; },
              getOwnPropertyDescriptor(t, key) {
                if (typeof key === 'string' && !Object.prototype.hasOwnProperty.call(t, key)) {
                  const value = area.get(key);
                  if (value !== null) return { value, writable: true, enumerable: true, configurable: true };
                }
                return Reflect.getOwnPropertyDescriptor(t, key);
              },
              defineProperty(t, key, descriptor) {
                if (typeof key === 'string' && 'value' in descriptor) { Storage.prototype.setItem.call(proxy, key, descriptor.value); return true; }
                return Reflect.defineProperty(t, key, descriptor);
              },
            });
            areas.set(proxy, area);
            return proxy;
          }

          const instances = {};
          function storage(kind) {
            if (!(kind in instances)) {
              const area = native.storage(kind === 'sessionStorage');
              if (area === null) {
                throw new DOMException(`Failed to read the '${kind}' property from 'Window': Access is denied for this document.`, 'SecurityError');
              }
              instances[kind] = createStorage(area);
            }
            return instances[kind];
          }
          for (const kind of ['localStorage', 'sessionStorage']) {
            Object.defineProperty(g, kind, { get() { return storage(kind); }, enumerable: true, configurable: true });
          }

          // StorageEvent, fired at the window when another document of the same origin changed an area.
          const events = new WeakMap();
          const E = (o) => events.get(o);
          class StorageEvent extends Event {
            constructor(type, init = {}) {
              if (arguments.length === 0) throw new TypeError("Failed to construct 'StorageEvent': 1 argument required, but only 0 present.");
              super(type, init);
              init = init || {};
              const text = (v) => v === undefined || v === null ? null : String(v);
              events.set(this, {
                key: text(init.key), oldValue: text(init.oldValue), newValue: text(init.newValue),
                url: init.url === undefined ? '' : String(init.url), storageArea: init.storageArea || null,
              });
            }
            get key() { return E(this).key; }
            get oldValue() { return E(this).oldValue; }
            get newValue() { return E(this).newValue; }
            get url() { return E(this).url; }
            get storageArea() { return E(this).storageArea; }
          }
          Object.defineProperty(StorageEvent.prototype, Symbol.toStringTag, { value: 'StorageEvent', configurable: true });

          let handler = null;
          Object.defineProperty(g, 'onstorage', {
            get() { return handler; },
            set(value) { handler = typeof value === 'function' || (typeof value === 'object' && value !== null) ? value : null; },
            enumerable: true, configurable: true,
          });
          native.listen((kind, key, oldValue, newValue, url) => {
            let area = null;
            try { area = storage(kind === 'session' ? 'sessionStorage' : 'localStorage'); } catch (e) { /* no area: no event */ return; }
            const event = new StorageEvent('storage', { key, oldValue, newValue, url, storageArea: area });
            if (typeof handler === 'function') {
              const listener = handler;
              const once = (e) => { g.removeEventListener('storage', once); if (listener.call(g, e) === false) e.preventDefault(); };
              g.addEventListener('storage', once);
            }
            g.dispatchEvent(event);
          });

          // document.cookie
          Object.defineProperty(Document.prototype, 'cookie', {
            get() { return native.getCookie(); },
            set(value) { native.setCookie(String(value)); },
            enumerable: true, configurable: true,
          });

          for (const [C, name] of [[Storage, 'Storage'], [StorageEvent, 'StorageEvent']]) {
            Object.defineProperty(g, name, { value: C, writable: true, enumerable: false, configurable: true });
          }
        })
        """;
}
