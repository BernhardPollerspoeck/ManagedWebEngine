using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The Fullscreen API of a realm with a document (#1575): <c>Element.requestFullscreen()</c>, <c>Document.exitFullscreen()</c>,
/// <c>fullscreenElement</c>, <c>fullscreenEnabled</c> and the legacy <c>fullscreen</c>, the JavaScript Jint runs
/// (<see cref="FullscreenScript"/>, contracts.md 9.102). The checks, the host's answer and the events are the host's
/// (<see cref="IScriptHost.RequestFullscreen"/>, <see cref="IScriptHost.ExitFullscreen"/>). Engine thread only.
/// </summary>
internal sealed class FullscreenBindings
{
    private readonly Realm _realm;

    public FullscreenBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        var host = realm.Host;
        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "enabled", _ => host.FullscreenEnabled);
        Set(native, "element", args =>
            WebIdl.Arg(args, 0) is HostObject { Target: Document document } wrapper && wrapper.Bindings == dom
                ? dom.Wrap(Retargeted(Fullscreen.ElementOf(document)))
                : null!);
        Set(native, "request", args =>
            WebIdl.Arg(args, 0) is HostObject { Target: Element element } wrapper && wrapper.Bindings == dom
            && Start(callback => host.RequestFullscreen(element, callback), WebIdl.Arg(args, 1)));
        Set(native, "exit", args => Start(host.ExitFullscreen, WebIdl.Arg(args, 0)));
        realm.RunBindingScript(FullscreenScript.Source, FullscreenScript.SourceUrl, [native]);
    }

    // document.fullscreenElement is retargeted against the document, as document.activeElement: an element in a shadow tree
    // shows as the host of its outermost shadow root, so a closed shadow root stays closed.
    private static Element? Retargeted(Element? element)
    {
        while (element?.GetRootNode() is ShadowRoot shadow)
        {
            element = shadow.Host;
        }

        return element;
    }

    // Starts the host's request; done(null) or done(message) runs as a task of its own once it is complete. False: no fullscreen.
    private bool Start(Func<ScriptCallback, Task<string?>?> start, object done)
    {
        Task<string?>? task = null;
        var completion = _realm.CallbackOf(new NativeFunction(_realm, "complete", 0, (_, _) =>
            Operations.Call(done, Undefined.Value,
                [task!.IsCompletedSuccessfully && task.Result is null ? null! : task.IsCompletedSuccessfully ? task.Result! : "Fullscreen error"], "done")));
        task = start(completion);
        return task is not null;
    }

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));
}
