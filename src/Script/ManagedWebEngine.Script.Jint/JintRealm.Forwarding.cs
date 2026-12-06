using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Jint.Bindings;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Same-origin access between the realms of a page and its frames (#1325). Every document has an engine of its own (Jint has no
/// public API for several realms in one engine), so values cross between engines here: primitives as they are, DOM nodes, events
/// and event targets as the receiving realm's own wrapper of the same DOM object, the other realm's global object as the window
/// forwarder of this realm (or a proxy of it), everything else (functions, plain objects, arrays) as a proxy of this realm, one per
/// foreign object, whose traps run in the owning engine under that realm's limits; what the owner throws comes back as an error of
/// this realm. A frame's window (iframe.contentWindow, frames[i], parent, top) is a forwarder that asks the host on every access
/// whether the window's current document is of the same origin: then it reaches that realm's global object, otherwise only the
/// restricted window of #1324 is there and every other property throws a SecurityError. Identity holds within a realm only.
/// </summary>
internal sealed partial class JintRealm
{
    /// <summary>The realm of each document that has one: the layout and style of a frame's node go to its own document's host.</summary>
    private static readonly ConditionalWeakTable<Dom.Document, JintRealm> RealmsByDocument = new();

    /// <summary>The realm of each document's window (its event target), for a frame's window met as an event's target.</summary>
    private static readonly ConditionalWeakTable<Dom.EventTarget, JintRealm> RealmsByWindow = new();

    /// <summary>What each proxy of any realm stands for: its target, or the frame window it forwards to.</summary>
    private static readonly ConditionalWeakTable<ObjectInstance, ForwardTarget> ProxyTargets = new();

    // Chrome's own list of what a cross-origin window still answers without a SecurityError (HTML CrossOriginProperties).
    private static readonly HashSet<string> CrossOriginKeys = new(StringComparer.Ordinal)
    {
        "window", "self", "location", "close", "closed", "focus", "blur", "frames", "length", "top", "opener", "parent", "postMessage",
    };

    // What a same-origin window still takes from the restricted window: the windows (so each stays one object in this realm) and
    // postMessage, which must send as this realm (its origin and event.source), not as the frame itself.
    private static readonly HashSet<string> RestrictedKeys = new(StringComparer.Ordinal)
    {
        "window", "self", "frames", "top", "opener", "parent", "postMessage",
    };

    private const string ProxyFactorySource = """
        (function (native) {
          return (handle, callable) => new Proxy(callable ? function () {} : {}, {
            get: (_, key) => native.get(handle, key),
            set: (_, key, value) => native.set(handle, key, value),
            has: (_, key) => native.has(handle, key),
            deleteProperty: (_, key) => native.del(handle, key),
            apply: (_, thisArg, args) => native.call(handle, thisArg, args),
            construct: (_, args) => native.construct(handle, args),
          });
        })
        """;

    // This realm's proxies by the foreign object they stand for, and its frame window forwarders.
    private readonly ConditionalWeakTable<ObjectInstance, ObjectInstance> _proxies = new();
    private readonly List<(ForwardTarget Handle, ObjectInstance Proxy)> _windowForwarders = [];
    private JsValue? _proxyFactory;
    private bool _disposed;

    /// <summary>The host of the document <paramref name="node"/> belongs to, when that document has a realm; null otherwise.</summary>
    internal static IScriptHost? HostOf(Dom.Node node) =>
        (node as Dom.Document ?? node.OwnerDocument) is { } document && RealmsByDocument.TryGetValue(document, out var realm) ? realm._host : null;

    /// <summary>The realm of a document's own script, null for a document without one.</summary>
    internal static JintRealm? RealmOf(Dom.Document document) => RealmsByDocument.TryGetValue(document, out var realm) ? realm : null;

    /// <summary>The realm whose window <paramref name="target"/> is, null for any other target.</summary>
    internal static JintRealm? RealmOfWindow(Dom.EventTarget target) => RealmsByWindow.TryGetValue(target, out var realm) ? realm : null;

    private void RegisterDocument(Dom.Document document)
    {
        RealmsByDocument.AddOrUpdate(document, this);
        if (document.DefaultView is { } window)
        {
            RealmsByWindow.AddOrUpdate(window, this);
        }
    }

    /// <summary>The document of a frame window, when the host lets this realm reach it (same origin, same page): its realm's own document.</summary>
    internal Dom.Document? DocumentOf(IScriptWindow? window) =>
        window?.SameOriginRealm is JintRealm { _bindings: { } bindings, _disposed: false } realm && realm != this ? bindings.Document : null;

    /// <summary>
    /// The forwarder of a frame window of this page (#1325): a proxy that reaches the window's realm while it is of the same origin,
    /// and the restricted window <paramref name="restricted"/> (#1324) otherwise.
    /// </summary>
    internal ObjectInstance WindowForwarder(IScriptWindow window, ObjectInstance restricted)
    {
        var handle = new ForwardTarget(_engine) { Window = window, Restricted = restricted };
        var proxy = MakeProxy(handle, callable: false);
        _windowForwarders.Add((handle, proxy));
        return proxy;
    }

    /// <summary>The script object of another realm's window in this realm: its forwarder if this realm has one, a proxy otherwise.</summary>
    internal JsValue WindowOf(JintRealm owner)
    {
        if (owner == this)
        {
            return _engine.Global;
        }

        foreach (var (handle, proxy) in _windowForwarders)
        {
            if (handle.Window!.SameOriginRealm == owner)
            {
                return proxy;
            }
        }

        return ProxyFor(owner, owner._engine.Global);
    }

    /// <summary>A value of the realm <paramref name="from"/> as this realm's value (see the class remarks).</summary>
    internal JsValue Adopt(JsValue value, JintRealm from)
    {
        if (from == this || value is not ObjectInstance obj)
        {
            return value;
        }

        if (ProxyTargets.TryGetValue(obj, out var forwarded))
        {
            if (forwarded.Window is { } window)
            {
                // A window the other realm reaches: this realm's object of it. Otherwise the other realm's forwarder stays in
                // between (a cross-origin frame of the parent, say), and its own checks answer.
                return window.SameOriginRealm is JintRealm current ? WindowOf(current) : ProxyFor(from, obj);
            }

            return forwarded.Owner == this ? forwarded.Target! : Adopt(forwarded.Target!, forwarded.Owner!);
        }

        if (_bindings is { } bindings)
        {
            switch (obj)
            {
                case NodeWrapper node:
                    return bindings.Wrap(node.Node);
                case EventWrapper @event:
                    return bindings.WrapEvent(@event.Event);
                case TargetWrapper target:
                    return target.Target == from._bindings?.Window ? WindowOf(from) : bindings.WrapTarget(target.Target);
            }
        }

        return obj == from._engine.Global ? WindowOf(from) : ProxyFor(from, obj);
    }

    private ObjectInstance ProxyFor(JintRealm owner, ObjectInstance target)
    {
        if (_proxies.TryGetValue(target, out var existing))
        {
            return existing;
        }

        var proxy = MakeProxy(new ForwardTarget(_engine) { Owner = owner, Target = target }, target is global::Jint.Native.Function.Function or BindFunction);
        _proxies.AddOrUpdate(target, proxy);
        return proxy;
    }

    private ObjectInstance MakeProxy(ForwardTarget handle, bool callable)
    {
        _proxyFactory ??= _engine.Call(_engine.Evaluate(Engine.PrepareScript(ProxyFactorySource, DomBindings.SourceUrl)), JsValue.Undefined,
            [ProxyNatives()]);
        var proxy = (ObjectInstance)_engine.Call(_proxyFactory, JsValue.Undefined, [handle, callable]);
        ProxyTargets.AddOrUpdate(proxy, handle);
        return proxy;
    }

    private JsObject ProxyNatives()
    {
        var native = new JsObject(_engine);
        native.Set("get", new ClrFunction(_engine, "get", (_, args) =>
        {
            var handle = (ForwardTarget)args[0];
            if (Restricted(handle, args[1]) is { } restricted)
            {
                return restricted.Get(args[1]);
            }

            var (owner, target) = Resolve(handle);
            return Adopt(owner.RunFor(this, () => target.Get(args[1], target)), owner);
        }));
        native.Set("set", new ClrFunction(_engine, "set", (_, args) =>
        {
            var handle = (ForwardTarget)args[0];
            if (Restricted(handle, args[1]) is { } restricted)
            {
                return restricted.Set(args[1], args[2], restricted);
            }

            var (owner, target) = Resolve(handle);
            var value = owner.Adopt(args[2], this);
            return owner.RunFor(this, () => target.Set(args[1], value, target));
        }));
        native.Set("has", new ClrFunction(_engine, "has", (_, args) =>
        {
            var handle = (ForwardTarget)args[0];
            if (Restricted(handle, args[1]) is { } restricted)
            {
                return restricted.HasProperty(args[1]);
            }

            var (owner, target) = Resolve(handle);
            return owner.RunFor(this, () => target.HasProperty(args[1]));
        }));
        native.Set("del", new ClrFunction(_engine, "del", (_, args) =>
        {
            var handle = (ForwardTarget)args[0];
            if (Restricted(handle, args[1]) is not null)
            {
                return false;
            }

            var (owner, target) = Resolve(handle);
            return owner.RunFor(this, () => target.Delete(args[1]));
        }));
        native.Set("call", new ClrFunction(_engine, "call", (_, args) =>
        {
            var (owner, target) = Resolve((ForwardTarget)args[0]);
            var thisValue = owner.Adopt(args[1], this);
            var arguments = Arguments(args[2], owner);
            return Adopt(owner.RunFor(this, () => owner._engine.Call(target, thisValue, arguments)), owner);
        }));
        native.Set("construct", new ClrFunction(_engine, "construct", (_, args) =>
        {
            var (owner, target) = Resolve((ForwardTarget)args[0]);
            var arguments = Arguments(args[1], owner);
            return Adopt(owner.RunFor(this, () => owner._engine.Construct(target, arguments)), owner);
        }));
        return native;
    }

    /// <summary>This realm's arguments array as the owner's arguments.</summary>
    private JsValue[] Arguments(JsValue array, JintRealm owner)
    {
        var list = (ObjectInstance)array;
        var length = (int)TypeConverter.ToNumber(list.Get("length"));
        var result = new JsValue[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = owner.Adopt(list.Get(i), this);
        }

        return result;
    }

    /// <summary>
    /// The restricted window that answers <paramref name="key"/> of a window forwarder, null when the frame's own window does;
    /// throws the SecurityError of a cross-origin window for every key it does not answer.
    /// </summary>
    private ObjectInstance? Restricted(ForwardTarget handle, JsValue key)
    {
        if (handle.Window is not { } window)
        {
            return null;
        }

        var name = key.IsString() ? key.ToString() : null;
        if (DocumentOf(window) is not null)
        {
            return name is not null && RestrictedKeys.Contains(name) ? handle.Restricted : null;
        }

        // A cross-origin window answers its few properties; then and the well-known symbols are undefined (so a promise can
        // hold it), everything else throws (the origin is asked on every access: the frame may have navigated).
        if (name is null || name == "then" || CrossOriginKeys.Contains(name))
        {
            return handle.Restricted;
        }

        throw CrossOriginError();
    }

    private (JintRealm Owner, ObjectInstance Target) Resolve(ForwardTarget handle)
    {
        if (handle.Window is { } window)
        {
            return DocumentOf(window) is not null && window.SameOriginRealm is JintRealm realm
                ? (realm, realm._engine.Global)
                : throw CrossOriginError();
        }

        return (handle.Owner!, handle.Target!);
    }

    private JavaScriptException CrossOriginError()
    {
        var origin = _bindings?.Document.Origin.Serialize() ?? "null";
        var message = $"Blocked a frame with origin \"{origin}\" from accessing a cross-origin frame.";
        return _bindings is { } bindings ? bindings.DomError("SecurityError", message) : new JavaScriptException(_engine.Intrinsics.Error, message);
    }

    /// <summary>
    /// Runs a part of a call from the realm <paramref name="caller"/> in this realm's engine, under this realm's limits: the first
    /// entry into a realm that runs nothing starts its time limit, as a callback does. What it throws, a limit included, comes back
    /// as an error of the caller's realm.
    /// </summary>
    private T RunFor<T>(JintRealm caller, Func<T> part)
    {
        if (_disposed)
        {
            throw new JavaScriptException(caller._engine.Intrinsics.TypeError, "The frame's document is gone.");
        }

        // The caller's own limit does not count the time spent here (as WebAssembly time, #1258), and this realm's does again
        // while it runs, even when it called out to the caller itself: each realm's limit stops its own endless loop.
        var callerOutside = caller._timeLimit.EnterWasm();
        var wasOutside = _timeLimit.LeaveWasm();
        var outermost = _depth == 0;
        _depth++;
        try
        {
            if (outermost)
            {
                _engine.Constraints.Reset();
            }

            var result = part();
            if (outermost)
            {
                RunPromiseJobs(_engine);
            }

            return result;
        }
        catch (JavaScriptException exception)
        {
            throw caller.ForeignError(exception.Error, this);
        }
        catch (Exception exception) when (ToError(exception, _documentUrl) is { } error)
        {
            throw new JavaScriptException(caller._engine.Intrinsics.Error, error.Message);
        }
        finally
        {
            _depth--;
            _timeLimit.Restore(wasOutside);
            caller._timeLimit.Restore(callerOutside);
        }
    }

    /// <summary>What another realm threw, as an error of this realm: the same kind of error with its name and message.</summary>
    private JavaScriptException ForeignError(JsValue thrown, JintRealm from)
    {
        if (thrown is not ObjectInstance error || error.Get("message") is not JsString message)
        {
            return new JavaScriptException(Adopt(thrown, from));
        }

        var name = error.Get("name") is JsString text ? text.ToString() : "Error";
        return name switch
        {
            "Error" or "TypeError" or "RangeError" or "ReferenceError" or "SyntaxError" or "EvalError" or "URIError" =>
                new JavaScriptException(_engine.Construct(_engine.Global.Get(name), message)),
            _ when _bindings is { } bindings => bindings.DomError(name, message.ToString()),
            _ => new JavaScriptException(_engine.Intrinsics.Error, message.ToString()),
        };
    }

    /// <summary>What a proxy of a realm stands for: an object of another realm, or a frame window resolved on every access.</summary>
    private sealed class ForwardTarget(Engine engine) : ObjectInstance(engine)
    {
        public JintRealm? Owner { get; init; }

        public ObjectInstance? Target { get; init; }

        public IScriptWindow? Window { get; init; }

        public ObjectInstance? Restricted { get; init; }
    }
}
