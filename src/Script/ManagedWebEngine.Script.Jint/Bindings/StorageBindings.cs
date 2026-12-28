using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

using ManagedWebEngine.Script.Bindings;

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
    public const string SourceUrl = StorageScript.SourceUrl;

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

    private const string Source = StorageScript.Source;
}
