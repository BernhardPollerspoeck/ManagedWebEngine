namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The Permissions API in JavaScript, shared by both script engines (contracts.md 9.102, #1575): <c>navigator.permissions</c>
/// and PermissionStatus. The engine calls it with its native operations: query(name, done) (false without permissions) and
/// listen(callback) (the host's permission listener).
/// </summary>
public static class PermissionsScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:permissions-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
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
