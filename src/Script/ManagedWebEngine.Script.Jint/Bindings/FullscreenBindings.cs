using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The Fullscreen API of a realm with a document (#1507): <c>Element.requestFullscreen()</c>, <c>Document.exitFullscreen()</c>,
/// <c>fullscreenElement</c>, <c>fullscreenEnabled</c> and the legacy <c>fullscreen</c>, written in JavaScript
/// (<see cref="Source"/>). The checks, the host's answer and the events are the host's (<see cref="IScriptHost.RequestFullscreen"/>,
/// <see cref="IScriptHost.ExitFullscreen"/>); a refused request rejects with a TypeError, as in Chrome.
/// </summary>
internal sealed class FullscreenBindings
{
    /// <summary>The script URL of the Fullscreen API's JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:fullscreen-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    public FullscreenBindings(Engine engine, IScriptHost host, DomBindings bindings)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        native.Set("enabled", new ClrFunction(engine, "enabled", (_, _) => _host.FullscreenEnabled));
        native.Set("element", new ClrFunction(engine, "element", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } ? bindings.Wrap(Retargeted(Fullscreen.ElementOf(document))) : JsValue.Null));
        native.Set("request", new ClrFunction(engine, "request", (_, args) =>
            args[0] is NodeWrapper { Node: Element element } && Start(callback => _host.RequestFullscreen(element, callback), args[1])));
        native.Set("exit", new ClrFunction(engine, "exit", (_, args) => Start(_host.ExitFullscreen, args[0])));
        engine.Call(engine.Evaluate(Prepared), native);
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
    private bool Start(Func<ScriptCallback, Task<string?>?> start, JsValue done)
    {
        Task<string?>? task = null;
        var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
        {
            _engine.Call(done, task!.IsCompletedSuccessfully && task.Result is null ? JsValue.Null : task.IsCompletedSuccessfully ? task.Result! : "Fullscreen error");
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = start(completion);
        return task is not null;
    }

    // Parsed once per process: every document's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const method = (proto, name, fn) => Object.defineProperty(proto, name, { value: fn, writable: true, enumerable: true, configurable: true });
          const getter = (proto, name, get) => Object.defineProperty(proto, name, { get, enumerable: true, configurable: true });
          const settle = (what, iface, start) => new Promise((resolve, reject) => {
            const started = start((error) => {
              if (error === null) resolve();
              else reject(new TypeError(`Failed to execute '${what}' on '${iface}': ${error}`));
            });
            if (!started) reject(new TypeError(`Failed to execute '${what}' on '${iface}': Fullscreen is not supported`));
          });
          const element = (o) => { if (!(o instanceof Element)) throw new TypeError('Illegal invocation'); return o; };
          const document = (o) => { if (!(o instanceof Document)) throw new TypeError('Illegal invocation'); return o; };

          method(Element.prototype, 'requestFullscreen', function requestFullscreen(options) {
            const self = element(this);
            return settle('requestFullscreen', 'Element', (done) => native.request(self, done));
          });
          method(Document.prototype, 'exitFullscreen', function exitFullscreen() {
            document(this);
            return settle('exitFullscreen', 'Document', (done) => native.exit(done));
          });
          getter(Document.prototype, 'fullscreenElement', function () { return native.element(document(this)); });
          getter(Document.prototype, 'fullscreenEnabled', function () { document(this); return native.enabled(); });
          getter(Document.prototype, 'fullscreen', function () { return native.element(document(this)) !== null; });
        })
        """;
}
