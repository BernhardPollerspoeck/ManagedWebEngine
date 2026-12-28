namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The async Clipboard API in JavaScript, shared by both script engines (contracts.md 9.102, #1575): <c>navigator.clipboard</c>
/// and ClipboardItem. The engine calls it with its native operations: denied(write) (the refusal's message or null),
/// write(text, html) and read(done) (false without a clipboard; done(null) or done({ text, html, files }), a file as
/// [name, type, lastModified, bytes as a binary string]).
/// </summary>
public static class ClipboardScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:clipboard-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const fail = (name, message) => new DOMException(message, name);
          const KEY = {};
          const S = new WeakMap();   // object -> its internal slots
          const READABLE = ['text/plain', 'text/html', 'image/png'];
          function bytes(bin) {
            const out = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
            return out;
          }

          class ClipboardItem {
            constructor(items, options = {}) {
              if (items === null || typeof items !== 'object') {
                throw new TypeError("Failed to construct 'ClipboardItem': The provided value is not of type 'record<DOMString, (Blob or DOMString or Promise)>'.");
              }
              const entries = Object.keys(items).map((type) => [String(type), items[type]]);
              if (entries.length === 0) throw new TypeError("Failed to construct 'ClipboardItem': Empty dictionary argument");
              const style = options && options.presentationStyle !== undefined ? String(options.presentationStyle) : 'unspecified';
              S.set(this, { entries, style });
            }
            get types() { return Object.freeze(S.get(this).entries.map(([type]) => type)); }
            get presentationStyle() { return S.get(this).style; }
            getType(type) {
              type = String(type);
              const entry = S.get(this).entries.find(([t]) => t === type);
              if (!entry) return Promise.reject(fail('NotFoundError', `Failed to execute 'getType' on 'ClipboardItem': The type '${type}' was not found`));
              return Promise.resolve(entry[1]).then((value) => (value instanceof g.Blob ? value : new g.Blob([String(value)], { type })));
            }
            static supports(type) { return READABLE.includes(String(type)); }
          }
          tag(ClipboardItem, 'ClipboardItem');

          function read(what) {
            return new Promise((resolve, reject) => {
              const denied = native.denied(true);
              if (denied !== null) { reject(fail('NotAllowedError', `Failed to execute '${what}' on 'Clipboard': ${denied}`)); return; }
              const started = native.read((result) => {
                if (result === null) reject(fail('NotAllowedError', `Failed to execute '${what}' on 'Clipboard': Read permission denied.`));
                else resolve(result);
              });
              if (!started) reject(fail('NotAllowedError', `Failed to execute '${what}' on 'Clipboard': The clipboard is not available.`));
            });
          }
          function allowWrite(what) {
            const denied = native.denied(false);
            return denied === null ? null : fail('NotAllowedError', `Failed to execute '${what}' on 'Clipboard': ${denied}`);
          }

          class Clipboard extends EventTarget {
            constructor(key) {
              if (key !== KEY) throw new TypeError('Illegal constructor');
              super();
            }
            readText() { return read('readText').then((data) => data.text); }
            read() {
              return read('read').then((data) => {
                const items = {};
                if (data.text.length > 0) items['text/plain'] = new g.Blob([data.text], { type: 'text/plain' });
                if (data.html.length > 0) items['text/html'] = new g.Blob([data.html], { type: 'text/html' });
                const image = data.files.find(([, type]) => type === 'image/png');
                if (image) items['image/png'] = new g.Blob([bytes(image[3])], { type: 'image/png' });
                return Object.keys(items).length > 0 ? [new ClipboardItem(items)] : [];
              });
            }
            writeText(data) {
              if (arguments.length < 1) return Promise.reject(new TypeError("Failed to execute 'writeText' on 'Clipboard': 1 argument required, but only 0 present."));
              const denied = allowWrite('writeText');
              if (denied) return Promise.reject(denied);
              native.write(String(data), '');
              return Promise.resolve(undefined);
            }
            write(data) {
              let items;
              try {
                items = Array.from(data);
              } catch (e) {
                return Promise.reject(new TypeError("Failed to execute 'write' on 'Clipboard': The provided value cannot be converted to a sequence."));
              }
              if (items.some((item) => !S.has(item))) {
                return Promise.reject(new TypeError("Failed to execute 'write' on 'Clipboard': Failed to convert value to 'ClipboardItem'."));
              }
              const denied = allowWrite('write');
              if (denied) return Promise.reject(denied);
              if (items.length > 1) return Promise.reject(fail('NotAllowedError', "Failed to execute 'write' on 'Clipboard': Support for multiple ClipboardItems is not implemented."));
              return (async () => {
                let text = '';
                let html = '';
                for (const [type, value] of items.length ? S.get(items[0]).entries : []) {
                  if (type !== 'text/plain' && type !== 'text/html') {
                    throw fail('NotAllowedError', `Failed to execute 'write' on 'Clipboard': Type ${type} not supported on write.`);
                  }
                  const resolved = await value;
                  const content = resolved instanceof g.Blob ? await resolved.text() : String(resolved);
                  if (type === 'text/plain') text = content;
                  else html = content;
                }
                native.write(text, html);
              })();
            }
          }
          tag(Clipboard, 'Clipboard');

          define('Clipboard', Clipboard);
          define('ClipboardItem', ClipboardItem);
          const clipboard = new Clipboard(KEY);
          Object.defineProperty(Navigator.prototype, 'clipboard', { get() { return clipboard; }, enumerable: true, configurable: true });
        })
        """;
}
