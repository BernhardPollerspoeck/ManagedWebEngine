using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The async Clipboard API of a document in a secure context (#1423): <c>navigator.clipboard</c> (Clipboard with readText,
/// read, writeText and write) and ClipboardItem, written in JavaScript (<see cref="Source"/>). Whether the document may use
/// the clipboard now (user activation, top-level or same-origin frame) is <see cref="IScriptHost.ClipboardDenied"/>'s
/// answer, NotAllowedError when it says no; writing goes to <see cref="IScriptHost.ClipboardWrite"/>, reading to
/// <see cref="IScriptHost.ClipboardRead"/>, which asks the host. write takes text/plain and text/html.
/// </summary>
internal sealed class ClipboardBindings
{
    /// <summary>The script URL of the Clipboard API's JavaScript; never a page position.</summary>
    public const string SourceUrl = ClipboardScript.SourceUrl;

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    public ClipboardBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        native.Set("denied", new ClrFunction(engine, "denied", (_, args) =>
            _host.ClipboardDenied(TypeConverter.ToBoolean(args[0])) is { } message ? message : JsValue.Null));
        native.Set("write", new ClrFunction(engine, "write", (_, args) =>
        {
            _host.ClipboardWrite(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1]));
            return JsValue.Undefined;
        }));
        native.Set("read", new ClrFunction(engine, "read", Read));
        engine.Call(engine.Evaluate(Prepared), native);
    }

    // read(done): asks the host; false without a clipboard. done(null) (refused) or done({ text, html, files }) runs as a
    // task of its own once the host answered; a file is [name, type, lastModified, bytes as a binary string].
    private JsValue Read(JsValue thisValue, JsValue[] args)
    {
        var done = args[0];
        Task<ScriptClipboardData>? task = null;
        var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
        {
            Complete(task!, done);
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = _host.ClipboardRead(completion);
        return task is not null;
    }

    private void Complete(Task<ScriptClipboardData> task, JsValue done)
    {
        if (!task.IsCompletedSuccessfully || !task.Result.Allowed)
        {
            _engine.Call(done, JsValue.Null);
            return;
        }

        var data = task.Result;
        var result = new JsObject(_engine);
        result.Set("text", data.Text);
        result.Set("html", data.Html);
        result.Set("files", new JsArray(_engine, [.. data.Files.Select(file =>
            (JsValue)new JsArray(_engine, [file.Name, file.Type, file.LastModified, System.Text.Encoding.Latin1.GetString(file.Bytes)]))]));
        _engine.Call(done, result);
    }

    // Parsed once per process: every secure document's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = ClipboardScript.Source;
}
