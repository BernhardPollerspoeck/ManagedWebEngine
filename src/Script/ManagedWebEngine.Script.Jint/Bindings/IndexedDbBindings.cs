using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// IndexedDB of a realm with a document (#1196): IDBFactory (<c>indexedDB</c>: open, deleteDatabase, databases, cmp),
/// IDBDatabase, IDBObjectStore, IDBIndex, IDBTransaction (auto-commit once a task placed no new request), IDBRequest and
/// IDBOpenDBRequest (upgradeneeded, blocked), IDBVersionChangeEvent, IDBCursor, IDBCursorWithValue, IDBKeyRange and
/// DOMStringList. The interfaces, the request queue and the scheduling of the transactions (per realm) are written in
/// JavaScript (<see cref="Source"/>, on top of the DOM bindings' EventTarget, Event and DOMException); the databases are the
/// host's (<see cref="IScriptHost.GetIndexedDb"/>). Keys become <see cref="IndexedDbKey"/>s here; values are stored as the
/// realm's structured clone (<see cref="JintRealm.SerializeValue"/>, the same algorithm as postMessage) in the bytes of
/// <see cref="StructuredDataCodec"/>.
/// </summary>
internal sealed class IndexedDbBindings
{
    /// <summary>The script URL of the IndexedDB interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:indexeddb-bindings";

    private readonly Engine _engine;
    private readonly IScriptHost _host;
    private readonly JintRealm _realm;
    private readonly Dictionary<int, IIndexedDbDatabase> _databases = [];
    private readonly Dictionary<IIndexedDbDatabase, int> _handles = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, IIndexedDbTransaction> _transactions = [];
    private readonly JsValue _isView;
    private IIndexedDbOrigin? _origin;
    private int _lastHandle;

    public IndexedDbBindings(Engine engine, IScriptHost host, JintRealm realm)
    {
        _engine = engine;
        _host = host;
        _realm = realm;
        _isView = realm.Constructor("ArrayBuffer").Get("isView");

        var native = new JsObject(engine);
        native.Set("available", Function("available", (_, _) => Origin() is not null));
        native.Set("databases", Function("databases", (_, _) => new JsArray(_engine,
            [.. (Origin()?.Databases ?? []).Select(d => (JsValue)new JsArray(_engine, [d.Name, d.Version]))])));
        native.Set("open", Function("open", (_, a) =>
        {
            // One handle per database object, so opening again and again does not pile up handles.
            var database = Origin()!.Open(Text(a, 0));
            if (!_handles.TryGetValue(database, out var handle))
            {
                _handles[database] = handle = ++_lastHandle;
                _databases[handle] = database;
            }

            return handle;
        }));
        native.Set("version", Function("version", (_, a) => _databases[Handle(a, 0)].Version));
        native.Set("remove", Function("remove", (_, a) =>
        {
            var origin = Origin()!;
            var name = Text(a, 0);
            var database = origin.Open(name);
            var version = database.Version;
            origin.Delete(name);
            if (_handles.Remove(database, out var handle))
            {
                _databases.Remove(handle);
            }

            return version;
        }));
        native.Set("schema", Function("schema", (_, a) => Schema(TypeConverter.ToBoolean(a[1]) ? Tx(a).Stores : _databases[Handle(a, 0)].Stores)));
        native.Set("begin", Function("begin", (_, a) =>
        {
            _transactions[++_lastHandle] = _databases[Handle(a, 0)].Begin(TypeConverter.ToBoolean(a[1]));
            return _lastHandle;
        }));
        native.Set("setVersion", Function("setVersion", (_, a) => Void(() => Tx(a).SetVersion((long)TypeConverter.ToNumber(a[1])))));
        native.Set("createStore", Function("createStore", (_, a) =>
            Void(() => Tx(a).CreateStore(Text(a, 1), KeyPath(a[2]), TypeConverter.ToBoolean(a[3])))));
        native.Set("deleteStore", Function("deleteStore", (_, a) => Void(() => Tx(a).DeleteStore(Text(a, 1)))));
        native.Set("renameStore", Function("renameStore", (_, a) => Void(() => Tx(a).RenameStore(Text(a, 1), Text(a, 2)))));
        native.Set("createIndex", Function("createIndex", (_, a) =>
        {
            var entries = ((JsArray)a[6]).Select(e =>
            {
                var entry = (JsArray)e;
                return new KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>(Key(entry[0]), Keys(entry[1]));
            }).ToArray();
            var index = new IndexedDbIndexSchema(Text(a, 2), KeyPath(a[3])!, TypeConverter.ToBoolean(a[4]), TypeConverter.ToBoolean(a[5]));
            return Tx(a).CreateIndex(Text(a, 1), index, entries);
        }));
        native.Set("deleteIndex", Function("deleteIndex", (_, a) => Void(() => Tx(a).DeleteIndex(Text(a, 1), Text(a, 2)))));
        native.Set("renameIndex", Function("renameIndex", (_, a) => Void(() => Tx(a).RenameIndex(Text(a, 1), Text(a, 2), Text(a, 3)))));
        native.Set("generateKey", Function("generateKey", (_, a) => Tx(a).GenerateKey(Text(a, 1)) is { } key ? key.Number : JsValue.Null));
        native.Set("put", Function("put", (_, a) =>
        {
            var indexKeys = new Dictionary<string, IReadOnlyList<IndexedDbKey>>(StringComparer.Ordinal);
            if (a[4] is ObjectInstance keys)
            {
                foreach (var property in keys.GetOwnPropertyKeys())
                {
                    indexKeys[property.ToString()] = Keys(keys.Get(property));
                }
            }

            var value = StructuredDataCodec.Encode(_realm.SerializeValue(a[3], []));
            return (int)Tx(a).Put(Text(a, 1), Key(a[2]), value, indexKeys, TypeConverter.ToBoolean(a[5]));
        }));
        native.Set("deleteRange", Function("deleteRange", (_, a) => Tx(a).Delete(Text(a, 1), Range(a[2]) ?? new IndexedDbKeyRange(null, null, false, false))));
        native.Set("clear", Function("clear", (_, a) => Void(() => Tx(a).Clear(Text(a, 1)))));
        native.Set("getAll", Function("getAll", (_, a) => new JsArray(_engine,
        [
            .. Tx(a).GetAll(Text(a, 1), OptionalText(a[2]), Range(a[3]), (IndexedDbDirection)(int)TypeConverter.ToNumber(a[4]),
                (int)TypeConverter.ToNumber(a[5])).Select(r => Record(r, TypeConverter.ToBoolean(a[6]))),
        ])));
        native.Set("count", Function("count", (_, a) => Tx(a).Count(Text(a, 1), OptionalText(a[2]), Range(a[3]))));
        native.Set("next", Function("next", (_, a) =>
            Tx(a).Next(Text(a, 1), OptionalText(a[2]), Range(a[3]), (IndexedDbDirection)(int)TypeConverter.ToNumber(a[4]), OptionalKey(a[5]),
                OptionalKey(a[6]), OptionalKey(a[7]), OptionalKey(a[8])) is { } record
                ? Record(record, TypeConverter.ToBoolean(a[9]))
                : JsValue.Null));
        native.Set("commit", Function("commit", (_, a) => Void(() =>
        {
            try
            {
                Tx(a).Commit();
            }
            finally
            {
                // A commit that fails has undone the transaction: it is over either way.
                _transactions.Remove(Handle(a, 0));
            }
        })));
        native.Set("abort", Function("abort", (_, a) => Void(() =>
        {
            try
            {
                Tx(a).Abort();
            }
            finally
            {
                // An abort that fails (its storage is gone, #1565) ends the transaction too.
                _transactions.Remove(Handle(a, 0));
            }
        })));
        native.Set("key", Function("key", (_, a) => ToKey(a.Length > 0 ? a[0] : JsValue.Undefined, []) is { } key ? FromKey(key) : JsValue.Undefined));
        native.Set("cmp", Function("cmp", (_, a) => IndexedDbKey.Compare(Key(a[0]), Key(a[1]))));
        // StructuredSerializeForStorage: through the stored form, so what cannot be stored (a SharedArrayBuffer) throws here.
        native.Set("clone", Function("clone", (_, a) =>
            _realm.DeserializeValue(StructuredDataCodec.Decode(StructuredDataCodec.Encode(_realm.SerializeValue(a[0], []))), out JsValue[] _)));
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    private IIndexedDbOrigin? Origin() => _origin ??= _host.GetIndexedDb();

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) =>
        new(_engine, name, (thisValue, args) =>
        {
            try
            {
                return body(thisValue, args);
            }
            catch (DomException exception)
            {
                throw Error(exception.Name, exception.Message);
            }
            catch (InvalidOperationException exception)
            {
                throw Error("InvalidStateError", exception.Message);
            }
            catch (KeyNotFoundException exception)
            {
                throw Error("NotFoundError", exception.Message);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The backend could not read or write its storage (a full disk, a file another program holds).
                throw Error("UnknownError", exception.Message);
            }
        });

    private JavaScriptException Error(string name, string message) =>
        new(_engine.Construct("DOMException", new JsString(message), new JsString(name)));

    private static JsValue Void(Action body)
    {
        body();
        return JsValue.Undefined;
    }

    /// <summary>
    /// Aborts the transactions the realm leaves open when it ends (a navigation, a reload, a removed frame), as a document's
    /// transactions end with it. A backend shared by several processes holds a turn for them (#1565), which would otherwise
    /// stay taken.
    /// </summary>
    public void AbortOpenTransactions()
    {
        foreach (var transaction in _transactions.Values)
        {
            try
            {
                transaction.Abort();
            }
            catch (Exception exception) when (exception is InvalidOperationException or IOException)
            {
                // Finished meanwhile, or its storage is gone: nothing left to undo.
            }
        }

        _transactions.Clear();
    }

    private IIndexedDbTransaction Tx(JsValue[] args) =>
        _transactions.TryGetValue(Handle(args, 0), out var transaction) ? transaction : throw new InvalidOperationException("The transaction has finished.");

    private static int Handle(JsValue[] args, int index) => (int)TypeConverter.ToNumber(args[index]);

    private static string Text(JsValue[] args, int index) => TypeConverter.ToString(args[index]);

    private static string? OptionalText(JsValue value) => value.IsNull() || value.IsUndefined() ? null : TypeConverter.ToString(value);

    private static IndexedDbKeyPath? KeyPath(JsValue value) => value switch
    {
        JsArray array => new IndexedDbKeyPath([.. array.Select(TypeConverter.ToString)], true),
        _ when value.IsNull() || value.IsUndefined() => null,
        _ => IndexedDbKeyPath.Of(TypeConverter.ToString(value)),
    };

    private JsValue KeyPathValue(IndexedDbKeyPath? keyPath) => keyPath is null
        ? JsValue.Null
        : keyPath.IsArray ? new JsArray(_engine, [.. keyPath.Paths.Select(p => (JsValue)p)]) : keyPath.Paths[0];

    private JsArray Schema(IReadOnlyList<IndexedDbStoreSchema> stores) => new(_engine,
    [
        .. stores.Select(s => (JsValue)new JsArray(_engine,
        [
            s.Name, KeyPathValue(s.KeyPath), s.AutoIncrement,
            new JsArray(_engine, [.. s.Indexes.Select(i => (JsValue)new JsArray(_engine, [i.Name, KeyPathValue(i.KeyPath), i.Unique, i.MultiEntry]))]),
        ])),
    ]);

    private JsArray Record(IndexedDbRecord record, bool withValue) => new(_engine,
    [
        FromKey(record.Key), FromKey(record.PrimaryKey),
        withValue ? _realm.DeserializeValue(StructuredDataCodec.Decode(record.Value), out JsValue[] _) : JsValue.Undefined,
    ]);

    private IndexedDbKeyRange? Range(JsValue value) => value is JsArray range
        ? new IndexedDbKeyRange(OptionalKey(range[0]), OptionalKey(range[1]), TypeConverter.ToBoolean(range[2]), TypeConverter.ToBoolean(range[3]))
        : null;

    private IndexedDbKey Key(JsValue value) => ToKey(value, []) ?? throw new DomException("DataError", "The parameter is not a valid key.");

    private IndexedDbKey? OptionalKey(JsValue value) => value.IsUndefined() || value.IsNull() ? null : Key(value);

    private IndexedDbKey[] Keys(JsValue value) => value is JsArray array ? [.. array.Select(Key)] : [];

    /// <summary>IndexedDB 3.0 "convert a value to a key": null for an invalid key.</summary>
    private IndexedDbKey? ToKey(JsValue value, HashSet<ObjectInstance> seen)
    {
        switch (value)
        {
            case JsNumber number:
                return double.IsNaN(number.AsNumber()) ? null : IndexedDbKey.FromNumber(number.AsNumber());
            case JsString:
                return IndexedDbKey.FromString(value.ToString());
            case JsDate date:
                return double.IsNaN(date.DateValue) ? null : IndexedDbKey.FromDate(date.DateValue);
            case JsArrayBuffer buffer:
                return _realm.IsDetached(buffer) ? null : IndexedDbKey.FromBinary(_realm.ReadBytes(buffer));
            case JsArray array:
            {
                if (!seen.Add(array))
                {
                    return null;
                }

                var length = (long)TypeConverter.ToNumber(array.Get("length"));
                var keys = new List<IndexedDbKey>();
                for (var i = 0L; i < length; i++)
                {
                    if (!array.HasOwnProperty(i.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        || ToKey(array.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), seen) is not { } key)
                    {
                        return null;
                    }

                    keys.Add(key);
                }

                return IndexedDbKey.FromArray(keys);
            }

            case ObjectInstance view when TypeConverter.ToBoolean(_engine.Call(_isView, JsValue.Undefined, [view])):
            {
                if (view.Get("buffer") is not ObjectInstance buffer || _realm.IsDetached(buffer))
                {
                    return null;
                }

                var bytes = _realm.ReadBytes(buffer);
                var offset = (int)TypeConverter.ToNumber(view.Get("byteOffset"));
                var count = (int)TypeConverter.ToNumber(view.Get("byteLength"));
                return IndexedDbKey.FromBinary(bytes.AsSpan(offset, count).ToArray());
            }

            default:
                return null;
        }
    }

    /// <summary>IndexedDB 3.0 "convert a key to a value".</summary>
    private JsValue FromKey(IndexedDbKey key) => key.Type switch
    {
        IndexedDbKeyType.Number => key.Number,
        IndexedDbKeyType.Date => _engine.Construct(_realm.Constructor("Date"), key.Number),
        IndexedDbKeyType.String => key.Text!,
        IndexedDbKeyType.Binary => _realm.CreateBuffer(key.Binary!),
        _ => new JsArray(_engine, [.. key.Array!.Select(FromKey)]),
    };

    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const later = g.setTimeout.bind(g);
          const task = (fn) => later(fn, 0);
          const secret = Symbol('IndexedDB');
          const illegal = () => new TypeError('Illegal constructor');
          const state = new WeakMap();
          const S = (o, C) => { const s = state.get(o); if (!s || (C && !(o instanceof C))) throw new TypeError('Illegal invocation'); return s; };
          const error = (name, message) => new DOMException(message, name);
          const need = (n, args, what, iface) => {
            if (args.length < n) throw new TypeError(`Failed to execute '${what}' on '${iface}': ${n} argument${n > 1 ? 's' : ''} required, but only ${args.length} present.`);
          };
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const handlers = (C, names) => {
            for (const name of names) {
              const slot = Symbol(name);
              Object.defineProperty(C.prototype, 'on' + name, {
                get() { return this[slot] ? this[slot].handler : null; },
                set(value) {
                  if (this[slot]) this.removeEventListener(name, this[slot].listener);
                  if (typeof value !== 'function') { this[slot] = null; return; }
                  const listener = function (e) { if (value.call(this, e) === false) e.preventDefault(); };
                  this[slot] = { handler: value, listener };
                  this.addEventListener(name, listener);
                },
                enumerable: true, configurable: true,
              });
            }
          };
          const directions = ['next', 'nextunique', 'prev', 'prevunique'];

          // Keys, key ranges and key paths.
          const toKey = (value, what, iface) => {
            const key = native.key(value);
            if (key === undefined) throw error('DataError', `Failed to execute '${what}' on '${iface}': The parameter is not a valid key.`);
            return key;
          };
          const identifier = /^[$A-Z_a-zª-￿][$\wª-￿]*$/;
          const validPath = (p) => typeof p === 'string' && (p === '' || p.split('.').every((id) => identifier.test(id)));
          const normalizePath = (keyPath) => {
            if (keyPath === null || keyPath === undefined) return null;
            if (Array.isArray(keyPath) || (typeof keyPath === 'object' && typeof keyPath[Symbol.iterator] === 'function' && typeof keyPath !== 'string')) {
              const paths = Array.from(keyPath, String);
              if (paths.length === 0 || !paths.every(validPath)) throw error('SyntaxError', 'The keyPath argument contains an invalid key path.');
              return paths;
            }
            const path = String(keyPath);
            if (!validPath(path)) throw error('SyntaxError', 'The keyPath argument contains an invalid key path.');
            return path;
          };
          const failure = Symbol('failure');
          const evaluateOne = (value, path) => {
            if (path === '') return value;
            for (const id of path.split('.')) {
              if (typeof value === 'string' && id === 'length') value = value.length;
              else if (Array.isArray(value) && id === 'length') value = value.length;
              else if (value === null || typeof value !== 'object') return failure;
              else if (!Object.prototype.hasOwnProperty.call(value, id)) return failure;
              else value = value[id];
              if (value === undefined) return failure;
            }
            return value;
          };
          const evaluate = (value, keyPath) => {
            if (Array.isArray(keyPath)) {
              const result = [];
              for (const path of keyPath) { const v = evaluateOne(value, path); if (v === failure) return failure; result.push(v); }
              return result;
            }
            return evaluateOne(value, keyPath);
          };
          // The key of a value at a key path: failure (no value there), undefined (not a valid key) or the key.
          const extractKey = (value, keyPath) => { const v = evaluate(value, keyPath); return v === failure ? failure : native.key(v); };
          const indexKeys = (value, index) => {
            const v = evaluate(value, index.keyPath);
            if (v === failure) return [];
            if (index.multiEntry && Array.isArray(v)) {
              const keys = [];
              for (const item of v) { const k = native.key(item); if (k !== undefined && !keys.some((x) => native.cmp(x, k) === 0)) keys.push(k); }
              return keys;
            }
            const k = native.key(v);
            return k === undefined ? [] : [k];
          };
          const canInject = (value, path) => {
            const ids = path.split('.');
            ids.pop();
            for (const id of ids) {
              if (value === null || typeof value !== 'object') return false;
              if (!Object.prototype.hasOwnProperty.call(value, id)) return true;
              value = value[id];
            }
            return value !== null && typeof value === 'object';
          };
          const inject = (value, path, key) => {
            const ids = path.split('.');
            const last = ids.pop();
            for (const id of ids) {
              if (!Object.prototype.hasOwnProperty.call(value, id)) Object.defineProperty(value, id, { value: {}, writable: true, enumerable: true, configurable: true });
              value = value[id];
            }
            Object.defineProperty(value, last, { value: key, writable: true, enumerable: true, configurable: true });
          };

          class IDBKeyRange {
            constructor(token, lower, upper, lowerOpen, upperOpen) {
              if (token !== secret) throw illegal();
              state.set(this, { lower, upper, lowerOpen: !!lowerOpen, upperOpen: !!upperOpen });
            }
            get lower() { return S(this, IDBKeyRange).lower; }
            get upper() { return S(this, IDBKeyRange).upper; }
            get lowerOpen() { return S(this, IDBKeyRange).lowerOpen; }
            get upperOpen() { return S(this, IDBKeyRange).upperOpen; }
            includes(key) {
              need(1, arguments, 'includes', 'IDBKeyRange');
              const r = S(this, IDBKeyRange);
              key = toKey(key, 'includes', 'IDBKeyRange');
              if (r.lower !== undefined) { const c = native.cmp(r.lower, key); if (c > 0 || (c === 0 && r.lowerOpen)) return false; }
              if (r.upper !== undefined) { const c = native.cmp(r.upper, key); if (c < 0 || (c === 0 && r.upperOpen)) return false; }
              return true;
            }
            static only(value) { need(1, arguments, 'only', 'IDBKeyRange'); const k = toKey(value, 'only', 'IDBKeyRange'); return new IDBKeyRange(secret, k, k, false, false); }
            static lowerBound(lower, open) { need(1, arguments, 'lowerBound', 'IDBKeyRange'); return new IDBKeyRange(secret, toKey(lower, 'lowerBound', 'IDBKeyRange'), undefined, open, true); }
            static upperBound(upper, open) { need(1, arguments, 'upperBound', 'IDBKeyRange'); return new IDBKeyRange(secret, undefined, toKey(upper, 'upperBound', 'IDBKeyRange'), true, open); }
            static bound(lower, upper, lowerOpen, upperOpen) {
              need(2, arguments, 'bound', 'IDBKeyRange');
              lowerOpen = !!lowerOpen;
              upperOpen = !!upperOpen;
              const l = toKey(lower, 'bound', 'IDBKeyRange');
              const u = toKey(upper, 'bound', 'IDBKeyRange');
              const c = native.cmp(l, u);
              if (c > 0 || (c === 0 && (lowerOpen || upperOpen))) throw error('DataError', "Failed to execute 'bound' on 'IDBKeyRange': The lower key is greater than the upper key.");
              return new IDBKeyRange(secret, l, u, lowerOpen, upperOpen);
            }
          }
          tag(IDBKeyRange, 'IDBKeyRange');
          // A query (key, key range, null or undefined) as the natives' range: null for all, else [lower, upper, lowerOpen, upperOpen].
          const toRange = (query, what, iface, nullDisallowed) => {
            if (query instanceof IDBKeyRange) { const r = S(query); return [r.lower, r.upper, r.lowerOpen, r.upperOpen]; }
            if (query === undefined || query === null) {
              if (nullDisallowed) throw error('DataError', `Failed to execute '${what}' on '${iface}': No key or key range specified.`);
              return null;
            }
            const k = toKey(query, what, iface);
            return [k, k, false, false];
          };

          class DOMStringList {
            constructor(token, items) {
              if (token !== secret) throw illegal();
              state.set(this, items);
              items.forEach((item, i) => Object.defineProperty(this, i, { value: item, enumerable: true }));
            }
            get length() { return S(this, DOMStringList).length; }
            item(index) { const items = S(this, DOMStringList); index = Number(index) >>> 0; return index < items.length ? items[index] : null; }
            contains(value) { return S(this, DOMStringList).includes(String(value)); }
            [Symbol.iterator]() { return S(this, DOMStringList)[Symbol.iterator](); }
          }
          tag(DOMStringList, 'DOMStringList');
          const stringList = (items) => new DOMStringList(secret, [...items].sort((a, b) => (a < b ? -1 : a > b ? 1 : 0)));

          // Events.
          class IDBVersionChangeEvent extends Event {
            constructor(type, init = {}) {
              if (arguments.length === 0) throw new TypeError("Failed to construct 'IDBVersionChangeEvent': 1 argument required, but only 0 present.");
              super(type, init);
              init = init || {};
              state.set(this, { oldVersion: Number(init.oldVersion || 0), newVersion: init.newVersion === undefined || init.newVersion === null ? null : Number(init.newVersion) });
            }
            get oldVersion() { return S(this, IDBVersionChangeEvent).oldVersion; }
            get newVersion() { return S(this, IDBVersionChangeEvent).newVersion; }
          }
          tag(IDBVersionChangeEvent, 'IDBVersionChangeEvent');
          // Fires an event at the targets in turn (request, transaction, database), as far as it bubbles; true unless canceled.
          const fire = (targets, type, bubbles, cancelable, init) => {
            const event = init ? new IDBVersionChangeEvent(type, { bubbles, cancelable, ...init }) : new Event(type, { bubbles, cancelable });
            for (const target of targets) {
              if (!target) continue;
              target.dispatchEvent(event);
              if (!bubbles || event.cancelBubble) break;
            }
            return !event.defaultPrevented;
          };

          // Requests.
          class IDBRequest extends EventTarget {
            constructor(token, source, transaction) {
              if (token !== secret) throw illegal();
              super();
              state.set(this, { source, transaction, done: false, result: undefined, error: null });
            }
            get result() { const s = S(this, IDBRequest); if (!s.done) throw error('InvalidStateError', "Failed to read the 'result' property from 'IDBRequest': The request has not finished."); return s.result; }
            get error() { const s = S(this, IDBRequest); if (!s.done) throw error('InvalidStateError', "Failed to read the 'error' property from 'IDBRequest': The request has not finished."); return s.error; }
            get source() { return S(this, IDBRequest).source; }
            get transaction() { return S(this, IDBRequest).transaction; }
            get readyState() { return S(this, IDBRequest).done ? 'done' : 'pending'; }
          }
          tag(IDBRequest, 'IDBRequest');
          handlers(IDBRequest, ['success', 'error']);
          class IDBOpenDBRequest extends IDBRequest {
            constructor(token) { if (token !== secret) throw illegal(); super(secret, null, null); }
          }
          tag(IDBOpenDBRequest, 'IDBOpenDBRequest');
          handlers(IDBOpenDBRequest, ['blocked', 'upgradeneeded']);

          // Databases of this realm by name: the open connections, the queue of open and delete requests, the transactions.
          const registry = new Map();
          const entry = (name) => {
            if (!registry.has(name)) registry.set(name, { connections: new Set(), queue: [], transactions: [] });
            return registry.get(name);
          };
          // Runs the next open or delete request; one the backend fails (it cannot read its storage) ends with that error.
          const runQueue = (e) => {
            if (e.queue.length === 0 || e.queue[0].running) return;
            const item = e.queue[0];
            item.running = true;
            task(() => {
              try { item.run(); } catch (err) {
                const s = S(item.request);
                s.done = true;
                s.result = undefined;
                s.error = err;
                fire([item.request], 'error', true, true);
                finishQueued(e);
              }
            });
          };
          const finishQueued = (e) => { e.queue.shift(); runQueue(e); };
          // Fires versionchange at the other open connections, then blocked at the request while any stays open, then runs next().
          const whenClosed = (e, request, except, oldVersion, newVersion, next) => {
            for (const c of [...e.connections]) {
              if (c !== except && !S(c).closePending) fire([c], 'versionchange', false, false, { oldVersion, newVersion });
            }
            const open = () => [...e.connections].some((c) => c !== except);
            if (!open()) { next(); return; }
            e.waiting = () => { if (!open()) { e.waiting = null; next(); } };
            fire([request], 'blocked', false, false, { oldVersion, newVersion });
          };

          class IDBFactory {
            constructor(token) { if (token !== secret) throw illegal(); }
            open(name, version) {
              need(1, arguments, 'open', 'IDBFactory');
              name = String(name);
              if (version !== undefined) {
                version = Number(version);
                if (!Number.isFinite(version) || version < 1 || version > Number.MAX_SAFE_INTEGER) throw new TypeError(`Failed to execute 'open' on 'IDBFactory': Value is outside the 'unsigned long long' value range.`);
                version = Math.trunc(version);
              }
              if (!native.available()) throw error('SecurityError', "Failed to execute 'open' on 'IDBFactory': Access to the IndexedDB API is denied in this context.");
              const request = new IDBOpenDBRequest(secret);
              const e = entry(name);
              e.queue.push({ request, run: () => openDatabase(e, name, version, request) });
              runQueue(e);
              return request;
            }
            deleteDatabase(name) {
              need(1, arguments, 'deleteDatabase', 'IDBFactory');
              name = String(name);
              if (!native.available()) throw error('SecurityError', "Failed to execute 'deleteDatabase' on 'IDBFactory': Access to the IndexedDB API is denied in this context.");
              const request = new IDBOpenDBRequest(secret);
              const e = entry(name);
              e.queue.push({
                request,
                run: () => {
                  const handle = native.open(name);
                  const oldVersion = native.version(handle);
                  whenClosed(e, request, null, oldVersion, null, () => {
                    const s = S(request);
                    s.done = true;
                    s.result = undefined;
                    try { native.remove(name); } catch (err) {
                      s.error = err;
                      fire([request], 'error', true, true);
                      finishQueued(e);
                      return;
                    }
                    fire([request], 'success', false, false, { oldVersion, newVersion: null });
                    finishQueued(e);
                  });
                },
              });
              runQueue(e);
              return request;
            }
            databases() {
              if (!native.available()) return Promise.reject(error('SecurityError', "Failed to execute 'databases' on 'IDBFactory': Access to the IndexedDB API is denied in this context."));
              return new Promise((resolve) => task(() => resolve(native.databases().map(([name, version]) => ({ name, version })))));
            }
            cmp(first, second) {
              need(2, arguments, 'cmp', 'IDBFactory');
              return native.cmp(toKey(first, 'cmp', 'IDBFactory'), toKey(second, 'cmp', 'IDBFactory'));
            }
          }
          tag(IDBFactory, 'IDBFactory');

          function openDatabase(e, name, version, request) {
            const handle = native.open(name);
            const current = native.version(handle);
            if (version === undefined) version = current || 1;
            const s = S(request);
            if (version < current) {
              s.done = true;
              s.error = error('VersionError', `The requested version (${version}) is less than the existing version (${current}).`);
              fire([request], 'error', true, true);
              finishQueued(e);
              return;
            }
            const connection = new IDBDatabase(secret, name, handle, current);
            e.connections.add(connection);
            if (version === current) {
              s.done = true;
              s.result = connection;
              fire([request], 'success', false, false);
              finishQueued(e);
              return;
            }
            whenClosed(e, request, connection, current, version, () => {
              const c = S(connection);
              if (c.closePending) {
                e.connections.delete(connection);
                s.done = true;
                s.error = error('AbortError', 'The connection was closed.');
                fire([request], 'error', true, true);
                finishQueued(e);
                return;
              }
              const transaction = new IDBTransaction(secret, connection, null, 'versionchange');
              const t = S(transaction);
              t.upgrade = { request, oldVersion: current, oldStores: c.stores };
              try { start(t); } catch (err) {
                // The backend could not begin the upgrade (#1565): the open request fails with its error, and the transaction
                // leaves the schedule, so later ones start.
                finish(t);
                e.connections.delete(connection);
                s.done = true;
                s.error = err;
                fire([request], 'error', true, true);
                finishQueued(e);
                return;
              }
              native.setVersion(t.handle, version);
              c.version = version;
              s.transaction = transaction;
              s.done = true;
              s.result = connection;
              t.active = true;
              fire([request], 'upgradeneeded', false, false, { oldVersion: current, newVersion: version });
              deactivateLater(t);
            });
          }

          class IDBDatabase extends EventTarget {
            constructor(token, name, handle, version) {
              if (token !== secret) throw illegal();
              super();
              state.set(this, { name, handle, version, closePending: false, upgrade: null, stores: native.schema(handle, false) });
            }
            get name() { return S(this, IDBDatabase).name; }
            get version() { return S(this, IDBDatabase).version; }
            get objectStoreNames() { return stringList(S(this, IDBDatabase).stores.map((x) => x[0])); }
            transaction(storeNames, mode, options) {
              need(1, arguments, 'transaction', 'IDBDatabase');
              if (mode === undefined) mode = 'readonly';
              const c = S(this, IDBDatabase);
              if (c.upgrade && !S(c.upgrade).finished) throw error('InvalidStateError', "Failed to execute 'transaction' on 'IDBDatabase': A version change transaction is running.");
              if (c.closePending) throw error('InvalidStateError', "Failed to execute 'transaction' on 'IDBDatabase': The database connection is closing.");
              const names = [...new Set(typeof storeNames === 'string' ? [storeNames] : Array.from(storeNames, String))];
              for (const n of names) {
                if (!c.stores.some((x) => x[0] === n)) throw error('NotFoundError', `Failed to execute 'transaction' on 'IDBDatabase': One of the specified object stores was not found.`);
              }
              if (names.length === 0) throw error('InvalidAccessError', "Failed to execute 'transaction' on 'IDBDatabase': The storeNames parameter was empty.");
              if (mode !== 'readonly' && mode !== 'readwrite') throw new TypeError(`Failed to execute 'transaction' on 'IDBDatabase': The provided value '${mode}' is not a valid enum value of type IDBTransactionMode.`);
              const transaction = new IDBTransaction(secret, this, names.sort(), mode, options && options.durability);
              const t = S(transaction);
              t.active = true;
              deactivateLater(t);
              return transaction;
            }
            close() { closeConnection(this); }
            createObjectStore(name, options) {
              need(1, arguments, 'createObjectStore', 'IDBDatabase');
              const t = upgradeOf(this, 'createObjectStore');
              name = String(name);
              options = options || {};
              const keyPath = normalizePath(options.keyPath);
              const autoIncrement = !!options.autoIncrement;
              if (S(this).stores.some((x) => x[0] === name)) throw error('ConstraintError', `Failed to execute 'createObjectStore' on 'IDBDatabase': An object store with the specified name already exists.`);
              if (autoIncrement && (keyPath === '' || Array.isArray(keyPath))) throw error('InvalidAccessError', "Failed to execute 'createObjectStore' on 'IDBDatabase': The autoIncrement option was set but the keyPath option was empty or an array.");
              native.createStore(t.handle, name, keyPath, autoIncrement);
              refresh(t);
              return storeObject(t, name);
            }
            deleteObjectStore(name) {
              need(1, arguments, 'deleteObjectStore', 'IDBDatabase');
              const t = upgradeOf(this, 'deleteObjectStore');
              name = String(name);
              if (!S(this).stores.some((x) => x[0] === name)) throw error('NotFoundError', "Failed to execute 'deleteObjectStore' on 'IDBDatabase': The specified object store was not found.");
              native.deleteStore(t.handle, name);
              const store = t.storeObjects.get(name);
              if (store) { S(store).deleted = true; t.storeObjects.delete(name); }
              refresh(t);
            }
          }
          tag(IDBDatabase, 'IDBDatabase');
          handlers(IDBDatabase, ['abort', 'close', 'error', 'versionchange']);
          const upgradeOf = (db, what) => {
            const c = S(db, IDBDatabase);
            const t = c.upgrade && S(c.upgrade);
            if (!t || t.finished) throw error('InvalidStateError', `Failed to execute '${what}' on 'IDBDatabase': The database is not running a version change transaction.`);
            if (!t.active) throw error('TransactionInactiveError', `Failed to execute '${what}' on 'IDBDatabase': The transaction is not active.`);
            return t;
          };
          const refresh = (t) => { S(t.db).stores = native.schema(t.handle, true); };
          function closeConnection(db) {
            const c = S(db, IDBDatabase);
            if (c.closePending) return;
            c.closePending = true;
            const e = entry(c.name);
            const done = () => {
              if (e.transactions.some((t) => t.db === db && !t.finished)) { task(done); return; }
              e.connections.delete(db);
              if (e.waiting) e.waiting();
            };
            done();
          }

          // Transactions: scheduled per database (a transaction waits for every earlier unfinished one whose scope overlaps
          // when either writes), one request at a time, each in a task of its own; committed once a task placed no request.
          class IDBTransaction extends EventTarget {
            constructor(token, db, names, mode, durability) {
              if (token !== secret) throw illegal();
              super();
              const c = S(db);
              const t = {
                self: this, db, names, mode, durability: ['strict', 'relaxed'].includes(durability) ? durability : 'default',
                handle: null, active: false, finished: false, committing: false, requests: [], scheduled: false, error: null,
                storeObjects: new Map(), upgrade: null,
              };
              state.set(this, t);
              entry(c.name).transactions.push(t);
              if (mode === 'versionchange') c.upgrade = this;
            }
            get objectStoreNames() { const t = S(this, IDBTransaction); return stringList(t.names || S(t.db).stores.map((x) => x[0])); }
            get mode() { return S(this, IDBTransaction).mode; }
            get durability() { return S(this, IDBTransaction).durability; }
            get db() { return S(this, IDBTransaction).db; }
            get error() { return S(this, IDBTransaction).error; }
            objectStore(name) {
              need(1, arguments, 'objectStore', 'IDBTransaction');
              const t = S(this, IDBTransaction);
              name = String(name);
              if (t.finished) throw error('InvalidStateError', "Failed to execute 'objectStore' on 'IDBTransaction': The transaction has finished.");
              const names = t.names || S(t.db).stores.map((x) => x[0]);
              if (!names.includes(name) || !S(t.db).stores.some((x) => x[0] === name)) throw error('NotFoundError', "Failed to execute 'objectStore' on 'IDBTransaction': The specified object store was not found.");
              return storeObject(t, name);
            }
            commit() {
              const t = S(this, IDBTransaction);
              if (t.finished || t.committing) throw error('InvalidStateError', "Failed to execute 'commit' on 'IDBTransaction': The transaction has finished.");
              if (!t.active) throw error('InvalidStateError', "Failed to execute 'commit' on 'IDBTransaction': The transaction is not active.");
              t.committing = true;
              t.active = false;
              pump(t);
            }
            abort() {
              const t = S(this, IDBTransaction);
              if (t.finished || t.committing) throw error('InvalidStateError', "Failed to execute 'abort' on 'IDBTransaction': The transaction has finished.");
              abortTransaction(t, null);
            }
          }
          tag(IDBTransaction, 'IDBTransaction');
          handlers(IDBTransaction, ['abort', 'complete', 'error']);

          const overlaps = (a, b) => a.names === null || b.names === null || a.names.some((n) => b.names.includes(n));
          const canStart = (t) => {
            const list = entry(S(t.db).name).transactions;
            for (const other of list) {
              if (other === t) return true;
              if (!other.finished && overlaps(t, other) && (t.mode !== 'readonly' || other.mode !== 'readonly')) return false;
            }
            return true;
          };
          const start = (t) => { t.handle = native.begin(S(t.db).handle, t.mode === 'versionchange'); };
          // A transaction stays active until the task that made it active and its microtasks are over (so a promise
          // continuation of a success event may place the next request), then runs its next request or commits.
          const deactivateLater = (t) => task(() => { if (t.active) { t.active = false; pump(t); } });
          const pump = (t) => {
            if (t.scheduled || t.finished) return;
            t.scheduled = true;
            task(() => { t.scheduled = false; step(t); });
          };
          function step(t) {
            if (t.finished || t.active) return;
            if (t.handle === null) {
              if (!canStart(t)) return;
              // A backend that cannot begin it (one shared by several processes, whose turn did not come, #1565) aborts it with that error.
              try { start(t); } catch (err) { abortTransaction(t, err); return; }
            }
            if (t.requests.length > 0) {
              const item = t.requests.shift();
              const s = S(item.request);
              let failed = null;
              try { s.result = item.operation(); s.error = null; } catch (e) { failed = e; s.result = undefined; s.error = e; }
              s.done = true;
              t.active = true;
              const go = failed === null ? (fire([item.request], 'success', false, false), true) : !fire([item.request, t.self, t.db], 'error', true, true);
              if (!go) { t.active = false; abortTransaction(t, failed); return; }
              deactivateLater(t);
              return;
            }
            commitTransaction(t);
          }
          function finish(t) {
            t.finished = true;
            t.active = false;
            const e = entry(S(t.db).name);
            e.transactions.splice(e.transactions.indexOf(t), 1);
            for (const other of e.transactions) if (other.handle === null && !other.active) pump(other);
          }
          function commitTransaction(t) {
            try {
              native.commit(t.handle);
            } catch (e) {
              // Not kept (the backend undid it): the transaction aborts with that error.
              t.handle = null;
              abortTransaction(t, e);
              return;
            }
            finish(t);
            fire([t.self], 'complete', false, false);
            if (t.upgrade) {
              const request = t.upgrade.request;
              S(request).transaction = null;
              fire([request], 'success', false, false);
              finishQueued(entry(S(t.db).name));
            }
          }
          function abortTransaction(t, reason) {
            // A backend whose storage is gone (the network process, #1565) cannot abort; the transaction ends here anyway.
            if (t.handle !== null) { try { native.abort(t.handle); } catch (err) { } }
            t.error = reason;
            const pending = t.requests.splice(0);
            finish(t);
            if (t.upgrade) {
              const c = S(t.db);
              c.version = t.upgrade.oldVersion;
              c.stores = t.upgrade.oldStores;
              for (const store of t.storeObjects.values()) S(store).deleted = true;
            }
            task(() => {
              for (const item of pending) {
                const s = S(item.request);
                s.done = true;
                s.result = undefined;
                s.error = error('AbortError', 'The transaction was aborted.');
                fire([item.request, t.self, t.db], 'error', true, true);
              }
              fire([t.self, t.db], 'abort', true, false);
              if (t.upgrade) {
                const request = t.upgrade.request;
                const s = S(request);
                closeConnection(t.db);
                s.transaction = null;
                s.result = undefined;
                s.error = error('AbortError', 'The version change transaction was aborted.');
                fire([request], 'error', true, true);
                finishQueued(entry(S(t.db).name));
              }
            });
          }
          // Places a request: checks that the transaction is active, then queues the operation.
          const place = (t, source, what, iface, operation, request) => {
            if (t.finished || !t.active) throw error('TransactionInactiveError', `Failed to execute '${what}' on '${iface}': The transaction is not active.`);
            request = request || new IDBRequest(secret, source, t.self);
            t.requests.push({ request, operation });
            return request;
          };

          // Object stores and indexes.
          const schemaOf = (t, name) => S(t.db).stores.find((x) => x[0] === name);
          const storeObject = (t, name) => {
            if (!t.storeObjects.has(name)) t.storeObjects.set(name, new IDBObjectStore(secret, t, name));
            return t.storeObjects.get(name);
          };
          const indexInfo = (index) => ({ name: index[0], keyPath: index[1], unique: index[2], multiEntry: index[3] });
          const live = (s, what, iface) => {
            if (s.deleted) throw error('InvalidStateError', `Failed to execute '${what}' on '${iface}': The object store or index has been deleted.`);
            const t = s.t;
            if (t.finished || !t.active) throw error('TransactionInactiveError', `Failed to execute '${what}' on '${iface}': The transaction is not active.`);
            return t;
          };
          const writable = (t, what, iface) => {
            if (t.mode === 'readonly') throw error('ReadOnlyError', `Failed to execute '${what}' on '${iface}': The transaction is read-only.`);
          };
          const count = (n) => { if (n === undefined) return 0; n = Number(n); if (!Number.isFinite(n) || n < 0 || n > 4294967295) throw new TypeError('Value is outside the unsigned long range.'); return Math.trunc(n); };
          const direction = (d) => { const i = directions.indexOf(String(d)); if (i < 0) throw new TypeError(`The provided value '${d}' is not a valid enum value of type IDBCursorDirection.`); return i; };

          class IDBObjectStore {
            constructor(token, t, name) { if (token !== secret) throw illegal(); state.set(this, { t, name, deleted: false, indexObjects: new Map() }); }
            get name() { return S(this, IDBObjectStore).name; }
            set name(value) {
              const s = S(this, IDBObjectStore);
              value = String(value);
              const t = s.t;
              if (t.mode !== 'versionchange') throw error('InvalidStateError', "Failed to set the 'name' property on 'IDBObjectStore': The object store is not in a version change transaction.");
              live(s, 'name', 'IDBObjectStore');
              if (value === s.name) return;
              if (S(t.db).stores.some((x) => x[0] === value)) throw error('ConstraintError', "Failed to set the 'name' property on 'IDBObjectStore': An object store with the specified name already exists.");
              native.renameStore(t.handle, s.name, value);
              t.storeObjects.delete(s.name);
              t.storeObjects.set(value, this);
              s.name = value;
              refresh(t);
            }
            get keyPath() { const s = S(this, IDBObjectStore); const k = schemaOf(s.t, s.name)?.[1]; return Array.isArray(k) ? [...k] : k ?? null; }
            get indexNames() { const s = S(this, IDBObjectStore); return stringList((schemaOf(s.t, s.name)?.[3] || []).map((x) => x[0])); }
            get transaction() { return S(this, IDBObjectStore).t.self; }
            get autoIncrement() { const s = S(this, IDBObjectStore); return !!schemaOf(s.t, s.name)?.[2]; }
            put(value, key) { need(1, arguments, 'put', 'IDBObjectStore'); return storeValue(this, value, key, arguments.length > 1, false, 'put'); }
            add(value, key) { need(1, arguments, 'add', 'IDBObjectStore'); return storeValue(this, value, key, arguments.length > 1, true, 'add'); }
            delete(query) {
              need(1, arguments, 'delete', 'IDBObjectStore');
              const s = S(this, IDBObjectStore);
              const t = live(s, 'delete', 'IDBObjectStore');
              writable(t, 'delete', 'IDBObjectStore');
              const range = toRange(query, 'delete', 'IDBObjectStore', true);
              return place(t, this, 'delete', 'IDBObjectStore', () => { native.deleteRange(t.handle, s.name, range); return undefined; });
            }
            clear() {
              const s = S(this, IDBObjectStore);
              const t = live(s, 'clear', 'IDBObjectStore');
              writable(t, 'clear', 'IDBObjectStore');
              return place(t, this, 'clear', 'IDBObjectStore', () => { native.clear(t.handle, s.name); return undefined; });
            }
            get(query) { need(1, arguments, 'get', 'IDBObjectStore'); return read(this, null, query, 'get', 'value', true); }
            getKey(query) { need(1, arguments, 'getKey', 'IDBObjectStore'); return read(this, null, query, 'getKey', 'key', true); }
            getAll(query, n) { return readAll(this, null, query, n, 'getAll', true); }
            getAllKeys(query, n) { return readAll(this, null, query, n, 'getAllKeys', false); }
            count(query) { return countOf(this, null, query, 'IDBObjectStore'); }
            openCursor(query, dir = 'next') { return openCursor(this, null, query, dir, true, 'openCursor', 'IDBObjectStore'); }
            openKeyCursor(query, dir = 'next') { return openCursor(this, null, query, dir, false, 'openKeyCursor', 'IDBObjectStore'); }
            index(name) {
              need(1, arguments, 'index', 'IDBObjectStore');
              const s = S(this, IDBObjectStore);
              name = String(name);
              if (s.deleted) throw error('InvalidStateError', "Failed to execute 'index' on 'IDBObjectStore': The object store has been deleted.");
              if (s.t.finished) throw error('InvalidStateError', "Failed to execute 'index' on 'IDBObjectStore': The transaction has finished.");
              if (!(schemaOf(s.t, s.name)?.[3] || []).some((x) => x[0] === name)) throw error('NotFoundError', "Failed to execute 'index' on 'IDBObjectStore': The specified index was not found.");
              if (!s.indexObjects.has(name)) s.indexObjects.set(name, new IDBIndex(secret, this, name));
              return s.indexObjects.get(name);
            }
            createIndex(name, keyPath, options) {
              need(2, arguments, 'createIndex', 'IDBObjectStore');
              const s = S(this, IDBObjectStore);
              const t = s.t;
              name = String(name);
              if (t.mode !== 'versionchange') throw error('InvalidStateError', "Failed to execute 'createIndex' on 'IDBObjectStore': The database is not running a version change transaction.");
              live(s, 'createIndex', 'IDBObjectStore');
              if ((schemaOf(t, s.name)[3] || []).some((x) => x[0] === name)) throw error('ConstraintError', "Failed to execute 'createIndex' on 'IDBObjectStore': An index with the specified name already exists.");
              keyPath = normalizePath(keyPath);
              if (keyPath === null) throw error('SyntaxError', "Failed to execute 'createIndex' on 'IDBObjectStore': The keyPath argument contains an invalid key path.");
              options = options || {};
              const unique = !!options.unique;
              const multiEntry = !!options.multiEntry;
              if (multiEntry && Array.isArray(keyPath)) throw error('InvalidAccessError', "Failed to execute 'createIndex' on 'IDBObjectStore': The keyPath argument was an array and the multiEntry option is true.");
              const info = { name, keyPath, unique, multiEntry };
              const entries = native.getAll(t.handle, s.name, null, null, 0, 0, true).map(([key, , value]) => [key, indexKeys(value, info)]);
              const created = native.createIndex(t.handle, s.name, name, keyPath, unique, multiEntry, entries);
              refresh(t);
              const index = new IDBIndex(secret, this, name);
              if (!created) {
                // The index is there for the script until the transaction aborts with a ConstraintError (IndexedDB 3.0 "createIndex").
                const ix = S(index);
                ix.info = info;
                ix.failed = true;
                task(() => { if (!t.finished) abortTransaction(t, error('ConstraintError', 'Unable to add the index: a unique key is used more than once.')); });
              }
              s.indexObjects.set(name, index);
              return index;
            }
            deleteIndex(name) {
              need(1, arguments, 'deleteIndex', 'IDBObjectStore');
              const s = S(this, IDBObjectStore);
              const t = s.t;
              name = String(name);
              if (t.mode !== 'versionchange') throw error('InvalidStateError', "Failed to execute 'deleteIndex' on 'IDBObjectStore': The database is not running a version change transaction.");
              live(s, 'deleteIndex', 'IDBObjectStore');
              if (!(schemaOf(t, s.name)[3] || []).some((x) => x[0] === name)) throw error('NotFoundError', "Failed to execute 'deleteIndex' on 'IDBObjectStore': The specified index was not found.");
              native.deleteIndex(t.handle, s.name, name);
              const index = s.indexObjects.get(name);
              if (index) { S(index).deleted = true; s.indexObjects.delete(name); }
              refresh(t);
            }
          }
          tag(IDBObjectStore, 'IDBObjectStore');

          function storeValue(store, value, key, hasKey, noOverwrite, what, request, source) {
            const s = S(store, IDBObjectStore);
            const t = live(s, what, 'IDBObjectStore');
            writable(t, what, 'IDBObjectStore');
            const [, keyPath, autoIncrement, indexes] = schemaOf(t, s.name);
            if (keyPath !== null && hasKey && key !== undefined) throw error('DataError', `Failed to execute '${what}' on 'IDBObjectStore': The object store uses in-line keys and the key parameter was provided.`);
            if (keyPath === null && !autoIncrement && (!hasKey || key === undefined)) throw error('DataError', `Failed to execute '${what}' on 'IDBObjectStore': The object store uses out-of-line keys and has no key generator and the key parameter was not provided.`);
            if (keyPath === null && hasKey && key !== undefined) key = toKey(key, what, 'IDBObjectStore');
            else key = undefined;
            const clone = native.clone(value);
            if (keyPath !== null) {
              const k = extractKey(clone, keyPath);
              if (k === undefined) throw error('DataError', `Failed to execute '${what}' on 'IDBObjectStore': Evaluating the object store's key path yielded a value that is not a valid key.`);
              if (k === failure) {
                if (!autoIncrement) throw error('DataError', `Failed to execute '${what}' on 'IDBObjectStore': Evaluating the object store's key path did not yield a value.`);
                if (!canInject(clone, keyPath)) throw error('DataError', `Failed to execute '${what}' on 'IDBObjectStore': The key could not be injected into the value.`);
              } else {
                key = k;
              }
            }
            return place(t, source || store, what, 'IDBObjectStore', () => {
              let k = key;
              if (k === undefined) {
                const generated = native.generateKey(t.handle, s.name);
                if (generated === null) throw error('ConstraintError', 'The key generator has reached its maximum.');
                k = generated;
                if (keyPath !== null) inject(clone, keyPath, k);
              }
              const keys = {};
              for (const index of indexes) keys[index[0]] = indexKeys(clone, indexInfo(index));
              const result = native.put(t.handle, s.name, k, clone, keys, noOverwrite);
              if (result === 1) throw error('ConstraintError', 'A record with the given key already exists.');
              if (result === 2) throw error('ConstraintError', 'A unique index already has a record with the given key.');
              return k;
            }, request);
          }
          const sourceOf = (o) => (o instanceof IDBIndex ? S(o).store : o);
          function read(o, index, query, what, kind, nullDisallowed) {
            const iface = index === null ? 'IDBObjectStore' : 'IDBIndex';
            const s = S(o);
            const t = live(index === null ? s : S(s.store), what, iface);
            if (index !== null && s.deleted) throw error('InvalidStateError', `Failed to execute '${what}' on 'IDBIndex': The index has been deleted.`);
            const range = toRange(query, what, iface, nullDisallowed);
            const storeName = S(sourceOf(o)).name;
            return place(t, o, what, iface, () => {
              const records = native.getAll(t.handle, storeName, index, range, 0, 1, kind === 'value');
              if (records.length === 0) return undefined;
              return kind === 'value' ? records[0][2] : records[0][1];
            });
          }
          function readAll(o, index, query, n, what, values) {
            const iface = index === null ? 'IDBObjectStore' : 'IDBIndex';
            const s = S(o);
            const t = live(index === null ? s : S(s.store), what, iface);
            const range = toRange(query, what, iface, false);
            n = count(n);
            const storeName = S(sourceOf(o)).name;
            return place(t, o, what, iface, () => native.getAll(t.handle, storeName, index, range, 0, n, values).map((r) => (values ? r[2] : r[1])));
          }
          function countOf(o, index, query, iface) {
            const s = S(o);
            const t = live(index === null ? s : S(s.store), 'count', iface);
            const range = toRange(query, 'count', iface, false);
            const storeName = S(sourceOf(o)).name;
            return place(t, o, 'count', iface, () => native.count(t.handle, storeName, index, range));
          }

          class IDBIndex {
            constructor(token, store, name) { if (token !== secret) throw illegal(); state.set(this, { store, name, deleted: false, info: null, failed: false }); }
            get name() { return S(this, IDBIndex).name; }
            set name(value) {
              const s = S(this, IDBIndex);
              const st = S(s.store);
              const t = st.t;
              value = String(value);
              if (t.mode !== 'versionchange') throw error('InvalidStateError', "Failed to set the 'name' property on 'IDBIndex': The index is not in a version change transaction.");
              live(st, 'name', 'IDBIndex');
              if (value === s.name) return;
              if ((schemaOf(t, st.name)[3] || []).some((x) => x[0] === value)) throw error('ConstraintError', "Failed to set the 'name' property on 'IDBIndex': An index with the specified name already exists.");
              native.renameIndex(t.handle, st.name, s.name, value);
              st.indexObjects.delete(s.name);
              st.indexObjects.set(value, this);
              s.name = value;
              refresh(t);
            }
            get objectStore() { return S(this, IDBIndex).store; }
            get keyPath() { const k = info(this).keyPath; return Array.isArray(k) ? [...k] : k; }
            get multiEntry() { return info(this).multiEntry; }
            get unique() { return info(this).unique; }
            get(query) { need(1, arguments, 'get', 'IDBIndex'); return read(this, S(this).name, query, 'get', 'value', true); }
            getKey(query) { need(1, arguments, 'getKey', 'IDBIndex'); return read(this, S(this).name, query, 'getKey', 'key', true); }
            getAll(query, n) { return readAll(this, S(this, IDBIndex).name, query, n, 'getAll', true); }
            getAllKeys(query, n) { return readAll(this, S(this, IDBIndex).name, query, n, 'getAllKeys', false); }
            count(query) { return countOf(this, S(this, IDBIndex).name, query, 'IDBIndex'); }
            openCursor(query, dir = 'next') { return openCursor(this, S(this, IDBIndex).name, query, dir, true, 'openCursor', 'IDBIndex'); }
            openKeyCursor(query, dir = 'next') { return openCursor(this, S(this, IDBIndex).name, query, dir, false, 'openKeyCursor', 'IDBIndex'); }
          }
          tag(IDBIndex, 'IDBIndex');
          const info = (index) => {
            const s = S(index, IDBIndex);
            if (s.info) return s.info;
            const st = S(s.store);
            const found = (schemaOf(st.t, st.name)?.[3] || []).find((x) => x[0] === s.name);
            return found ? indexInfo(found) : { name: s.name, keyPath: null, unique: false, multiEntry: false };
          };

          // Cursors.
          function openCursor(o, index, query, dir, values, what, iface) {
            const s = S(o);
            const t = live(index === null ? s : S(s.store), what, iface);
            const range = toRange(query, what, iface, false);
            const d = direction(dir);
            const C = values ? IDBCursorWithValue : IDBCursor;
            const cursor = new C(secret, { t, source: o, index, storeName: S(sourceOf(o)).name, range, direction: d, values,
              key: undefined, primaryKey: undefined, value: undefined, gotValue: false, request: null, target: undefined, targetPrimaryKey: undefined, skip: 0 });
            const request = place(t, o, what, iface, () => iterate(cursor));
            S(cursor).request = request;
            return request;
          }
          function iterate(cursor) {
            const c = S(cursor);
            let record = null;
            for (let i = 0; i <= c.skip; i++) {
              record = native.next(c.t.handle, c.storeName, c.index, c.range, c.direction, c.key, c.index === null ? undefined : c.primaryKey,
                i === 0 ? c.target : undefined, i === 0 ? c.targetPrimaryKey : undefined, c.values);
              if (record === null) break;
              [c.key, c.primaryKey, c.value] = record;
            }
            c.skip = 0;
            c.target = undefined;
            c.targetPrimaryKey = undefined;
            if (record === null) { c.key = undefined; c.primaryKey = undefined; c.value = undefined; c.gotValue = false; return null; }
            c.gotValue = true;
            return cursor;
          }
          const cursorLive = (c, what) => {
            const owner = c.index === null ? S(c.source) : S(S(c.source).store);
            if (owner.deleted || (c.index !== null && S(c.source).deleted)) throw error('InvalidStateError', `Failed to execute '${what}' on 'IDBCursor': The cursor's source has been deleted.`);
            if (c.t.finished || !c.t.active) throw error('TransactionInactiveError', `Failed to execute '${what}' on 'IDBCursor': The transaction is not active.`);
          };
          const again = (cursor, what) => {
            const c = S(cursor);
            c.gotValue = false;
            const s = S(c.request);
            s.done = false;
            s.result = undefined;
            place(c.t, c.source, what, 'IDBCursor', () => iterate(cursor), c.request);
          };
          class IDBCursor {
            constructor(token, c) { if (token !== secret) throw illegal(); state.set(this, c); }
            get source() { return S(this, IDBCursor).source; }
            get direction() { return directions[S(this, IDBCursor).direction]; }
            get key() { return S(this, IDBCursor).key; }
            get primaryKey() { return S(this, IDBCursor).primaryKey; }
            get request() { return S(this, IDBCursor).request; }
            advance(n) {
              need(1, arguments, 'advance', 'IDBCursor');
              const c = S(this, IDBCursor);
              n = Number(n);
              if (!Number.isFinite(n) || n < 1 || n > 4294967295) throw new TypeError("Failed to execute 'advance' on 'IDBCursor': A count argument with value 0 (zero) was supplied, must be greater than 0.");
              cursorLive(c, 'advance');
              if (!c.gotValue) throw error('InvalidStateError', "Failed to execute 'advance' on 'IDBCursor': The cursor is being iterated or has iterated past its end.");
              c.skip = Math.trunc(n) - 1;
              again(this, 'advance');
            }
            continue(key) {
              const c = S(this, IDBCursor);
              cursorLive(c, 'continue');
              if (!c.gotValue) throw error('InvalidStateError', "Failed to execute 'continue' on 'IDBCursor': The cursor is being iterated or has iterated past its end.");
              if (key !== undefined) {
                key = toKey(key, 'continue', 'IDBCursor');
                const cmp = native.cmp(key, c.key);
                if (c.direction < 2 ? cmp <= 0 : cmp >= 0) throw error('DataError', "Failed to execute 'continue' on 'IDBCursor': The parameter is less than or equal to this cursor's position.");
                c.target = key;
              }
              again(this, 'continue');
            }
            continuePrimaryKey(key, primaryKey) {
              need(2, arguments, 'continuePrimaryKey', 'IDBCursor');
              const c = S(this, IDBCursor);
              cursorLive(c, 'continuePrimaryKey');
              if (c.index === null) throw error('InvalidAccessError', "Failed to execute 'continuePrimaryKey' on 'IDBCursor': The cursor's source is not an index.");
              if (c.direction % 2 === 1) throw error('InvalidAccessError', "Failed to execute 'continuePrimaryKey' on 'IDBCursor': The cursor's direction is unique.");
              if (!c.gotValue) throw error('InvalidStateError', "Failed to execute 'continuePrimaryKey' on 'IDBCursor': The cursor is being iterated or has iterated past its end.");
              key = toKey(key, 'continuePrimaryKey', 'IDBCursor');
              primaryKey = toKey(primaryKey, 'continuePrimaryKey', 'IDBCursor');
              const cmp = native.cmp(key, c.key);
              const forward = c.direction < 2;
              if (forward ? cmp < 0 || (cmp === 0 && native.cmp(primaryKey, c.primaryKey) <= 0) : cmp > 0 || (cmp === 0 && native.cmp(primaryKey, c.primaryKey) >= 0)) {
                throw error('DataError', "Failed to execute 'continuePrimaryKey' on 'IDBCursor': The key is behind the cursor's position.");
              }
              c.target = key;
              c.targetPrimaryKey = primaryKey;
              again(this, 'continuePrimaryKey');
            }
            update(value) {
              need(1, arguments, 'update', 'IDBCursor');
              const c = S(this, IDBCursor);
              cursorLive(c, 'update');
              writable(c.t, 'update', 'IDBCursor');
              if (!c.gotValue || !c.values) throw error('InvalidStateError', "Failed to execute 'update' on 'IDBCursor': The cursor is being iterated or is a key cursor.");
              const store = sourceOf(c.source);
              const keyPath = schemaOf(c.t, S(store).name)[1];
              if (keyPath !== null) {
                const k = extractKey(native.clone(value), keyPath);
                if (k === failure || k === undefined || native.cmp(k, c.primaryKey) !== 0) throw error('DataError', "Failed to execute 'update' on 'IDBCursor': The effective object store of this cursor uses in-line keys and evaluating the key path of the value parameter results in a different value than the cursor's effective key.");
                return storeValue(store, value, undefined, false, false, 'put', undefined, this);
              }
              return storeValue(store, value, c.primaryKey, true, false, 'put', undefined, this);
            }
            delete() {
              const c = S(this, IDBCursor);
              cursorLive(c, 'delete');
              writable(c.t, 'delete', 'IDBCursor');
              if (!c.gotValue || !c.values) throw error('InvalidStateError', "Failed to execute 'delete' on 'IDBCursor': The cursor is being iterated or is a key cursor.");
              const key = c.primaryKey;
              const name = S(sourceOf(c.source)).name;
              return place(c.t, this, 'delete', 'IDBCursor', () => { native.deleteRange(c.t.handle, name, [key, key, false, false]); return undefined; });
            }
          }
          tag(IDBCursor, 'IDBCursor');
          class IDBCursorWithValue extends IDBCursor {
            constructor(token, c) { if (token !== secret) throw illegal(); super(secret, c); }
            get value() { return S(this, IDBCursorWithValue).value; }
          }
          tag(IDBCursorWithValue, 'IDBCursorWithValue');

          const factory = new IDBFactory(secret);
          Object.defineProperty(g, 'indexedDB', { get() { return factory; }, enumerable: true, configurable: true });
          for (const C of [IDBFactory, IDBDatabase, IDBObjectStore, IDBIndex, IDBTransaction, IDBRequest, IDBOpenDBRequest, IDBVersionChangeEvent,
            IDBCursor, IDBCursorWithValue, IDBKeyRange, DOMStringList]) {
            Object.defineProperty(g, C.name, { value: C, writable: true, enumerable: false, configurable: true });
          }
        })
        """;
}
