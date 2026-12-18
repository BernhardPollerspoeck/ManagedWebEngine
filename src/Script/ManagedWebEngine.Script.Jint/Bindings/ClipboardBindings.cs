using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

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
    public const string SourceUrl = "managedwebengine:clipboard-bindings";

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

    private const string Source = """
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
