using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The async Clipboard API of a document in a secure context (#1494): <c>navigator.clipboard</c> and ClipboardItem, the
/// JavaScript Jint runs (<see cref="ClipboardScript"/>, contracts.md 9.102). Whether the document may use the clipboard now
/// is <see cref="IScriptHost.ClipboardDenied"/>'s answer; writing goes to <see cref="IScriptHost.ClipboardWrite"/>, reading
/// to <see cref="IScriptHost.ClipboardRead"/>. Engine thread only.
/// </summary>
internal sealed class ClipboardBindings
{
    private readonly Realm _realm;

    public ClipboardBindings(Realm realm)
    {
        _realm = realm;
        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "denied", 1, args => realm.Host.ClipboardDenied(Operations.ToBoolean(WebIdl.Arg(args, 0))) ?? null!);
        Set(native, "write", 2, args =>
        {
            realm.Host.ClipboardWrite(Operations.ToString(WebIdl.Arg(args, 0)), Operations.ToString(WebIdl.Arg(args, 1)));
            return Undefined.Value;
        });
        Set(native, "read", 1, Read);
        realm.RunBindingScript(ClipboardScript.Source, ClipboardScript.SourceUrl, [native]);
    }

    // read(done): asks the host; false without a clipboard. done(null) (refused) or done({ text, html, files }) runs as a
    // task of its own once the host answered; a file is [name, type, lastModified, bytes as a binary string].
    private object Read(object[] args)
    {
        var done = WebIdl.Arg(args, 0);
        Task<ScriptClipboardData>? task = null;
        var completion = _realm.CallbackOf(new NativeFunction(_realm, "complete", 0, (_, _) =>
        {
            Complete(task!, done);
            return Undefined.Value;
        }));
        task = _realm.Host.ClipboardRead(completion);
        return task is not null;
    }

    private static void Complete(Task<ScriptClipboardData> task, object done)
    {
        if (!task.IsCompletedSuccessfully || !task.Result.Allowed)
        {
            Operations.Call(done, Undefined.Value, [null!], "done");
            return;
        }

        var data = task.Result;
        var result = Runtime.CreateObject();
        result.DefineOwn("text", new PropertySlot(data.Text, PropertyFlags.All));
        result.DefineOwn("html", new PropertySlot(data.Html, PropertyFlags.All));
        result.DefineOwn("files", new PropertySlot(Runtime.CreateArray([.. data.Files.Select(file =>
            Runtime.CreateArray([file.Name, file.Type, (double)file.LastModified, System.Text.Encoding.Latin1.GetString(file.Bytes)]))]),
            PropertyFlags.All));
        Operations.Call(done, Undefined.Value, [result], "done");
    }

    private void Set(JsObject target, string name, int length, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, length, (_, args) => body(args)), PropertyFlags.All));
}
