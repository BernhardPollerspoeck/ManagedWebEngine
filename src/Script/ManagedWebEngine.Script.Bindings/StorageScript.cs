namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// Web storage and cookies in JavaScript, shared by both script engines (contracts.md 9.102, #1493): Storage
/// (<c>localStorage</c>, <c>sessionStorage</c>, the items as named properties through a Proxy), StorageEvent with
/// <c>onstorage</c>, and <c>document.cookie</c>, on top of the realm's Event, Document and DOMException. The engine calls it
/// with its native operations: storage(session) (the area's keys, get, set, remove and clear, or null), getCookie,
/// setCookie and listen (the host's storage listener).
/// </summary>
public static class StorageScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:storage-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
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
