using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Messaging of a realm with a document or of a dedicated worker's global scope (#1493): Worker, MessageChannel, MessagePort,
/// BroadcastChannel, structuredClone, the windows' postMessage, open, opener, parent, top, name and closed, and in a worker
/// postMessage, close, importScripts and name; the same JavaScript Jint runs (<see cref="MessagingScript"/>, contracts.md
/// 9.102), on top of this realm's EventTarget, MessageEvent, ErrorEvent and reportError. This class gives it the native
/// operations: the host's ports, workers, broadcast channels and windows by handle, and the realm's structured clone with
/// transferred ports. A window of the same page is the forwarder of <see cref="ForwarderSource"/> (#1582). Engine thread only.
/// </summary>
internal sealed class MessagingBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _bindings;
    private readonly Dictionary<int, IScriptMessagePort> _ports = [];
    private readonly Dictionary<int, IScriptWorker> _workers = [];
    private readonly Dictionary<int, IScriptBroadcastChannel> _channels = [];
    private readonly ConditionalWeakTable<JsObject, IScriptMessagePort> _portObjects = new();
    private readonly Dictionary<int, IScriptWindow> _windows = [];
    private readonly Dictionary<IScriptWindow, int> _windowHandles = new(ReferenceEqualityComparer.Instance);
    private readonly object _makePort;
    private readonly object _deliver;
    private readonly object _deliverError;
    private readonly object _deliverBroadcast;
    private readonly object _deliverWindow;
    private readonly object _windowOf = Undefined.Value;
    private readonly object _forwarderFactory = Undefined.Value;
    private int _lastHandle;

    /// <summary>
    /// The window forwarder (#1582, as Jint's JintRealm.Forwarding): a proxy that asks on every access whether the frame's window
    /// is of the same origin (wFrame). Then it reaches that realm's global object, except for the windows and postMessage, which
    /// stay with the restricted window so they keep their identity in this realm and postMessage sends as this realm (its origin
    /// and event.source). Otherwise only the restricted window's cross-origin properties answer (<see cref="WindowProxyKeys"/>,
    /// shared with Jint), its prototype is null, and everything else throws a SecurityError. The frame's functions come wrapped
    /// so that the forwarder as their this is the frame's global object. A property the frame's global object gets as
    /// non-configurable is mirrored on the proxy's target, which the proxy invariants ask for.
    /// </summary>
    private const string ForwarderSource = """
        (native, crossOriginKeys, fromRestrictedKeys) => (handle, restricted) => {
          'use strict';
          const crossOrigin = new Set(crossOriginKeys.split(' '));
          const fromRestricted = new Set(fromRestrictedKeys.split(' '));
          const functions = new WeakMap();
          const reached = () => native.wFrame(handle) ?? native.wCrossOrigin();
          const answersCrossOrigin = (key) => typeof key !== 'string' || key === 'then' || crossOrigin.has(key);
          let outer;
          const adopt = (value, global) => {
            if (value === global) return outer;
            if (typeof value !== 'function') return value;
            let wrapped = functions.get(value);
            if (wrapped === undefined) {
              wrapped = new Proxy(value, { apply: (target, thisArg, args) => Reflect.apply(target, thisArg === outer ? reached() : thisArg, args) });
              functions.set(value, wrapped);
            }
            return wrapped;
          };
          outer = new Proxy({}, {
            get(_, key) {
              const global = native.wFrame(handle);
              if (global === null) return answersCrossOrigin(key) ? restricted[key] : native.wCrossOrigin();
              return fromRestricted.has(key) ? restricted[key] : adopt(Reflect.get(global, key, global), global);
            },
            set(_, key, value) {
              const global = native.wFrame(handle);
              if (global !== null) return Reflect.set(global, key, value, global);
              if (key !== 'location') native.wCrossOrigin();
              restricted.location = value;
              return true;
            },
            has(_, key) {
              const global = native.wFrame(handle);
              return global !== null ? key in global : answersCrossOrigin(key) && key in restricted;
            },
            deleteProperty: (_, key) => Reflect.deleteProperty(reached(), key),
            defineProperty(target, key, descriptor) {
              const global = reached();
              if (!Reflect.defineProperty(global, key, descriptor)) return false;
              const defined = Reflect.getOwnPropertyDescriptor(global, key);
              if (defined !== undefined && !defined.configurable) Reflect.defineProperty(target, key, defined);
              return true;
            },
            getOwnPropertyDescriptor(target, key) {
              const global = native.wFrame(handle);
              if (global === null && !answersCrossOrigin(key)) native.wCrossOrigin();
              const descriptor = Reflect.getOwnPropertyDescriptor(global ?? restricted, key);
              if (descriptor !== undefined && Reflect.getOwnPropertyDescriptor(target, key) === undefined) descriptor.configurable = true;
              return descriptor;
            },
            ownKeys(target) {
              const global = native.wFrame(handle);
              const keys = global !== null ? Reflect.ownKeys(global) : [...crossOrigin];
              for (const key of Reflect.ownKeys(target)) if (!keys.includes(key)) keys.push(key);
              return keys;
            },
            getPrototypeOf() {
              const global = native.wFrame(handle);
              return global !== null ? Object.getPrototypeOf(global) : null;
            },
          });
          return outer;
        }
        """;

    public MessagingBindings(Realm realm, DomBindings bindings, ScriptWorkerScope? worker)
    {
        _realm = realm;
        _bindings = bindings;
        var host = realm.Host;
        var baseUrl = realm.DocumentUrl;

        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "post", args =>
        {
            var data = realm.SerializeWithTransfer(Arg(args, 1), Items(Arg(args, 2)));
            if (_ports.TryGetValue(Handle(args), out var port))
            {
                port.PostMessage(data);
            }

            return Undefined.Value;
        });
        Set(native, "start", Start);
        Set(native, "closePort", args =>
        {
            if (_ports.Remove(Handle(args), out var port))
            {
                port.Close();
            }

            return Undefined.Value;
        });
        Set(native, "detach", args =>
        {
            // A transferred port: it no longer belongs to this realm; its messages wait for the realm it went to.
            if (_ports.Remove(Handle(args), out var port))
            {
                host.StartPort(port, null);
            }

            return Undefined.Value;
        });
        Set(native, "channel", _ =>
        {
            var (port1, port2) = host.CreateMessageChannel();
            return Runtime.CreateArray([CreatePort(port1), CreatePort(port2)]);
        });
        Set(native, "resolve", args =>
            Url.TryParse(Text(args, 0), Url.TryParse(baseUrl, null, out var b) ? b : null, out var url) ? url!.Href : null!);
        native.DefineOwn("origin", new PropertySlot(Url.TryParse(baseUrl, null, out var own) ? own!.Origin.Serialize() : "null", PropertyFlags.All));
        Set(native, "clone", args =>
        {
            // structuredClone: StructuredSerializeWithTransfer, then StructuredDeserializeWithTransfer in the same realm.
            return realm.DeserializeValue(realm.SerializeWithTransfer(Arg(args, 0), Items(Arg(args, 1))), out _);
        });
        Set(native, "openChannel", OpenChannel);
        Set(native, "postChannel", args =>
        {
            var data = realm.SerializeWithTransfer(Arg(args, 1), []);
            if (_channels.TryGetValue(Handle(args), out var channel))
            {
                channel.PostMessage(data);
            }

            return Undefined.Value;
        });
        Set(native, "closeChannel", args =>
        {
            if (_channels.Remove(Handle(args), out var channel))
            {
                channel.Close();
            }

            return Undefined.Value;
        });
        Set(native, "startWorker", StartWorker);
        Set(native, "terminate", args =>
        {
            var handle = Handle(args);
            if (_workers.Remove(handle, out var started))
            {
                _ports.Remove(handle);
                started.Terminate();
            }

            return Undefined.Value;
        });
        if (worker is null)
        {
            DefineWindows(native);
        }
        else
        {
            var handle = ++_lastHandle;
            _ports[handle] = worker.Port;
            native.DefineOwn("scope", new PropertySlot((double)handle, PropertyFlags.All));
            native.DefineOwn("name", new PropertySlot(worker.Name, PropertyFlags.All));
            Set(native, "closeScope", _ =>
            {
                host.CloseWorker();
                return Undefined.Value;
            });
            Set(native, "importScript", ImportScript);
        }

        if (worker is null)
        {
            _forwarderFactory = realm.RunBindingScript(ForwarderSource, MessagingScript.SourceUrl,
                [native, string.Join(' ', WindowProxyKeys.CrossOrigin), string.Join(' ', WindowProxyKeys.FromRestricted)]);
        }

        var installed = realm.RunBindingScript(MessagingScript.Source, MessagingScript.SourceUrl, [native]);
        _makePort = Operations.Get(installed, "makePort");
        _deliver = Operations.Get(installed, "deliver");
        _deliverError = Operations.Get(installed, "deliverError");
        _deliverBroadcast = Operations.Get(installed, "deliverBroadcast");
        _deliverWindow = Operations.Get(installed, "deliverWindow");
        _windowOf = Operations.Get(installed, "windowOf");
        if (worker is not null)
        {
            return;
        }

        host.ListenWindowMessages(realm.CallbackOf(arguments =>
        {
            object value;
            object[] ports;
            try
            {
                value = realm.DeserializeValue((StructuredData)arguments[0]!, out ports);
            }
            catch (DomException)
            {
                return Undefined.Value;
            }

            return Operations.Call(_deliverWindow, Undefined.Value,
                [value, (string)arguments[1]!, WindowHandle(arguments[2] as IScriptWindow), Runtime.CreateArray(ports)], "deliverWindow");
        }));
    }

    /// <summary>The host port of a MessagePort object of this realm; null for any other value.</summary>
    public IScriptMessagePort? PortOf(object candidate) => candidate is JsObject port && _portObjects.TryGetValue(port, out var found) ? found : null;

    /// <summary>
    /// A MessagePort object of this realm that the bindings transferred themselves (an AudioWorkletNode's port2, #1571), as
    /// Jint's: it no longer belongs to this realm, its messages wait for the realm it went to.
    /// </summary>
    public void Detach(JsObject portObject)
    {
        if (PortOf(portObject) is not { } port)
        {
            return;
        }

        foreach (var (handle, held) in _ports.Where(p => ReferenceEquals(p.Value, port)).ToList())
        {
            _ports.Remove(handle);
            _realm.Host.StartPort(held, null);
        }

        _portObjects.Remove(portObject);
    }

    /// <summary>A new MessagePort object of this realm for a host port (created by a channel, or transferred here).</summary>
    public object CreatePort(IScriptMessagePort port)
    {
        var handle = ++_lastHandle;
        _ports[handle] = port;
        var created = (JsObject)Operations.Call(_makePort, Undefined.Value, [(double)handle], "makePort");
        _portObjects.AddOrUpdate(created, port);
        return created;
    }

    /// <summary>start(handle, target): the port's messages become message events at the target.</summary>
    private object Start(object[] args)
    {
        if (_ports.TryGetValue(Handle(args), out var port))
        {
            var target = Arg(args, 1);
            _realm.Host.StartPort(port, _realm.CallbackOf(arguments =>
            {
                var value = _realm.DeserializeValue((StructuredData)arguments[0]!, out var ports);
                return Operations.Call(_deliver, Undefined.Value, [target, value, Runtime.CreateArray(ports)], "deliver");
            }));
        }

        return Undefined.Value;
    }

    /// <summary>startWorker(url, module, name, worker): starts the worker; its messages and errors go to the Worker object.</summary>
    private object StartWorker(object[] args)
    {
        var target = Arg(args, 3);
        var onError = _realm.CallbackOf(arguments => Operations.Call(_deliverError, Undefined.Value,
            [target, .. arguments.Select(argument => argument switch
            {
                string text => (object)text,
                int number => (double)number,
                double number => number,
                _ => null!,
            })], "deliverError"));
        var started = _realm.Host.StartWorker(Text(args, 0), new ScriptWorkerOptions(Operations.ToBoolean(Arg(args, 1)), Text(args, 2)), onError);
        var handle = ++_lastHandle;
        _workers[handle] = started;
        _ports[handle] = started.Port;
        return (double)handle;
    }

    /// <summary>importScript(url): fetches the classic script (blocking the worker's thread) and runs it in the global scope.</summary>
    private object ImportScript(object[] args)
    {
        var url = Text(args, 0);
        var source = _realm.Host.ImportScript(url)
                     ?? throw new DomException("NetworkError", $"Failed to execute 'importScripts': The script at '{url}' failed to load.");
        _realm.RunImportedScript(source);
        return Undefined.Value;
    }

    /// <summary>
    /// openChannel(name, target): joins the broadcast channel; its messages become message events at the target (messageerror
    /// for one that cannot be deserialized here).
    /// </summary>
    private object OpenChannel(object[] args)
    {
        var target = Arg(args, 1);
        var channel = _realm.Host.OpenBroadcastChannel(Text(args, 0), _realm.CallbackOf(arguments =>
        {
            object value;
            try
            {
                value = _realm.DeserializeValue((StructuredData)arguments[0]!, out _);
            }
            catch (DomException)
            {
                return Operations.Call(_deliverBroadcast, Undefined.Value, [target, null!, true], "deliverBroadcast");
            }

            return Operations.Call(_deliverBroadcast, Undefined.Value, [target, value, false], "deliverBroadcast");
        }));
        var handle = ++_lastHandle;
        _channels[handle] = channel;
        return (double)handle;
    }

    /// <summary>
    /// The natives of the windows, as in Jint (#1270): window.open, opener, name, close, closed and postMessage of the realm's
    /// own window, and closed, close, name, opener, location and postMessage of the other windows (proxies over handles).
    /// </summary>
    private void DefineWindows(JsObject native)
    {
        var host = _realm.Host;
        Set(native, "openWindow", args =>
        {
            var input = Text(args, 0);
            string url;
            if (input.Length == 0)
            {
                url = "about:blank";
            }
            else if (Url.TryParse(input, Url.TryParse(host.DocumentUrl, null, out var b) ? b : null, out var parsed))
            {
                url = parsed!.Href;
            }
            else
            {
                throw new DomException("SyntaxError", $"Failed to execute 'open' on 'Window': Unable to open a window with invalid URL '{input}'.");
            }

            return WindowHandle(host.OpenWindow(url, Text(args, 1), Text(args, 2)));
        });
        Set(native, "opener", _ => WindowHandle(host.Opener));
        Set(native, "parentWindow", _ => WindowHandle(host.ParentWindow));
        Set(native, "topWindow", _ => WindowHandle(host.TopWindow));
        Set(native, "disown", _ =>
        {
            host.DisownOpener();
            return Undefined.Value;
        });
        Set(native, "windowName", _ => host.WindowName);
        Set(native, "setWindowName", args =>
        {
            host.WindowName = Text(args, 0);
            return Undefined.Value;
        });
        Set(native, "selfClosed", _ => host.OwnWindow?.Closed ?? false);
        Set(native, "closeSelf", _ =>
        {
            host.OwnWindow?.Close();
            return Undefined.Value;
        });
        Set(native, "targetOrigin", args =>
        {
            var value = Text(args, 0);
            if (value is "*")
            {
                return value;
            }

            if (value is "/")
            {
                return Url.TryParse(host.DocumentUrl, null, out var own) ? own!.Origin.Serialize() : "null";
            }

            return Url.TryParse(value, null, out var parsed)
                ? parsed!.Origin.Serialize()
                : throw new DomException("SyntaxError", $"Failed to execute 'postMessage' on 'Window': Invalid target origin '{value}' in a call to 'postMessage'.");
        });
        Set(native, "wPost", args =>
        {
            var data = _realm.SerializeWithTransfer(Arg(args, 1), Items(Arg(args, 3)));
            var target = Handle(args) == 0 ? host.OwnWindow : _windows.GetValueOrDefault(Handle(args));
            target?.PostMessage(data, Text(args, 2));
            return Undefined.Value;
        });
        Set(native, "wClosed", args => WindowAt(args)?.Closed ?? true);
        Set(native, "wClose", args =>
        {
            WindowAt(args)?.Close();
            return Undefined.Value;
        });
        Set(native, "wName", args => WindowAt(args)?.Name ?? string.Empty);
        Set(native, "wOpener", args => WindowHandle(WindowAt(args)?.Opener));
        Set(native, "wParent", args => WindowHandle(WindowAt(args)?.Parent));
        Set(native, "wTop", args => WindowHandle(WindowAt(args)?.Top));
        Set(native, "wLength", args => (double)(WindowAt(args)?.Length ?? 0));
        // A window of this page's frame tree goes through the forwarder (#1582, as Jint's #1325): full access to its realm's
        // global object while its document is of the same origin and in a realm of this engine, the restricted window otherwise.
        Set(native, "wSamePage", args => WindowAt(args)?.SamePage ?? false);
        Set(native, "wForwarder", args => Operations.Call(_forwarderFactory, Undefined.Value, [Arg(args, 0), Arg(args, 1)], "windowForwarder"));
        Set(native, "wFrame", args => WindowAt(args) is { SameOriginRealm: Realm { Bindings: not null, Disposed: false } frame } && frame != _realm
            ? frame.GlobalObject
            : null!);
        Set(native, "wCrossOrigin", _ => throw new DomException("SecurityError",
            $"Blocked a frame with origin \"{_bindings.Document.Origin.Serialize()}\" from accessing a cross-origin frame."));
        Set(native, "wNavigate", args =>
        {
            if (Url.TryParse(Text(args, 1), Url.TryParse(host.DocumentUrl, null, out var b) ? b : null, out var url))
            {
                WindowAt(args)?.Navigate(url!.Href);
            }

            return Undefined.Value;
        });
    }

    /// <summary>
    /// The script object of <paramref name="window"/> in this realm (iframe.contentWindow): the global object for the realm's own
    /// window or a same-origin window of the page, the restricted window otherwise; null for none.
    /// </summary>
    public object WindowObject(IScriptWindow? window) => Operations.Call(_windowOf, Undefined.Value, [WindowHandle(window)], "windowOf");

    private IScriptWindow? WindowAt(object[] args) => _windows.GetValueOrDefault(Handle(args));

    /// <summary>The handle of a window for the realm's JavaScript: null for none, 0 for the realm's own window.</summary>
    private object WindowHandle(IScriptWindow? window)
    {
        if (window is null)
        {
            return null!;
        }

        if (ReferenceEquals(window, _realm.Host.OwnWindow))
        {
            return 0.0;
        }

        if (!_windowHandles.TryGetValue(window, out var handle))
        {
            handle = ++_lastHandle;
            _windowHandles[window] = handle;
            _windows[handle] = window;
        }

        return (double)handle;
    }

    // A disposed realm's natives no longer act (#1582): its host now serves the browsing context's next document.
    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => _bindings.Guard(() => _realm.Disposed
            ? throw new DomException("InvalidStateError", "The window's document is no longer active.")
            : body(args))), PropertyFlags.All));

    private static object Arg(object[] args, int index) => WebIdl.Arg(args, index);

    private static int Handle(object[] args) => (int)Operations.ToNumber(Arg(args, 0));

    private static string Text(object[] args, int index) => Operations.ToString(Arg(args, index));

    /// <summary>The elements of a transfer list (an array); none for anything else.</summary>
    private static List<object> Items(object list)
    {
        var items = new List<object>();
        if (list is JsArray array)
        {
            var length = (long)Operations.ToNumber(Operations.Get(array, "length"));
            for (var i = 0L; i < length; i++)
            {
                items.Add(Operations.Get(array, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        return items;
    }
}
