using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Media Capture and Streams of a window (#1506, #1578): the JavaScript of <see cref="MediaCaptureScript"/>, the same Jint
/// runs (<c>navigator.mediaDevices</c>, MediaStream, MediaStreamTrack, MediaDeviceInfo, InputDeviceInfo,
/// OverconstrainedError and <c>HTMLMediaElement.srcObject</c>), over the host's capture (<see cref="IScriptHost.GetUserMedia"/>,
/// <see cref="IScriptHost.EnumerateMediaDevices"/>, <see cref="IScriptHost.MediaTrackCommand"/>,
/// <see cref="IScriptHost.SetMediaCaptureListener"/>, <see cref="IScriptHost.SetMediaSourceObject"/>). This class gives the
/// script its native operations; constraints and answers pass as JSON. Engine thread only.
/// </summary>
internal sealed class MediaCaptureBindings
{
    private readonly DomBindings _dom;

    public MediaCaptureBindings(Realm realm, DomBindings dom)
    {
        _dom = dom;
        var host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        void Set(string name, Func<object[], object> body) =>
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => body(args)), PropertyFlags.All));

        // A request (getUserMedia, getDisplayMedia of #1515): its JSON argument goes to the host's call, and the done callback
        // gets the answer as JSON once it is known (AbortError when the call failed); true when the host took it.
        void Request(string name, Func<string, ScriptCallback, Task<string>?> call) => Set(name, args =>
        {
            var done = WebIdl.Arg(args, 1);
            Task<string>? task = null;
            var completion = realm.CallbackOf(new NativeFunction(realm, "complete", 0, (_, _) =>
            {
                Operations.Call(done, Undefined.Value,
                    [task!.IsCompletedSuccessfully ? task.Result : """{"error":"AbortError","message":"The request failed"}"""], "done");
                return Undefined.Value;
            }));
            task = call(Str(args, 0), completion);
            return task is not null;
        });

        Request("getUserMedia", host.GetUserMedia);
        Request("getDisplayMedia", host.GetDisplayMedia);
        Set("devices", _ => host.EnumerateMediaDevices());
        Set("command", args => host.MediaTrackCommand(Str(args, 0), Str(args, 1), Str(args, 2)));
        Set("listen", args =>
        {
            host.SetMediaCaptureListener(realm.CallbackOf(WebIdl.Arg(args, 0) as JsFunction ?? throw Operations.TypeError("Illegal invocation")));
            return Undefined.Value;
        });
        Set("setSource", args =>
        {
            if (WebIdl.Arg(args, 0) is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom)
            {
                host.SetMediaSourceObject(element, WebIdl.Arg(args, 1) is null or Undefined
                    ? null
                    : Str(args, 1).Split(',', StringSplitOptions.RemoveEmptyEntries));
            }

            return Undefined.Value;
        });
        StreamOf = (JsFunction)realm.RunBindingScript(MediaCaptureScript.Source, MediaCaptureScript.SourceUrl, [native]);
    }

    /// <summary>The script's function that makes a MediaStream of one live track from the track's JSON (#1511: a MediaStreamAudioDestinationNode's stream).</summary>
    public JsFunction StreamOf { get; }

    private static string Str(object[] args, int index) => Operations.ToString(WebIdl.Arg(args, index));
}
