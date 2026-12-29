using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Media Capture and Streams of a window (#1506): <c>navigator.mediaDevices</c> (getUserMedia, enumerateDevices,
/// getSupportedConstraints, devicechange), MediaStream, MediaStreamTrack (stop, enabled, muted, onended, getSettings,
/// getConstraints, getCapabilities, applyConstraints, clone), MediaDeviceInfo, InputDeviceInfo, OverconstrainedError and
/// <c>HTMLMediaElement.srcObject</c>, written in JavaScript (<see cref="MediaCaptureScript"/>, shared with the own engine Script.IL, #1578). The logic is the host's
/// (<see cref="IScriptHost.GetUserMedia"/>, <see cref="IScriptHost.MediaTrackCommand"/> and the others, engine-neutral): the
/// constraints and the answers pass as JSON. mediaDevices is there in every window, so an insecure context and a Permissions
/// Policy without camera or microphone reject getUserMedia with NotAllowedError (the host refuses them without asking).
/// getDisplayMedia (#1515) answers with one video track of the screen or window the person chose in the host, and with an
/// audio track of the system's sound where the person allowed it (#1516)
/// (<see cref="IScriptHost.GetDisplayMedia"/>); its settings add displaySurface, cursor and logicalSurface.
/// </summary>
internal sealed class MediaCaptureBindings
{
    /// <summary>The script URL of the capture API's JavaScript; never a page position.</summary>
    public const string SourceUrl = MediaCaptureScript.SourceUrl;

    private readonly Engine _engine;

    public MediaCaptureBindings(Engine engine, IScriptHost host, JintRealm realm)
    {
        _engine = engine;
        var native = new JsObject(engine);
        native.Set("getUserMedia", Request("getUserMedia", host.GetUserMedia));
        // getDisplayMedia (#1515): the same answer as getUserMedia's, one video track of a screen or window (and its sound, #1516).
        native.Set("getDisplayMedia", Request("getDisplayMedia", host.GetDisplayMedia));
        native.Set("devices", new ClrFunction(engine, "devices", (_, _) => host.EnumerateMediaDevices()));
        native.Set("command", new ClrFunction(engine, "command", (_, args) =>
            host.MediaTrackCommand(TypeConverter.ToString(args[0]), TypeConverter.ToString(args[1]), TypeConverter.ToString(args[2]))));
        native.Set("listen", new ClrFunction(engine, "listen", (_, args) =>
        {
            host.SetMediaCaptureListener(new JintRealm.JintCallback(args[0], [], null));
            return JsValue.Undefined;
        }));
        native.Set("setSource", new ClrFunction(engine, "setSource", (_, args) =>
        {
            if (args[0] is NodeWrapper { Node: Element element })
            {
                host.SetMediaSourceObject(element, args[1].IsNull()
                    ? null
                    : TypeConverter.ToString(args[1]).Split(',', StringSplitOptions.RemoveEmptyEntries));
            }

            return JsValue.Undefined;
        }));
        realm.MediaStreamOf = engine.Call(engine.Evaluate(Prepared), native);
    }

    // A native request of the realm's (getUserMedia, getDisplayMedia): its JSON argument goes to the host's call, and the done
    // callback gets the answer as JSON once it is known (AbortError when the call failed); true when the host took it.
    private ClrFunction Request(string name, Func<string, ScriptCallback, Task<string>?> call) => new(_engine, name, (_, args) =>
    {
        var done = args[1];
        Task<string>? task = null;
        var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
        {
            _engine.Call(done, task!.IsCompletedSuccessfully ? task.Result : """{"error":"AbortError","message":"The request failed"}""");
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = call(TypeConverter.ToString(args[0]), completion);
        return task is not null;
    });

    // Parsed once per process: every window's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(MediaCaptureScript.Source, SourceUrl);
}
