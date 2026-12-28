using System.Text;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The async Clipboard API of a document in a secure context (#1575): <c>navigator.clipboard</c> and ClipboardItem, the
/// JavaScript Jint runs (<see cref="ClipboardScript"/>, contracts.md 9.102), over <see cref="IScriptHost.ClipboardDenied"/>,
/// <see cref="IScriptHost.ClipboardWrite"/> and <see cref="IScriptHost.ClipboardRead"/>. Engine thread only.
/// </summary>
internal sealed class ClipboardBindings
{
    private readonly Realm _realm;

    public ClipboardBindings(Realm realm)
    {
        _realm = realm;
        var host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "denied", args => host.ClipboardDenied(Operations.ToBoolean(WebIdl.Arg(args, 0))) ?? (object)null!);
        Set(native, "write", args =>
        {
            host.ClipboardWrite(Operations.ToString(WebIdl.Arg(args, 0)), Operations.ToString(WebIdl.Arg(args, 1)));
            return Undefined.Value;
        });
        // read(done): asks the host; false without a clipboard. done(null) (refused) or done({ text, html, files }) runs as a
        // task of its own once the host answered; a file is [name, type, lastModified, bytes as a binary string].
        Set(native, "read", args =>
        {
            var done = WebIdl.Arg(args, 0);
            Task<ScriptClipboardData>? task = null;
            var completion = realm.CallbackOf(new NativeFunction(realm, "complete", 0, (_, _) => Complete(task!, done)));
            task = host.ClipboardRead(completion);
            return task is not null;
        });
        realm.RunBindingScript(ClipboardScript.Source, ClipboardScript.SourceUrl, [native]);
    }

    private object Complete(Task<ScriptClipboardData> task, object done)
    {
        if (!task.IsCompletedSuccessfully || !task.Result.Allowed)
        {
            return Operations.Call(done, Undefined.Value, [null!], "done");
        }

        var data = task.Result;
        var result = new JsObject(_realm.ObjectPrototype);
        result.DefineOwn("text", new PropertySlot(data.Text, PropertyFlags.All));
        result.DefineOwn("html", new PropertySlot(data.Html, PropertyFlags.All));
        result.DefineOwn("files", new PropertySlot(Runtime.CreateArray([.. data.Files.Select(file =>
            Runtime.CreateArray([file.Name, file.Type, (double)file.LastModified, Encoding.Latin1.GetString(file.Bytes)]))]), PropertyFlags.All));
        return Operations.Call(done, Undefined.Value, [result], "done");
    }

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));
}
