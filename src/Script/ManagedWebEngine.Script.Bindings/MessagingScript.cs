namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// Messaging in JavaScript, shared by both script engines (contracts.md 9.102, #1493): MessageChannel, MessagePort,
/// BroadcastChannel, structuredClone, window.postMessage, open, opener, parent, top, name and closed over the host's
/// windows, Worker, and in a dedicated worker's global scope postMessage, close, importScripts and name; ErrorEvent and
/// reportError where the engine's event classes have none. On top of the realm's EventTarget, Event, MessageEvent and
/// DOMException; the engine calls it with its native operations (the host's ports, channels, windows and workers by
/// handle, and the realm's structured clone) and gets back windowOf, makePort and the deliver functions.
/// </summary>
public static class MessagingScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:messaging-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source =
        """
        (native) => {
          'use strict';
          const KEY = {};
          const define = (name, value) =>
            Object.defineProperty(globalThis, name, { value, writable: true, enumerable: false, configurable: true });
          const isCallable = (value) => typeof value === 'function' || (typeof value === 'object' && value !== null);

          // The on* event handler properties: one listener per object and type that calls the current handler.
          const handlers = new WeakMap();
          const handlerProperty = (target, type, onSet) => {
            Object.defineProperty(target, 'on' + type, {
              configurable: true, enumerable: true,
              get() {
                const entry = (handlers.get(this ?? globalThis) || {})[type];
                return entry ? entry.value : null;
              },
              set(value) {
                const self = this ?? globalThis;
                let map = handlers.get(self);
                if (!map) handlers.set(self, map = {});
                if (!isCallable(value)) {
                  if (map[type]) map[type].value = null;
                  return;
                }
                if (!map[type]) {
                  const entry = map[type] = { value: null };
                  self.addEventListener(type, function (event) {
                    const handler = entry.value;
                    if (typeof handler === 'function') {
                      // The global's onerror is an OnErrorEventHandler (HTML 8.1.8.1): message, filename, lineno, colno, error.
                      const result = type === 'error' && self === globalThis && event instanceof ErrorEvent
                        ? handler.call(this, event.message, event.filename, event.lineno, event.colno, event.error)
                        : handler.call(this, event);
                      if (type === 'error' && result === true) event.preventDefault();
                    }
                  });
                }
                map[type].value = value;
                if (onSet) onSet(self);
              },
            });
          };

          const transferList = (transfer) => {
            if (transfer === undefined || transfer === null) return [];
            if (typeof transfer === 'object' && !(Symbol.iterator in transfer)) {
              return transfer.transfer === undefined ? [] : Array.from(transfer.transfer);
            }
            return Array.from(transfer);
          };

          const eventData = new WeakMap();
          // The one MessageEvent of the realm is defined with the WebSocket in the network bindings (installed before these).
          const MessageEvent = globalThis.MessageEvent;

          // An engine whose event classes bring ErrorEvent and reportError (Script.IL, #1475) keeps its own.
          const ownErrorEvent = typeof globalThis.ErrorEvent === 'function' ? globalThis.ErrorEvent : null;
          const ErrorEvent = ownErrorEvent ?? class ErrorEvent extends Event {
            constructor(type, init = {}) {
              if (arguments.length === 0) throw new TypeError("Failed to construct 'ErrorEvent': 1 argument required, but only 0 present.");
              super(type, init);
              init = init ?? {};
              eventData.set(this, {
                message: init.message === undefined ? '' : String(init.message),
                filename: init.filename === undefined ? '' : String(init.filename),
                lineno: init.lineno === undefined ? 0 : Number(init.lineno) >>> 0,
                colno: init.colno === undefined ? 0 : Number(init.colno) >>> 0,
                error: init.error === undefined ? null : init.error,
              });
            }
            get message() { return eventData.get(this).message; }
            get filename() { return eventData.get(this).filename; }
            get lineno() { return eventData.get(this).lineno; }
            get colno() { return eventData.get(this).colno; }
            get error() { return eventData.get(this).error; }
          };

          // Sends on a port; the transferred MessagePorts of this realm are neutered afterwards.
          const send = (handle, message, transfer) => {
            const list = transferList(transfer);
            native.post(handle, message, list);
            for (const item of list) {
              const state = portState.get(item);
              if (state && !state.closed) {
                state.closed = true;
                native.detach(state.handle);
              }
            }
          };

          const portState = new WeakMap();
          class MessagePort extends EventTarget {
            constructor(key, handle) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              portState.set(this, { handle, started: false, closed: false });
            }
            postMessage(message, transfer) {
              const state = portState.get(this);
              if (!state) throw new TypeError('Illegal invocation');
              if (transferList(transfer).includes(this)) {
                throw new DOMException("Failed to execute 'postMessage' on 'MessagePort': The port itself is in the transfer list.", 'DataCloneError');
              }
              if (state.closed) return;
              send(state.handle, message, transfer);
            }
            start() {
              const state = portState.get(this);
              if (!state) throw new TypeError('Illegal invocation');
              if (state.started || state.closed) return;
              state.started = true;
              native.start(state.handle, this);
            }
            close() {
              const state = portState.get(this);
              if (!state) throw new TypeError('Illegal invocation');
              if (state.closed) return;
              state.closed = true;
              native.closePort(state.handle);
            }
          }
          handlerProperty(MessagePort.prototype, 'message', (port) => port.start());
          handlerProperty(MessagePort.prototype, 'messageerror');

          const channelPorts = new WeakMap();
          class MessageChannel {
            constructor() {
              if (new.target === undefined) throw new TypeError("Failed to construct 'MessageChannel': Please use the 'new' operator.");
              const [port1, port2] = native.channel();
              channelPorts.set(this, { port1, port2 });
            }
            get port1() { return channelPorts.get(this).port1; }
            get port2() { return channelPorts.get(this).port2; }
          }

          const workerState = new WeakMap();
          class Worker extends EventTarget {
            constructor(url, options) {
              if (new.target === undefined) throw new TypeError("Failed to construct 'Worker': Please use the 'new' operator.");
              if (arguments.length === 0) throw new TypeError("Failed to construct 'Worker': 1 argument required, but only 0 present.");
              super();
              const href = native.resolve(String(url));
              if (href === null) throw new DOMException(`Failed to construct 'Worker': The URL '${url}' is invalid.`, 'SyntaxError');
              const type = options?.type === undefined ? 'classic' : String(options.type);
              if (type !== 'classic' && type !== 'module') {
                throw new TypeError(`Failed to construct 'Worker': The provided value '${type}' is not a valid enum value of type WorkerType.`);
              }
              const name = options?.name === undefined ? '' : String(options.name);
              const handle = native.startWorker(href, type === 'module', name, this);
              workerState.set(this, { handle, terminated: false });
              native.start(handle, this);
            }
            postMessage(message, transfer) {
              const state = workerState.get(this);
              if (!state) throw new TypeError('Illegal invocation');
              if (state.terminated) return;
              send(state.handle, message, transfer);
            }
            terminate() {
              const state = workerState.get(this);
              if (!state) throw new TypeError('Illegal invocation');
              if (state.terminated) return;
              state.terminated = true;
              native.terminate(state.handle);
            }
          }
          handlerProperty(Worker.prototype, 'message');
          handlerProperty(Worker.prototype, 'messageerror');
          handlerProperty(Worker.prototype, 'error');

          // BroadcastChannel (#1247): the host delivers to every other channel of the same name and origin in the engine.
          const broadcastState = new WeakMap();
          const B = (channel) => {
            const state = broadcastState.get(channel);
            if (!state) throw new TypeError('Illegal invocation');
            return state;
          };
          class BroadcastChannel extends EventTarget {
            constructor(name) {
              if (new.target === undefined) throw new TypeError("Failed to construct 'BroadcastChannel': Please use the 'new' operator.");
              if (arguments.length === 0) throw new TypeError("Failed to construct 'BroadcastChannel': 1 argument required, but only 0 present.");
              super();
              const channelName = String(name);
              broadcastState.set(this, { name: channelName, closed: false, handle: native.openChannel(channelName, this) });
            }
            get name() { return B(this).name; }
            postMessage(message) {
              const state = B(this);
              if (arguments.length === 0) throw new TypeError("Failed to execute 'postMessage' on 'BroadcastChannel': 1 argument required, but only 0 present.");
              if (state.closed) throw new DOMException("Failed to execute 'postMessage' on 'BroadcastChannel': Channel is closed", 'InvalidStateError');
              native.postChannel(state.handle, message);
            }
            close() {
              const state = B(this);
              if (state.closed) return;
              state.closed = true;
              native.closeChannel(state.handle);
            }
          }
          handlerProperty(BroadcastChannel.prototype, 'message');
          handlerProperty(BroadcastChannel.prototype, 'messageerror');
          Object.defineProperty(BroadcastChannel.prototype, Symbol.toStringTag, { value: 'BroadcastChannel', configurable: true });

          // structuredClone (#1247): the realm's structured clone, with transfer; the transferred MessagePorts of this realm
          // are neutered as by postMessage.
          function structuredClone(value, options) {
            if (arguments.length === 0) throw new TypeError("Failed to execute 'structuredClone': 1 argument required, but only 0 present.");
            if (options !== undefined && options !== null && typeof options !== 'object' && typeof options !== 'function') {
              throw new TypeError("Failed to execute 'structuredClone': The provided value is not of type 'StructuredSerializeOptions'.");
            }
            const transfer = options === undefined || options === null || options.transfer === undefined ? [] : Array.from(options.transfer);
            const result = native.clone(value, transfer);
            for (const item of transfer) {
              const state = portState.get(item);
              if (state && !state.closed) {
                state.closed = true;
                native.detach(state.handle);
              }
            }
            return result;
          }

          if (!ownErrorEvent) define('ErrorEvent', ErrorEvent);

          // reportError (HTML "report an exception", #1402): a cancelable ErrorEvent at the global; when nobody cancels it, the
          // console error of an uncaught exception (in a worker also the error event at the Worker object).
          if (!ownErrorEvent) define('reportError', function reportError(e) {
            if (arguments.length === 0) throw new TypeError("Failed to execute 'reportError': 1 argument required, but only 0 present.");
            let text;
            try { text = String(e); } catch { text = 'exception'; }
            const [filename, lineno, colno] = native.position();
            const event = new ErrorEvent('error', { message: 'Uncaught ' + text, filename, lineno, colno, error: e, cancelable: true });
            if (globalThis.dispatchEvent(event)) native.reportException(e, text, filename, lineno, colno);
          });
          define('MessagePort', MessagePort);
          define('MessageChannel', MessageChannel);
          define('BroadcastChannel', BroadcastChannel);
          define('structuredClone', structuredClone);

          // Windows (#1270): window.open, opener, name, closed, close and postMessage between the engine's top-level windows.
          // Another window is a small WindowProxy over a handle (0 is this realm's own window): closed, close, focus, blur,
          // name, opener, location (navigable), postMessage, parent, top, frames and length; its document is not reachable.
          // A frame's window (iframe.contentWindow, frames[i], #1324) is the same proxy.
          const proxies = new Map();
          const postArgs = (targetOrigin, transfer) =>
            targetOrigin !== null && typeof targetOrigin === 'object'
              ? [native.targetOrigin(targetOrigin.targetOrigin === undefined ? '/' : String(targetOrigin.targetOrigin)), targetOrigin.transfer || []]
              : [native.targetOrigin(targetOrigin === undefined ? '/' : String(targetOrigin)), transfer || []];
          const windowOf = (handle) => {
            if (handle === null || handle === undefined) return null;
            if (handle === 0) return globalThis;
            // An engine whose realms share one heap gives a window of this page of the same origin as its global object itself
            // (native.wDirect, the own engine), asked on every access since the window can navigate; Jint has no wDirect.
            const direct = native.wDirect && native.wDirect(handle);
            if (direct) return direct;
            let proxy = proxies.get(handle);
            if (proxy) return proxy;
            const navigate = (url) => native.wNavigate(handle, String(url));
            const location = Object.freeze({
              set href(url) { navigate(url); },
              assign(url) { navigate(url); },
              replace(url) { navigate(url); },
            });
            // A window of this page's frame tree goes through the realm's forwarder (#1325): full access while it is of the same
            // origin, this restricted window otherwise.
            let outer;
            proxy = {
              get closed() { return native.wClosed(handle); },
              close() { native.wClose(handle); },
              focus() {},
              blur() {},
              postMessage(message, targetOrigin, transfer) {
                const [origin, list] = postArgs(targetOrigin, transfer);
                native.wPost(handle, message, origin, list);
              },
              get location() { return location; },
              set location(url) { navigate(url); },
              get name() { return native.wName(handle); },
              get opener() { return windowOf(native.wOpener(handle)); },
              get window() { return outer; },
              get self() { return outer; },
              get frames() { return outer; },
              get length() { return native.wLength(handle); },
              get parent() { return windowOf(native.wParent(handle)) ?? outer; },
              get top() { return windowOf(native.wTop(handle)) ?? outer; },
            };
            Object.freeze(proxy);
            outer = native.wSamePage(handle) ? native.wForwarder(handle, proxy) : proxy;
            proxies.set(handle, outer);
            return outer;
          };

          if (native.scope === undefined) {
            define('Worker', Worker);
            define('open', function open(url, target, features) {
              return windowOf(native.openWindow(url === undefined ? '' : String(url),
                target === undefined || target === '' ? '_blank' : String(target), features === undefined ? '' : String(features)));
            });
            define('close', function close() { native.closeSelf(); });
            if (typeof globalThis.focus !== 'function') define('focus', function focus() {});
            if (typeof globalThis.blur !== 'function') define('blur', function blur() {});
            define('postMessage', function postMessage(message, targetOrigin, transfer) {
              if (arguments.length === 0) throw new TypeError("Failed to execute 'postMessage' on 'Window': 1 argument required, but only 0 present.");
              const [origin, list] = postArgs(targetOrigin, transfer);
              native.wPost(0, message, origin, list);
            });
            Object.defineProperty(globalThis, 'opener', {
              configurable: true, enumerable: true,
              get() { return windowOf(native.opener()); },
              set(value) {
                if (value === null) { native.disown(); return; }
                Object.defineProperty(globalThis, 'opener', { value, writable: true, enumerable: true, configurable: true });
              },
            });
            // The frame tree (#1287): parent and top are the window itself in a top-level document, the restricted proxy of the
            // embedding or top-level window in a frame; frames is the window. parent and frames are replaceable, top is not.
            const replaceable = (name, get) => Object.defineProperty(globalThis, name, {
              configurable: true, enumerable: true,
              get,
              set(value) { Object.defineProperty(globalThis, name, { value, writable: true, enumerable: true, configurable: true }); },
            });
            replaceable('parent', () => windowOf(native.parentWindow()) ?? globalThis);
            replaceable('frames', () => globalThis);
            Object.defineProperty(globalThis, 'top', {
              configurable: false, enumerable: true,
              get() { return windowOf(native.topWindow()) ?? globalThis; },
            });
            Object.defineProperty(globalThis, 'name', {
              configurable: true, enumerable: true,
              get() { return native.windowName(); },
              set(value) { native.setWindowName(String(value)); },
            });
            Object.defineProperty(globalThis, 'closed', { configurable: true, enumerable: true, get() { return native.selfClosed(); } });
            if (!Object.prototype.hasOwnProperty.call(globalThis, 'onmessage')) {
              handlerProperty(globalThis, 'message');
              handlerProperty(globalThis, 'messageerror');
            }
          } else {
            // A dedicated worker's global scope.
            let closing = false;
            define('postMessage', function postMessage(message, transfer) {
              if (closing) return;
              send(native.scope, message, transfer);
            });
            define('close', function close() {
              closing = true;
              native.closeScope();
            });
            define('importScripts', function importScripts(...urls) {
              const hrefs = urls.map((url) => {
                const href = native.resolve(String(url));
                if (href === null) throw new DOMException(`Failed to execute 'importScripts': The URL '${url}' is invalid.`, 'SyntaxError');
                return href;
              });
              for (const href of hrefs) native.importScript(href);
            });
            Object.defineProperty(globalThis, 'name', { value: native.name, writable: true, enumerable: true, configurable: true });
            handlerProperty(globalThis, 'error');
            handlerProperty(globalThis, 'message');
            handlerProperty(globalThis, 'messageerror');
            native.start(native.scope, globalThis);
          }

          return {
            windowOf,
            makePort: (handle) => new MessagePort(KEY, handle),
            deliver: (target, data, ports) => {
              target.dispatchEvent(new MessageEvent('message', { data, ports }));
            },
            deliverBroadcast: (target, data, failed) => {
              if (broadcastState.get(target).closed) return;
              target.dispatchEvent(failed ? new MessageEvent('messageerror', { data: null, origin: native.origin })
                : new MessageEvent('message', { data, origin: native.origin }));
            },
            deliverWindow: (data, origin, source, ports) => {
              globalThis.dispatchEvent(new MessageEvent('message', { data, origin, source: windowOf(source), ports }));
            },
            deliverError: (target, message, filename, lineno, colno) => {
              target.dispatchEvent(new ErrorEvent('error', { message, filename, lineno, colno, cancelable: true }));
            },
          };
        }
        """;
}
