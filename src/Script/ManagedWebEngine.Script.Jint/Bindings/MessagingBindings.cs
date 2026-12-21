using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Workers and messaging of a realm with the DOM bindings' events: Worker, MessageChannel, MessagePort, MessageEvent and
/// ErrorEvent, BroadcastChannel and structuredClone (#1247), and in a worker's global scope postMessage, onmessage, close,
/// importScripts and name. The interfaces are
/// written in JavaScript (<see cref="Source"/>, on top of EventTarget, Event and DOMException); this class gives them the
/// native operations: the host's ports and workers by number, and the structured clone of the realm.
/// </summary>
internal sealed class MessagingBindings
{
    /// <summary>The script URL of the messaging interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:messaging-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly JintRealm _realm;
    private readonly string _baseUrl;
    private readonly Dictionary<int, IScriptMessagePort> _ports = [];
    private readonly Dictionary<int, IScriptWorker> _workers = [];
    private readonly Dictionary<int, IScriptBroadcastChannel> _channels = [];
    private readonly ConditionalWeakTable<ObjectInstance, IScriptMessagePort> _portObjects = new();
    private readonly JsValue _makePort;
    private readonly JsValue _deliver;
    private readonly JsValue _deliverError;
    private readonly JsValue _deliverBroadcast;
    private readonly JsValue _deliverWindow;
    private readonly JsValue _windowOf;
    private readonly Dictionary<int, IScriptWindow> _windows = [];
    private readonly Dictionary<IScriptWindow, int> _windowHandles = new(ReferenceEqualityComparer.Instance);
    private int _lastHandle;

    public MessagingBindings(Engine engine, IScriptHost host, JintRealm realm, string baseUrl, ScriptWorkerScope? worker)
    {
        _engine = engine;
        _host = host;
        _realm = realm;
        _baseUrl = baseUrl;

        var native = new JsObject(engine);
        native.Set("post", Function("post", Post));
        native.Set("start", Function("start", Start));
        native.Set("closePort", Function("closePort", (_, args) =>
        {
            if (_ports.Remove(Handle(args), out var port))
            {
                port.Close();
            }

            return JsValue.Undefined;
        }));
        native.Set("detach", Function("detach", (_, args) =>
        {
            // A transferred port: it no longer belongs to this realm; its messages wait for the realm it went to.
            if (_ports.Remove(Handle(args), out var port))
            {
                _host.StartPort(port, null);
            }

            return JsValue.Undefined;
        }));
        native.Set("channel", Function("channel", (_, _) =>
        {
            var (port1, port2) = _host.CreateMessageChannel();
            return new JsArray(_engine, [CreatePort(port1), CreatePort(port2)]);
        }));
        native.Set("resolve", Function("resolve", (_, args) =>
            Url.TryParse(TypeConverter.ToString(args[0]), Url.TryParse(_baseUrl, null, out var b) ? b : null, out var url)
                ? new JsString(url!.Href)
                : JsValue.Null));
        native.Set("startWorker", Function("startWorker", StartWorker));
        native.Set("origin", Url.TryParse(_baseUrl, null, out var own) ? own!.Origin.Serialize() : "null");
        native.Set("clone", Function("clone", (_, args) =>
        {
            // structuredClone: StructuredSerializeWithTransfer, then StructuredDeserializeWithTransfer in the same realm.
            var transfer = args.Length > 1 && args[1] is JsArray list ? list.ToArray() : [];
            return _realm.DeserializeValue(_realm.SerializeValue(args.Length > 0 ? args[0] : JsValue.Undefined, transfer), out JsValue[] ports);
        }));
        // reportError (#1402): the caller's script position, and the console report of an error event nobody canceled.
        native.Set("position", Function("position", (_, _) =>
        {
            var (url, line, column) = _realm.CallerLocation();
            return new JsArray(_engine, [url, line, column]);
        }));
        native.Set("reportException", Function("reportException", (_, args) =>
        {
            _realm.ReportException(args[0], TypeConverter.ToString(args[1]), TypeConverter.ToString(args[2]), TypeConverter.ToInt32(args[3]),
                TypeConverter.ToInt32(args[4]));
            return JsValue.Undefined;
        }));
        native.Set("openChannel", Function("openChannel", OpenChannel));
        native.Set("postChannel", Function("postChannel", (_, args) =>
        {
            var data = _realm.SerializeValue(args.Length > 1 ? args[1] : JsValue.Undefined, []);
            if (_channels.TryGetValue(Handle(args), out var channel))
            {
                channel.PostMessage(data);
            }

            return JsValue.Undefined;
        }));
        native.Set("closeChannel", Function("closeChannel", (_, args) =>
        {
            if (_channels.Remove(Handle(args), out var channel))
            {
                channel.Close();
            }

            return JsValue.Undefined;
        }));
        native.Set("terminate", Function("terminate", (_, args) =>
        {
            var handle = Handle(args);
            if (_workers.Remove(handle, out var started))
            {
                _ports.Remove(handle);
                started.Terminate();
            }

            return JsValue.Undefined;
        }));
        if (worker is null)
        {
            DefineWindows(native);
        }

        if (worker is not null)
        {
            var handle = ++_lastHandle;
            _ports[handle] = worker.Port;
            native.Set("scope", handle);
            native.Set("name", worker.Name);
            native.Set("closeScope", Function("closeScope", (_, _) =>
            {
                _host.CloseWorker();
                return JsValue.Undefined;
            }));
            native.Set("importScript", Function("importScript", ImportScript));
        }

        var installed = (ObjectInstance)engine.Call(engine.Evaluate(Prepared), native);
        _makePort = installed.Get("makePort");
        _deliver = installed.Get("deliver");
        _deliverError = installed.Get("deliverError");
        _deliverBroadcast = installed.Get("deliverBroadcast");
        _deliverWindow = installed.Get("deliverWindow");
        _windowOf = installed.Get("windowOf");
        if (worker is null)
        {
            _host.ListenWindowMessages(new JintRealm.JintCallback(JsValue.Undefined, [], null)
            {
                Native = arguments =>
                {
                    JsValue value;
                    JsValue[] ports;
                    try
                    {
                        value = _realm.DeserializeValue((StructuredData)arguments[0]!, out ports);
                    }
                    catch (DomException)
                    {
                        return;
                    }

                    _engine.Call(_deliverWindow, JsValue.Undefined,
                        [value, (string)arguments[1]!, WindowHandle(arguments[2] as IScriptWindow), new JsArray(_engine, ports)]);
                },
            });
        }
    }

    /// <summary>
    /// The natives of the windows (#1270): window.open, opener, name, close, closed and postMessage of the realm's own window,
    /// and closed, close, name, opener, location and postMessage of the other windows (WindowProxy objects over handles).
    /// </summary>
    private void DefineWindows(JsObject native)
    {
        native.Set("openWindow", Function("openWindow", (_, args) =>
        {
            var input = args.Length > 0 ? TypeConverter.ToString(args[0]) : string.Empty;
            string url;
            if (input.Length == 0)
            {
                url = "about:blank";
            }
            else if (Url.TryParse(input, Url.TryParse(_host.DocumentUrl, null, out var b) ? b : null, out var parsed))
            {
                url = parsed!.Href;
            }
            else
            {
                throw new DomException("SyntaxError", $"Failed to execute 'open' on 'Window': Unable to open a window with invalid URL '{input}'.");
            }

            return WindowHandle(_host.OpenWindow(url, TypeConverter.ToString(args[1]), TypeConverter.ToString(args[2])));
        }));
        native.Set("opener", Function("opener", (_, _) => WindowHandle(_host.Opener)));
        native.Set("parentWindow", Function("parentWindow", (_, _) => WindowHandle(_host.ParentWindow)));
        native.Set("topWindow", Function("topWindow", (_, _) => WindowHandle(_host.TopWindow)));
        native.Set("disown", Function("disown", (_, _) =>
        {
            _host.DisownOpener();
            return JsValue.Undefined;
        }));
        native.Set("windowName", Function("windowName", (_, _) => _host.WindowName));
        native.Set("setWindowName", Function("setWindowName", (_, args) =>
        {
            _host.WindowName = TypeConverter.ToString(args[0]);
            return JsValue.Undefined;
        }));
        native.Set("selfClosed", Function("selfClosed", (_, _) => _host.OwnWindow?.Closed ?? false));
        native.Set("closeSelf", Function("closeSelf", (_, _) =>
        {
            _host.OwnWindow?.Close();
            return JsValue.Undefined;
        }));
        native.Set("targetOrigin", Function("targetOrigin", (_, args) =>
        {
            var value = TypeConverter.ToString(args[0]);
            if (value is "*")
            {
                return value;
            }

            if (value is "/")
            {
                return Url.TryParse(_host.DocumentUrl, null, out var own) ? own!.Origin.Serialize() : "null";
            }

            return Url.TryParse(value, null, out var parsed)
                ? parsed!.Origin.Serialize()
                : throw new DomException("SyntaxError", $"Failed to execute 'postMessage' on 'Window': Invalid target origin '{value}' in a call to 'postMessage'.");
        }));
        native.Set("wPost", Function("wPost", (_, args) =>
        {
            var transfer = args.Length > 3 && args[3] is JsArray list ? list.ToArray() : [];
            var data = _realm.SerializeValue(args[1], transfer);
            var target = (int)TypeConverter.ToNumber(args[0]) == 0 ? _host.OwnWindow : _windows.GetValueOrDefault((int)TypeConverter.ToNumber(args[0]));
            target?.PostMessage(data, TypeConverter.ToString(args[2]));
            return JsValue.Undefined;
        }));
        native.Set("wClosed", Function("wClosed", (_, args) => WindowAt(args)?.Closed ?? true));
        native.Set("wClose", Function("wClose", (_, args) =>
        {
            WindowAt(args)?.Close();
            return JsValue.Undefined;
        }));
        native.Set("wName", Function("wName", (_, args) => WindowAt(args)?.Name ?? string.Empty));
        native.Set("wOpener", Function("wOpener", (_, args) => WindowHandle(WindowAt(args)?.Opener)));
        native.Set("wParent", Function("wParent", (_, args) => WindowHandle(WindowAt(args)?.Parent)));
        native.Set("wTop", Function("wTop", (_, args) => WindowHandle(WindowAt(args)?.Top)));
        native.Set("wLength", Function("wLength", (_, args) => WindowAt(args)?.Length ?? 0));
        native.Set("wSamePage", Function("wSamePage", (_, args) => WindowAt(args)?.SamePage ?? false));
        native.Set("wForwarder", Function("wForwarder", (_, args) => _realm.WindowForwarder(WindowAt(args)!, (ObjectInstance)args[1])));
        native.Set("wNavigate", Function("wNavigate", (_, args) =>
        {
            if (Url.TryParse(TypeConverter.ToString(args[1]), Url.TryParse(_host.DocumentUrl, null, out var b) ? b : null, out var url))
            {
                WindowAt(args)?.Navigate(url!.Href);
            }

            return JsValue.Undefined;
        }));
    }

    /// <summary>
    /// The script object of <paramref name="window"/> in this realm (#1324): the global object for the realm's own window, the
    /// same WindowProxy object for the same window otherwise; null for none (iframe.contentWindow, frames[i]).
    /// </summary>
    public JsValue WindowObject(IScriptWindow? window) => _engine.Call(_windowOf, JsValue.Undefined, [WindowHandle(window)]);

    private IScriptWindow? WindowAt(JsValue[] args) => _windows.GetValueOrDefault((int)TypeConverter.ToNumber(args[0]));

    /// <summary>The handle of a window for the realm's JavaScript: null for none, 0 for the realm's own window.</summary>
    private JsValue WindowHandle(IScriptWindow? window)
    {
        if (window is null)
        {
            return JsValue.Null;
        }

        if (ReferenceEquals(window, _host.OwnWindow))
        {
            return 0;
        }

        if (!_windowHandles.TryGetValue(window, out var handle))
        {
            handle = ++_lastHandle;
            _windowHandles[window] = handle;
            _windows[handle] = window;
        }

        return handle;
    }

    /// <summary>The host port of a MessagePort object of this realm; null for any other object.</summary>
    public IScriptMessagePort? PortOf(ObjectInstance candidate) => _portObjects.TryGetValue(candidate, out var port) ? port : null;

    /// <summary>A new MessagePort object of this realm for a host port (created by a channel, or transferred here).</summary>
    public JsValue CreatePort(IScriptMessagePort port)
    {
        var handle = ++_lastHandle;
        _ports[handle] = port;
        var created = (ObjectInstance)_engine.Call(_makePort, JsValue.Undefined, [handle]);
        _portObjects.AddOrUpdate(created, port);
        return created;
    }

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) =>
        new(_engine, name, (thisValue, args) =>
        {
            try
            {
                return body(thisValue, args);
            }
            catch (DomException exception)
            {
                throw new JavaScriptException(_engine.Construct("DOMException", new JsString(exception.Message), new JsString(exception.Name)));
            }
        });

    private static int Handle(JsValue[] args) => (int)TypeConverter.ToNumber(args[0]);

    /// <summary>post(handle, message, transfer): the structured clone of the message, sent on the port.</summary>
    private JsValue Post(JsValue thisValue, JsValue[] args)
    {
        var transfer = args.Length > 2 && args[2] is JsArray list ? list.ToArray() : [];
        var data = _realm.SerializeValue(args.Length > 1 ? args[1] : JsValue.Undefined, transfer);
        if (_ports.TryGetValue(Handle(args), out var port))
        {
            port.PostMessage(data);
        }

        return JsValue.Undefined;
    }

    /// <summary>start(handle, target): the port's messages become message events at the target.</summary>
    private JsValue Start(JsValue thisValue, JsValue[] args)
    {
        if (_ports.TryGetValue(Handle(args), out var port))
        {
            var target = args[1];
            _host.StartPort(port, new JintRealm.JintCallback(JsValue.Undefined, [], null)
            {
                Native = arguments =>
                {
                    var value = _realm.DeserializeValue((StructuredData)arguments[0]!, out var ports);
                    _engine.Call(_deliver, JsValue.Undefined, [target, value, new JsArray(_engine, ports)]);
                },
            });
        }

        return JsValue.Undefined;
    }

    /// <summary>
    /// openChannel(name, target): joins the broadcast channel; its messages become message events at the target (messageerror
    /// for one that cannot be deserialized here).
    /// </summary>
    private JsValue OpenChannel(JsValue thisValue, JsValue[] args)
    {
        var target = args[1];
        var channel = _host.OpenBroadcastChannel(TypeConverter.ToString(args[0]), new JintRealm.JintCallback(JsValue.Undefined, [], null)
        {
            Native = arguments =>
            {
                JsValue value;
                try
                {
                    value = _realm.DeserializeValue((StructuredData)arguments[0]!, out _);
                }
                catch (DomException)
                {
                    _engine.Call(_deliverBroadcast, JsValue.Undefined, [target, JsValue.Null, JsBoolean.True]);
                    return;
                }

                _engine.Call(_deliverBroadcast, JsValue.Undefined, [target, value, JsBoolean.False]);
            },
        });
        var handle = ++_lastHandle;
        _channels[handle] = channel;
        return handle;
    }

    /// <summary>startWorker(url, module, name, worker): starts the worker; its messages and errors go to the Worker object.</summary>
    private JsValue StartWorker(JsValue thisValue, JsValue[] args)
    {
        var target = args[3];
        var onError = new JintRealm.JintCallback(JsValue.Undefined, [], null)
        {
            Native = arguments => _engine.Call(_deliverError, JsValue.Undefined,
                [target, .. arguments.Select(a => a switch
                {
                    string s => (JsValue)new JsString(s),
                    int i => JsNumber.Create(i),
                    double d => JsNumber.Create(d),
                    _ => JsValue.Null,
                })]),
        };
        var started = _host.StartWorker(TypeConverter.ToString(args[0]),
            new ScriptWorkerOptions(TypeConverter.ToBoolean(args[1]), TypeConverter.ToString(args[2])), onError);
        var handle = ++_lastHandle;
        _workers[handle] = started;
        _ports[handle] = started.Port;
        return handle;
    }

    /// <summary>importScript(url): fetches the classic script (blocking the worker's thread) and runs it in the global scope.</summary>
    private JsValue ImportScript(JsValue thisValue, JsValue[] args)
    {
        var url = TypeConverter.ToString(args[0]);
        var source = _host.ImportScript(url)
                     ?? throw new DomException("NetworkError", $"Failed to execute 'importScripts': The script at '{url}' failed to load.");
        _engine.Execute(FunctionSourceText.PrepareScript(AsyncResumeRewriter.Rewrite(BigIntAssignmentRewriter.Rewrite(source.Text, module: false), module: false), source.Url));
        return JsValue.Undefined;
    }

    // Parsed once per process: every realm with messaging evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source =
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

          class ErrorEvent extends Event {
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
          }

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

          define('ErrorEvent', ErrorEvent);

          // reportError (HTML "report an exception", #1402): a cancelable ErrorEvent at the global; when nobody cancels it, the
          // console error of an uncaught exception (in a worker also the error event at the Worker object).
          define('reportError', function reportError(e) {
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
