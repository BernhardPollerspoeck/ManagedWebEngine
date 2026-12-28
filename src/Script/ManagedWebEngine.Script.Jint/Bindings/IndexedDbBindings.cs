using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.WebApi;

using ManagedWebEngine.Script.Bindings;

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
    public const string SourceUrl = IndexedDbScript.SourceUrl;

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

    private const string Source = IndexedDbScript.Source;
}
