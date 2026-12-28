using System.Globalization;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// IndexedDB of a realm with a document (#1493): the same JavaScript Jint runs (<see cref="IndexedDbScript"/>, contracts.md
/// 9.102) on the host's databases (<see cref="IScriptHost.GetIndexedDb"/>). Keys become <see cref="IndexedDbKey"/>s here;
/// values are stored as the realm's structured clone in the bytes of <see cref="StructuredDataCodec"/>, the codec Jint uses,
/// so either engine reads what the other stored. Engine thread only.
/// </summary>
internal sealed class IndexedDbBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _bindings;
    private readonly Dictionary<int, IIndexedDbDatabase> _databases = [];
    private readonly Dictionary<IIndexedDbDatabase, int> _handles = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, IIndexedDbTransaction> _transactions = [];
    private IIndexedDbOrigin? _origin;
    private int _lastHandle;

    public IndexedDbBindings(Realm realm, DomBindings bindings)
    {
        _realm = realm;
        _bindings = bindings;

        var native = new JsObject(realm.ObjectPrototype);
        Set(native, "available", _ => Origin() is not null);
        Set(native, "databases", _ => Runtime.CreateArray([.. (Origin()?.Databases ?? []).Select(d => Runtime.CreateArray([d.Name, (double)d.Version]))]));
        Set(native, "open", a =>
        {
            // One handle per database object, so opening again and again does not pile up handles.
            var database = Origin()!.Open(Text(a, 0));
            if (!_handles.TryGetValue(database, out var handle))
            {
                _handles[database] = handle = ++_lastHandle;
                _databases[handle] = database;
            }

            return (double)handle;
        });
        Set(native, "version", a => (double)_databases[Handle(a, 0)].Version);
        Set(native, "remove", a =>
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

            return (double)version;
        });
        Set(native, "schema", a => Schema(Operations.ToBoolean(Arg(a, 1)) ? Tx(a).Stores : _databases[Handle(a, 0)].Stores));
        Set(native, "begin", a =>
        {
            _transactions[++_lastHandle] = _databases[Handle(a, 0)].Begin(Operations.ToBoolean(Arg(a, 1)));
            return (double)_lastHandle;
        });
        Set(native, "setVersion", a => Void(() => Tx(a).SetVersion((long)Operations.ToNumber(Arg(a, 1)))));
        Set(native, "createStore", a => Void(() => Tx(a).CreateStore(Text(a, 1), KeyPath(Arg(a, 2)), Operations.ToBoolean(Arg(a, 3)))));
        Set(native, "deleteStore", a => Void(() => Tx(a).DeleteStore(Text(a, 1))));
        Set(native, "renameStore", a => Void(() => Tx(a).RenameStore(Text(a, 1), Text(a, 2))));
        Set(native, "createIndex", a =>
        {
            var entries = Items(Arg(a, 6)).Select(e =>
            {
                var entry = Items(e).ToArray();
                return new KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>(Key(entry[0]), Keys(entry[1]));
            }).ToArray();
            var index = new IndexedDbIndexSchema(Text(a, 2), KeyPath(Arg(a, 3))!, Operations.ToBoolean(Arg(a, 4)), Operations.ToBoolean(Arg(a, 5)));
            return Tx(a).CreateIndex(Text(a, 1), index, entries);
        });
        Set(native, "deleteIndex", a => Void(() => Tx(a).DeleteIndex(Text(a, 1), Text(a, 2))));
        Set(native, "renameIndex", a => Void(() => Tx(a).RenameIndex(Text(a, 1), Text(a, 2), Text(a, 3))));
        Set(native, "generateKey", a => Tx(a).GenerateKey(Text(a, 1)) is { } key ? key.Number : null!);
        Set(native, "put", a =>
        {
            var indexKeys = new Dictionary<string, IReadOnlyList<IndexedDbKey>>(StringComparer.Ordinal);
            if (Arg(a, 4) is JsObject keys)
            {
                foreach (var property in keys.OwnKeys().ToList())
                {
                    indexKeys[property] = Keys(Operations.Get(keys, property));
                }
            }

            var value = StructuredDataCodec.Encode(realm.SerializeValue(Arg(a, 3)));
            return (double)(int)Tx(a).Put(Text(a, 1), Key(Arg(a, 2)), value, indexKeys, Operations.ToBoolean(Arg(a, 5)));
        });
        Set(native, "deleteRange", a => (double)Tx(a).Delete(Text(a, 1), Range(Arg(a, 2)) ?? new IndexedDbKeyRange(null, null, false, false)));
        Set(native, "clear", a => Void(() => Tx(a).Clear(Text(a, 1))));
        Set(native, "getAll", a => Runtime.CreateArray(
        [
            .. Tx(a).GetAll(Text(a, 1), OptionalText(Arg(a, 2)), Range(Arg(a, 3)), (IndexedDbDirection)(int)Operations.ToNumber(Arg(a, 4)),
                (int)Operations.ToNumber(Arg(a, 5))).Select(r => Record(r, Operations.ToBoolean(Arg(a, 6)))),
        ]));
        Set(native, "count", a => (double)Tx(a).Count(Text(a, 1), OptionalText(Arg(a, 2)), Range(Arg(a, 3))));
        Set(native, "next", a =>
            Tx(a).Next(Text(a, 1), OptionalText(Arg(a, 2)), Range(Arg(a, 3)), (IndexedDbDirection)(int)Operations.ToNumber(Arg(a, 4)),
                OptionalKey(Arg(a, 5)), OptionalKey(Arg(a, 6)), OptionalKey(Arg(a, 7)), OptionalKey(Arg(a, 8))) is { } record
                ? Record(record, Operations.ToBoolean(Arg(a, 9)))
                : null!);
        Set(native, "commit", a => Void(() =>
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
        }));
        Set(native, "abort", a => Void(() =>
        {
            try
            {
                Tx(a).Abort();
            }
            finally
            {
                // An abort that fails (its storage is gone, #1565) ends the transaction too, as in Jint.
                _transactions.Remove(Handle(a, 0));
            }
        }));
        Set(native, "key", a => ToKey(Arg(a, 0), []) is { } key ? FromKey(key) : Undefined.Value);
        Set(native, "cmp", a => (double)IndexedDbKey.Compare(Key(Arg(a, 0)), Key(Arg(a, 1))));
        // StructuredSerializeForStorage: through the stored form, so what cannot be stored throws here.
        Set(native, "clone", a => realm.DeserializeValue(StructuredDataCodec.Decode(StructuredDataCodec.Encode(realm.SerializeValue(Arg(a, 0))))));
        realm.RunBindingScript(IndexedDbScript.Source, IndexedDbScript.SourceUrl, [native]);
    }

    private IIndexedDbOrigin? Origin() => _origin ??= _realm.Host.GetIndexedDb();

    /// <summary>A native operation; the backend's failures become the DOMExceptions IndexedDB names, as in Jint.</summary>
    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => _bindings.Guard(() =>
        {
            try
            {
                return body(args);
            }
            catch (InvalidOperationException exception)
            {
                throw new DomException("InvalidStateError", exception.Message);
            }
            catch (KeyNotFoundException exception)
            {
                throw new DomException("NotFoundError", exception.Message);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The backend could not read or write its storage (a full disk, a file another program holds).
                throw new DomException("UnknownError", exception.Message);
            }
        })), PropertyFlags.All));

    private static object Void(Action body)
    {
        body();
        return Undefined.Value;
    }

    private static object Arg(object[] args, int index) => WebIdl.Arg(args, index);

    /// <summary>
    /// Aborts the transactions the realm leaves open when it ends, as Jint does (#1565): a backend shared by several processes
    /// holds a turn for them, which would otherwise stay taken.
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

    private IIndexedDbTransaction Tx(object[] args) =>
        _transactions.TryGetValue(Handle(args, 0), out var transaction) ? transaction : throw new InvalidOperationException("The transaction has finished.");

    private static int Handle(object[] args, int index) => (int)Operations.ToNumber(Arg(args, index));

    private static string Text(object[] args, int index) => Operations.ToString(Arg(args, index));

    private static string? OptionalText(object value) => value is null or Undefined ? null : Operations.ToString(value);

    /// <summary>The elements of an array (length and indexes); nothing for anything else.</summary>
    private static IEnumerable<object> Items(object list)
    {
        if (list is not JsArray array)
        {
            yield break;
        }

        var length = (long)Operations.ToNumber(Operations.Get(array, "length"));
        for (var i = 0L; i < length; i++)
        {
            yield return Operations.Get(array, i.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static IndexedDbKeyPath? KeyPath(object value) => value switch
    {
        JsArray => new IndexedDbKeyPath([.. Items(value).Select(Operations.ToString)], true),
        null or Undefined => null,
        _ => IndexedDbKeyPath.Of(Operations.ToString(value)),
    };

    private static object KeyPathValue(IndexedDbKeyPath? keyPath) => keyPath is null
        ? null!
        : keyPath.IsArray ? Runtime.CreateArray([.. keyPath.Paths]) : keyPath.Paths[0];

    private static object Schema(IReadOnlyList<IndexedDbStoreSchema> stores) => Runtime.CreateArray(
    [
        .. stores.Select(s => Runtime.CreateArray(
        [
            s.Name, KeyPathValue(s.KeyPath), s.AutoIncrement,
            Runtime.CreateArray([.. s.Indexes.Select(i => Runtime.CreateArray([i.Name, KeyPathValue(i.KeyPath), i.Unique, i.MultiEntry]))]),
        ])),
    ]);

    private object Record(IndexedDbRecord record, bool withValue) => Runtime.CreateArray(
    [
        FromKey(record.Key), FromKey(record.PrimaryKey),
        withValue ? _realm.DeserializeValue(StructuredDataCodec.Decode(record.Value)) : Undefined.Value,
    ]);

    private IndexedDbKeyRange? Range(object value)
    {
        if (value is not JsArray)
        {
            return null;
        }

        var range = Items(value).ToArray();
        return new IndexedDbKeyRange(OptionalKey(range[0]), OptionalKey(range[1]), Operations.ToBoolean(range[2]), Operations.ToBoolean(range[3]));
    }

    private IndexedDbKey Key(object value) => ToKey(value, []) ?? throw new DomException("DataError", "The parameter is not a valid key.");

    private IndexedDbKey? OptionalKey(object value) => value is null or Undefined ? null : Key(value);

    private IndexedDbKey[] Keys(object value) => [.. Items(value).Select(Key)];

    /// <summary>IndexedDB 3.0 "convert a value to a key": null for an invalid key.</summary>
    private IndexedDbKey? ToKey(object value, HashSet<JsObject> seen)
    {
        switch (value)
        {
            case double number:
                return double.IsNaN(number) ? null : IndexedDbKey.FromNumber(number);
            case string or JsRope:
                return IndexedDbKey.FromString(Operations.ToString(value));
            case JsDate date:
                return double.IsNaN(date.Time) ? null : IndexedDbKey.FromDate(date.Time);
            case JsArrayBuffer buffer:
                return buffer.Detached ? null : IndexedDbKey.FromBinary(buffer.Data.AsSpan(0, buffer.ByteLength).ToArray());
            case JsArray array:
            {
                if (!seen.Add(array))
                {
                    return null;
                }

                var length = (long)Operations.ToNumber(Operations.Get(array, "length"));
                var keys = new List<IndexedDbKey>();
                for (var i = 0L; i < length; i++)
                {
                    var index = i.ToString(CultureInfo.InvariantCulture);
                    if (array.GetOwn(index) is null || ToKey(Operations.Get(array, index), seen) is not { } key)
                    {
                        return null;
                    }

                    keys.Add(key);
                }

                return IndexedDbKey.FromArray(keys);
            }

            case JsTypedArray view:
                return view.IsOutOfBounds ? null : IndexedDbKey.FromBinary(view.Buffer.Data.AsSpan(view.ByteOffset, view.ByteLength).ToArray());
            case JsDataView view:
                return view.IsOutOfBounds ? null : IndexedDbKey.FromBinary(view.Buffer.Data.AsSpan(view.ByteOffset, view.ViewByteLength).ToArray());
            default:
                return null;
        }
    }

    /// <summary>IndexedDB 3.0 "convert a key to a value".</summary>
    private object FromKey(IndexedDbKey key)
    {
        switch (key.Type)
        {
            case IndexedDbKeyType.Number:
                return key.Number;
            case IndexedDbKeyType.Date:
                return new JsDate(_realm.DatePrototype, key.Number);
            case IndexedDbKeyType.String:
                return key.Text!;
            case IndexedDbKeyType.Binary:
                var buffer = new JsArrayBuffer(_realm.ArrayBufferPrototype, key.Binary!.Length, null);
                key.Binary.CopyTo(buffer.Data, 0);
                return buffer;
            default:
                return Runtime.CreateArray([.. key.Array!.Select(FromKey)]);
        }
    }
}
