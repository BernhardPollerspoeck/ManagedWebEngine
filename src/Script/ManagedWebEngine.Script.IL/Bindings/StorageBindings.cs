using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Web storage and cookies of a realm with a document (#1493): Storage (<c>localStorage</c>, <c>sessionStorage</c>),
/// StorageEvent with <c>onstorage</c> and <c>document.cookie</c>, the same JavaScript Jint runs (<see cref="StorageScript"/>,
/// contracts.md 9.102). This class gives it the native operations on the host's areas and cookies
/// (<see cref="IScriptHost.GetStorage"/>, <see cref="IScriptHost.GetCookie"/>, <see cref="IScriptHost.SetCookie"/>,
/// <see cref="IScriptHost.SetStorageListener"/>). Engine thread only.
/// </summary>
internal sealed class StorageBindings
{
    private readonly Realm _realm;

    public StorageBindings(Realm realm)
    {
        _realm = realm;
        var native = NewObject();
        Set(native, "storage", 1, args => Area(Operations.ToBoolean(WebIdl.Arg(args, 0))));
        Set(native, "getCookie", 0, _ => realm.Host.GetCookie());
        Set(native, "setCookie", 1, args =>
        {
            realm.Host.SetCookie(Operations.ToString(WebIdl.Arg(args, 0)));
            return Undefined.Value;
        });
        Set(native, "listen", 1, args =>
        {
            realm.Host.SetStorageListener(realm.CallbackOf((JsFunction)WebIdl.Arg(args, 0)));
            return Undefined.Value;
        });
        realm.RunBindingScript(StorageScript.Source, StorageScript.SourceUrl, [native]);
    }

    /// <summary>The area's operations as { keys(), get(key), set(key, value), remove(key), clear() }; null for none.</summary>
    private object Area(bool session)
    {
        if (_realm.Host.GetStorage(session) is not { } area)
        {
            return null!;
        }

        var operations = NewObject();
        Set(operations, "keys", 0, _ => Runtime.CreateArray([.. area.Keys]));
        Set(operations, "get", 1, args => area.GetItem(Operations.ToString(WebIdl.Arg(args, 0))) ?? (object)null!);
        Set(operations, "set", 2, args => area.SetItem(Operations.ToString(WebIdl.Arg(args, 0)), Operations.ToString(WebIdl.Arg(args, 1))));
        Set(operations, "remove", 1, args =>
        {
            area.RemoveItem(Operations.ToString(WebIdl.Arg(args, 0)));
            return Undefined.Value;
        });
        Set(operations, "clear", 0, _ =>
        {
            area.Clear();
            return Undefined.Value;
        });
        return operations;
    }

    private JsObject NewObject() => new(_realm.ObjectPrototype);

    private void Set(JsObject target, string name, int length, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, length, (_, args) => body(args)), PropertyFlags.All));
}
