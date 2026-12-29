using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Permissions API of a window (#1504): <c>navigator.permissions.query({ name })</c> for camera, microphone and
/// display-capture, resolving to a PermissionStatus (state "granted", "denied" or "prompt", and onchange), written in
/// JavaScript (<see cref="Source"/>). The state comes from <see cref="IScriptHost.PermissionQuery"/>, which asks the host;
/// a new decision for the document's origin reaches <see cref="IScriptHost.SetPermissionListener"/>, and the PermissionStatus
/// of that name fires change when its state differs. A realm keeps one PermissionStatus per name, which every query of the
/// name resolves to (and updates), so a page that polls does not pile up objects. Other names reject TypeError, as in Chrome for an
/// unknown name.
/// </summary>
internal sealed class PermissionsBindings
{
    /// <summary>The script URL of the Permissions API's JavaScript; never a page position.</summary>
    public const string SourceUrl = PermissionsScript.SourceUrl;

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    public PermissionsBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        native.Set("query", new ClrFunction(engine, "query", Query));
        native.Set("listen", new ClrFunction(engine, "listen", (_, args) =>
        {
            _host.SetPermissionListener(new JintRealm.JintCallback(args[0], [], null));
            return JsValue.Undefined;
        }));
        engine.Call(engine.Evaluate(Prepared), native);
    }

    // query(name, done): asks the host; false without permissions. done(state) runs as a task of its own once it is known.
    private JsValue Query(JsValue thisValue, JsValue[] args)
    {
        var done = args[1];
        Task<string>? task = null;
        var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
        {
            _engine.Call(done, task!.IsCompletedSuccessfully ? task.Result : "denied");
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = _host.PermissionQuery(TypeConverter.ToString(args[0]), completion);
        return task is not null;
    }

    // Parsed once per process: every window's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = PermissionsScript.Source;
}
