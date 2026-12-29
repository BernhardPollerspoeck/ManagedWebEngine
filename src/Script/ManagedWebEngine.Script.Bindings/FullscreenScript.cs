namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The Fullscreen API in JavaScript, shared by both script engines (contracts.md 9.102, #1575): requestFullscreen,
/// exitFullscreen, fullscreenElement, fullscreenEnabled and the legacy fullscreen. The engine calls it with its native
/// operations: enabled(), element(document) (the retargeted fullscreen element or null), request(element, done) and
/// exit(done) (false without fullscreen; done(null) or done(message) once the host answered).
/// </summary>
public static class FullscreenScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:fullscreen-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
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
