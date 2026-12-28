using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

using ManagedWebEngine.Script.Bindings;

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
    public const string SourceUrl = MessagingScript.SourceUrl;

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

    /// <summary>
    /// A MessagePort object of this realm went to another realm without postMessage (an AudioWorkletNode's port, #1511): it no
    /// longer belongs to this realm, as with the detach of a transfer.
    /// </summary>
    public void Detach(ObjectInstance portObject)
    {
        if (PortOf(portObject) is not { } port)
        {
            return;
        }

        foreach (var (handle, held) in _ports.Where(p => ReferenceEquals(p.Value, port)).ToList())
        {
            _ports.Remove(handle);
            _host.StartPort(held, null);
        }

        _portObjects.Remove(portObject);
    }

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
        _engine.Execute(FunctionSourceText.PrepareScript(BigIntAssignmentRewriter.RewriteForJint(source.Text, module: false), source.Url));
        return JsValue.Undefined;
    }

    // Parsed once per process: every realm with messaging evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = MessagingScript.Source;
}
