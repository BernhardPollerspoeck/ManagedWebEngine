namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// <c>adoptedStyleSheets</c> of Document and ShadowRoot as an observable array (WebIDL ObservableArray, #1606), shared by
/// both script engines: the same array object per document or shadow root, whose reads start from the engine's sheets and
/// whose changes (<c>push</c>, an index, <c>length</c>, <c>delete</c>) go through the engine's own accessor, which checks
/// the sheets and sets them. Each engine evaluates it once per realm with a document, after its own accessors are defined.
/// </summary>
public static class AdoptedStyleSheetsScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:adopted-style-sheets";

    /// <summary>The script: a function expression the engine evaluates once per realm with a document and calls without arguments.</summary>
    public const string Source = """
        (function () {
          'use strict';
          const arrays = new WeakMap();
          const isIndex = (key) => typeof key === 'string' && key !== '4294967295' && String(key >>> 0) === key;
          for (const proto of [Document.prototype, ShadowRoot.prototype]) {
            const own = Object.getOwnPropertyDescriptor(proto, 'adoptedStyleSheets');
            Object.defineProperty(proto, 'adoptedStyleSheets', {
              get: { adoptedStyleSheets() {
                own.get.call(this); // the engine's receiver check
                let entry = arrays.get(this);
                if (entry === undefined) {
                  const root = this, target = [];
                  // Every access starts from the engine's sheets, so an array held across an assignment sees them too.
                  const sync = (t) => { const now = own.get.call(root); t.length = 0; t.push(...now); };
                  const proxy = new Proxy(target, {
                    get(t, key, receiver) { sync(t); return Reflect.get(t, key, receiver); },
                    has(t, key) { sync(t); return Reflect.has(t, key); },
                    ownKeys(t) { sync(t); return Reflect.ownKeys(t); },
                    getOwnPropertyDescriptor(t, key) { sync(t); return Reflect.getOwnPropertyDescriptor(t, key); },
                    set(t, key, value) {
                      sync(t);
                      if (isIndex(key)) {
                        const next = t.slice();
                        next[key] = value;
                        own.set.call(root, next);
                      }
                      const done = Reflect.set(t, key, value);
                      if (key === 'length') own.set.call(root, t.slice());
                      return done;
                    },
                    deleteProperty(t, key) {
                      sync(t);
                      const done = Reflect.deleteProperty(t, key);
                      own.set.call(root, t.filter(() => true));
                      return done;
                    },
                  });
                  entry = { target, proxy };
                  arrays.set(this, entry);
                }
                return entry.proxy;
              } }.adoptedStyleSheets,
              set: { adoptedStyleSheets(value) { own.set.call(this, value); } }.adoptedStyleSheets,
              enumerable: true,
              configurable: true,
            });
          }
        })
        """;
}
