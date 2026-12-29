using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The Permissions API of a window (#1575): <c>navigator.permissions.query({ name })</c> and PermissionStatus, the JavaScript
/// Jint runs (<see cref="PermissionsScript"/>, contracts.md 9.102). The state comes from <see cref="IScriptHost.PermissionQuery"/>,
/// a new decision for the document's origin reaches <see cref="IScriptHost.SetPermissionListener"/>. Engine thread only.
/// </summary>
internal sealed class PermissionsBindings
{
    public PermissionsBindings(Realm realm)
    {
        var native = new JsObject(realm.ObjectPrototype);
        // query(name, done): asks the host; false without permissions. done(state) runs as a task of its own once it is known.
        Set(realm, native, "query", args =>
        {
            var done = WebIdl.Arg(args, 1);
            Task<string>? task = null;
            var completion = realm.CallbackOf(new NativeFunction(realm, "complete", 0, (_, _) =>
                Operations.Call(done, Undefined.Value, [task!.IsCompletedSuccessfully ? task.Result : "denied"], "done")));
            task = realm.Host.PermissionQuery(Operations.ToString(WebIdl.Arg(args, 0)), completion);
            return task is not null;
        });
        Set(realm, native, "listen", args =>
        {
            realm.Host.SetPermissionListener(realm.CallbackOf((JsFunction)WebIdl.Arg(args, 0)));
            return Undefined.Value;
        });
        realm.RunBindingScript(PermissionsScript.Source, PermissionsScript.SourceUrl, [native]);
    }

    private static void Set(Realm realm, JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => body(args)), PropertyFlags.All));
}
