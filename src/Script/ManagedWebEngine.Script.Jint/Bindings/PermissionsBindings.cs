using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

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
    public const string SourceUrl = "managedwebengine:permissions-bindings";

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

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const KEY = {};
          const NAMES = ['camera', 'microphone', 'display-capture'];
          const statuses = new Map();   // name -> the realm's one PermissionStatus of it, so repeated queries do not pile up

          class PermissionStatus extends EventTarget {
            #name; #state; #onchange = null;
            constructor(key, name, state) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
              this.#name = name;
              this.#state = state;
            }
            get name() { return this.#name; }
            get state() { return this.#state; }
            get onchange() { return this.#onchange; }
            set onchange(value) {
              if (this.#onchange) this.removeEventListener('change', this.#onchange);
              this.#onchange = typeof value === 'function' ? value : null;
              if (this.#onchange) this.addEventListener('change', this.#onchange);
            }
            _update(name, state) {
              if (name === this.#name && state !== this.#state) {
                this.#state = state;
                this.dispatchEvent(new Event('change'));
              }
            }
          }
          const update = PermissionStatus.prototype._update;
          delete PermissionStatus.prototype._update;
          tag(PermissionStatus, 'PermissionStatus');

          class Permissions {
            constructor(key) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
            }
            query(descriptor) {
              return new Promise((resolve, reject) => {
                if (descriptor === null || typeof descriptor !== 'object') {
                  reject(new TypeError("Failed to execute 'query' on 'Permissions': parameter 1 is not of type 'PermissionDescriptor'."));
                  return;
                }
                if (descriptor.name === undefined) {
                  reject(new TypeError("Failed to execute 'query' on 'Permissions': Failed to read the 'name' property from 'PermissionDescriptor': Required member is undefined."));
                  return;
                }
                const name = String(descriptor.name);
                if (!NAMES.includes(name)) {
                  reject(new TypeError(`Failed to execute 'query' on 'Permissions': The provided value '${name}' is not a valid enum value of type PermissionName.`));
                  return;
                }
                const started = native.query(name, (state) => {
                  let status = statuses.get(name);
                  if (status) update.call(status, name, state);
                  else statuses.set(name, status = new PermissionStatus(KEY, name, state));
                  resolve(status);
                });
                if (!started) reject(new DOMException("Failed to execute 'query' on 'Permissions': The permissions are not available.", 'InvalidStateError'));
              });
            }
          }
          tag(Permissions, 'Permissions');

          native.listen((name, state) => { for (const status of statuses.values()) update.call(status, name, state); });
          define('Permissions', Permissions);
          define('PermissionStatus', PermissionStatus);
          const permissions = new Permissions(KEY);
          Object.defineProperty(Navigator.prototype, 'permissions', { get() { return permissions; }, enumerable: true, configurable: true });
        })
        """;
}
