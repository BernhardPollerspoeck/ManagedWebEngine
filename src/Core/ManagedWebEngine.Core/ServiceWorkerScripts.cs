namespace ManagedWebEngine.Core;

/// <summary>
/// The service worker and Cache API interfaces of script (#1199), written in JavaScript on top of the realm's standard
/// globals (EventTarget, Event, Request, Response, fetch, URL) and a few host functions Core defines before it runs them
/// (<see cref="ScriptRunner"/>, ServiceWorkers part). Each script takes its host functions and deletes their globals, so
/// page scripts never see them.
/// </summary>
internal static class ServiceWorkerScripts
{
    /// <summary>
    /// <c>caches</c>, <c>CacheStorage</c> and <c>Cache</c> (match, put, add, addAll, delete, keys) over the host function
    /// <c>__swCache(operation, cacheName, url, meta, body)</c> on the engine's cache store; bodies cross as binary strings.
    /// </summary>
    public const string Cache = """
        (() => {
          const host = globalThis.__swCache;
          delete globalThis.__swCache;
          if (typeof host !== 'function') return;
          const toBinary = (bytes) => { let s = ''; for (let i = 0; i < bytes.length; i += 8192) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192)); return s; };
          const fromBinary = (s) => { const b = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) b[i] = s.charCodeAt(i); return b; };
          const keyOf = (request) => new URL(request instanceof Request ? request.url : String(request), location.href).href.split('#')[0];
          const isGet = (request, options) => !(request instanceof Request) || request.method === 'GET' || !!(options && options.ignoreMethod);
          const toResponse = (d) => new Response([101, 204, 205, 304].includes(d.status) ? null : fromBinary(d.body), { status: d.status, statusText: d.statusText, headers: d.headers });
          class Cache {
            constructor(name) { this._name = name; }
            match(request, options) {
              try {
                if (!isGet(request, options)) return Promise.resolve(undefined);
                const found = host('match', this._name, keyOf(request), null, null);
                return Promise.resolve(found === null ? undefined : toResponse(JSON.parse(found)));
              } catch (e) { return Promise.reject(e); }
            }
            async put(request, response) {
              const key = keyOf(request);
              if (!isGet(request)) throw new TypeError(`Failed to execute 'put' on 'Cache': Request method '${request.method}' is unsupported`);
              if (!(response instanceof Response)) throw new TypeError("Failed to execute 'put' on 'Cache': parameter 2 is not of type 'Response'.");
              if (response.status === 206) throw new TypeError("Failed to execute 'put' on 'Cache': Partial response (status code 206) is unsupported");
              const bytes = new Uint8Array(await response.arrayBuffer());
              const headers = [];
              response.headers.forEach((value, name) => headers.push([name, value]));
              const meta = JSON.stringify({ status: response.status, statusText: response.statusText, url: response.url, headers });
              host('put', this._name, key, meta, toBinary(bytes));
            }
            add(request) { return this.addAll([request]); }
            async addAll(requests) {
              const list = Array.from(requests);
              const responses = await Promise.all(list.map((request) => fetch(request).then((response) => {
                if (!response.ok) throw new TypeError("Failed to execute 'addAll' on 'Cache': Request failed");
                return response;
              })));
              for (let i = 0; i < list.length; i++) await this.put(list[i], responses[i]);
            }
            delete(request, options) {
              try { return Promise.resolve(isGet(request, options) && host('delete', this._name, keyOf(request), null, null)); }
              catch (e) { return Promise.reject(e); }
            }
            keys() { return Promise.resolve(JSON.parse(host('keys', this._name, null, null, null)).map((url) => new Request(url))); }
          }
          class CacheStorage {
            open(name) { host('open', String(name), null, null, null); return Promise.resolve(new Cache(String(name))); }
            has(name) { return Promise.resolve(host('has', String(name), null, null, null)); }
            delete(name) { return Promise.resolve(host('deleteCache', String(name), null, null, null)); }
            keys() { return Promise.resolve(JSON.parse(host('names', null, null, null, null))); }
            async match(request, options) {
              for (const name of JSON.parse(host('names', null, null, null, null))) {
                const found = await new Cache(name).match(request, options);
                if (found) return found;
              }
              return undefined;
            }
          }
          const caches = new CacheStorage();
          Object.defineProperty(globalThis, 'caches', { get() { return caches; }, configurable: true, enumerable: true });
          globalThis.Cache = Cache;
          globalThis.CacheStorage = CacheStorage;
        })();
        """;

    /// <summary>
    /// The page side: <c>navigator.serviceWorker</c> (register, getRegistration, ready, controller, controllerchange),
    /// ServiceWorkerRegistration (scope, installing, waiting, active, update, unregister) and ServiceWorker (scriptURL, state,
    /// statechange). The objects read the engine's state when they are asked; the host settles register and update
    /// with <c>__swSettle(id, error, value)</c> and tells of changes with <c>__swNotify(type)</c>, hidden globals it calls as scripts.
    /// </summary>
    public const string Page = """
        (() => {
          const host = {
            register: globalThis.__swRegister, registration: globalThis.__swRegistration, controller: globalThis.__swController,
            update: globalThis.__swUpdate, unregister: globalThis.__swUnregister, events: globalThis.__swEvents,
          };
          for (const name of ['__swRegister', '__swRegistration', '__swController', '__swUpdate', '__swUnregister', '__swEvents']) delete globalThis[name];
          const workers = new Map();
          const registrations = new Map();
          const pending = new Map();
          let lastPending = 0;
          const pend = (settle) => { pending.set(++lastPending, settle); return lastPending; };
          Object.defineProperty(globalThis, '__swSettle', { value: (id, error, value) => { const settle = pending.get(id); pending.delete(id); if (settle) settle(error, value); } });
          class ServiceWorker extends EventTarget {
            constructor(d) { super(); this._scriptURL = d.scriptURL; this._state = d.state; }
            get scriptURL() { return this._scriptURL; }
            get state() { return this._state; }
            postMessage() {}
          }
          const worker = (d) => {
            if (!d) return null;
            let w = workers.get(d.id);
            if (!w) workers.set(d.id, w = new ServiceWorker(d));
            else if (w._state !== d.state) { w._state = d.state; w.dispatchEvent(new Event('statechange')); }
            return w;
          };
          const snapshot = (scope) => {
            const d = JSON.parse(host.registration(scope, true));
            if (d) { worker(d.installing); worker(d.waiting); worker(d.active); }
            return d;
          };
          class ServiceWorkerRegistration extends EventTarget {
            constructor(scope) { super(); this._scope = scope; }
            get scope() { return this._scope; }
            get installing() { const d = snapshot(this._scope); return d ? worker(d.installing) : null; }
            get waiting() { const d = snapshot(this._scope); return d ? worker(d.waiting) : null; }
            get active() { const d = snapshot(this._scope); return d ? worker(d.active) : null; }
            update() { return new Promise((resolve, reject) => host.update(this._scope, pend((error) => error ? reject(new TypeError(error)) : resolve(this)))); }
            unregister() { return Promise.resolve(host.unregister(this._scope)); }
          }
          const registration = (scope) => {
            let r = registrations.get(scope);
            if (!r) registrations.set(scope, r = new ServiceWorkerRegistration(scope));
            return r;
          };
          let resolveReady;
          const ready = new Promise((resolve) => { resolveReady = resolve; });
          const checkReady = () => {
            const d = JSON.parse(host.registration(location.href, false));
            if (d && d.active && (d.active.state === 'activating' || d.active.state === 'activated')) resolveReady(registration(d.scope));
          };
          let oncontrollerchange = null;
          class ServiceWorkerContainer extends EventTarget {
            get controller() { return worker(JSON.parse(host.controller())); }
            get ready() { return ready; }
            get oncontrollerchange() { return oncontrollerchange; }
            set oncontrollerchange(value) { oncontrollerchange = typeof value === 'function' ? value : null; }
            register(url, options) {
              return new Promise((resolve, reject) => {
                let script, scope;
                try {
                  script = new URL(String(url), location.href).href;
                  scope = new URL(options && options.scope !== undefined ? String(options.scope) : './', script).href;
                } catch (e) { reject(new TypeError("Failed to register a ServiceWorker: The URL is invalid.")); return; }
                host.register(script, scope, pend((error, registered) => error ? reject(new TypeError(`Failed to register a ServiceWorker: ${error}`)) : resolve(registration(registered))));
              });
            }
            getRegistration(url) {
              if (url === undefined) url = location.href;
              const d = JSON.parse(host.registration(new URL(String(url), location.href).href, false));
              return Promise.resolve(d ? registration(d.scope) : undefined);
            }
          }
          const container = new ServiceWorkerContainer();
          container.addEventListener('controllerchange', (event) => { if (oncontrollerchange) oncontrollerchange.call(container, event); });
          Object.defineProperty(globalThis, '__swNotify', { value: (type) => {
            for (const scope of registrations.keys()) snapshot(scope);
            if (type === 'controllerchange') container.dispatchEvent(new Event('controllerchange'));
            checkReady();
          } });
          host.events();
          checkReady();
          Object.defineProperty(navigator, 'serviceWorker', { get() { return container; }, configurable: true, enumerable: true });
          globalThis.ServiceWorker = ServiceWorker;
          globalThis.ServiceWorkerRegistration = ServiceWorkerRegistration;
          globalThis.ServiceWorkerContainer = ServiceWorkerContainer;
        })();
        """;

    /// <summary>
    /// The worker side: ExtendableEvent (waitUntil), FetchEvent (request, respondWith), the oninstall, onactivate and onfetch
    /// handlers, <c>registration.scope</c>, <c>skipWaiting()</c> and <c>clients.claim()</c>. Once set up it calls <c>__swReady()</c>; the
    /// dispatcher <c>__swDispatch(type, id, json)</c> (a hidden global Core calls as a script) fires an event and reports its outcome with <c>__swDone(id, kind, meta, body)</c>: ok or failed for
    /// install and activate (all waitUntil promises), fallback (no respondWith: to the network), response (status, headers
    /// and body) or failed for fetch.
    /// </summary>
    public const string Worker = """
        (() => {
          const done = globalThis.__swDone, ready = globalThis.__swReady, skipWaiting = globalThis.__swSkipWaiting;
          const claim = globalThis.__swClaim, scope = globalThis.__swScope;
          for (const name of ['__swDone', '__swReady', '__swSkipWaiting', '__swClaim', '__swScope']) delete globalThis[name];
          const toBinary = (bytes) => { let s = ''; for (let i = 0; i < bytes.length; i += 8192) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192)); return s; };
          const reason = (e) => String(e && e.message !== undefined ? e.message : e);
          class ExtendableEvent extends Event {
            constructor(type, init) { super(type, init || {}); this._promises = []; }
            waitUntil(promise) { this._promises.push(Promise.resolve(promise)); }
          }
          class FetchEvent extends ExtendableEvent {
            constructor(type, init) { super(type, init || {}); this._request = (init || {}).request; this._response = null; this._responded = false; }
            get request() { return this._request; }
            get clientId() { return ''; }
            respondWith(response) {
              if (this._responded) throw new DOMException("Failed to execute 'respondWith' on 'FetchEvent': The event has already been responded to.", 'InvalidStateError');
              this._responded = true;
              this._response = Promise.resolve(response);
            }
          }
          globalThis.ExtendableEvent = ExtendableEvent;
          globalThis.FetchEvent = FetchEvent;
          for (const type of ['install', 'activate', 'fetch']) {
            let handler = null;
            self.addEventListener(type, (event) => { if (handler) handler.call(self, event); });
            Object.defineProperty(self, 'on' + type, { get() { return handler; }, set(value) { handler = typeof value === 'function' ? value : null; }, configurable: true });
          }
          self.registration = Object.freeze({ scope });
          self.skipWaiting = () => { skipWaiting(); return Promise.resolve(); };
          self.clients = Object.freeze({ claim() { claim(); return Promise.resolve(); }, matchAll() { return Promise.resolve([]); } });
          ready();
          Object.defineProperty(globalThis, '__swDispatch', { value: (type, id, json) => {
            if (type === 'fetch') {
              const data = JSON.parse(json);
              const init = { method: data.method, headers: data.headers, credentials: data.credentials };
              if (data.body !== null && data.method !== 'GET' && data.method !== 'HEAD') {
                const bytes = new Uint8Array(data.body.length);
                for (let i = 0; i < data.body.length; i++) bytes[i] = data.body.charCodeAt(i);
                init.body = bytes;
              }
              const request = new Request(data.url, init);
              Object.defineProperty(request, 'mode', { value: data.mode });
              Object.defineProperty(request, 'destination', { value: data.destination });
              const event = new Event('fetch', { cancelable: true });
              const state = { promises: [], responded: false, response: null };
              Object.defineProperties(event, {
                request: { value: request }, clientId: { value: '' },
                waitUntil: { value: (promise) => { state.promises.push(Promise.resolve(promise)); } },
                respondWith: { value: (response) => {
                  if (state.responded) throw new DOMException("Failed to execute 'respondWith' on 'FetchEvent': The event has already been responded to.", 'InvalidStateError');
                  state.responded = true;
                  state.response = Promise.resolve(response);
                } },
              });
              self.dispatchEvent(event);
              if (!state.responded) { done(id, 'fallback', null, null); return; }
              state.response.then(async (response) => {
                if (!(response instanceof Response) || response.type === 'error') throw new TypeError('The value given to respondWith() is no Response.');
                const bytes = new Uint8Array(await response.arrayBuffer());
                const headers = [];
                response.headers.forEach((value, name) => headers.push([name, value]));
                done(id, 'response', JSON.stringify({ status: response.status, statusText: response.statusText, url: response.url, headers }), toBinary(bytes));
              }).catch((e) => done(id, 'failed', reason(e), null));
              return;
            }
            const event = new Event(type);
            const promises = [];
            Object.defineProperty(event, 'waitUntil', { value: (promise) => { promises.push(Promise.resolve(promise)); } });
            self.dispatchEvent(event);
            Promise.all(promises).then(() => done(id, 'ok', null, null), (e) => done(id, 'failed', reason(e), null));
          } });
        })();
        """;
}
