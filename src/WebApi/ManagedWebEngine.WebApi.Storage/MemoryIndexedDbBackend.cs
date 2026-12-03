namespace ManagedWebEngine.WebApi.Storage;

/// <summary>The IndexedDB databases of an engine in memory: gone when the backend is.</summary>
public sealed class MemoryIndexedDbBackend : IIndexedDbBackend
{
    private readonly Dictionary<string, IndexedDbOrigin> _origins = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public IIndexedDbOrigin Open(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_origins)
        {
            if (!_origins.TryGetValue(origin, out var databases))
            {
                _origins[origin] = databases = new IndexedDbOrigin(origin, null);
            }

            return databases;
        }
    }
}

/// <summary>
/// The databases of one origin in memory. <c>persistence</c> (the file backend) loads a database's committed changes when
/// it is first opened, keeps the changes of every committed transaction and forgets a deleted database.
/// </summary>
internal sealed class IndexedDbOrigin(string origin, IIndexedDbPersistence? persistence) : IIndexedDbOrigin
{
    private readonly Dictionary<string, MemoryIndexedDb> _databases = new(StringComparer.Ordinal);

    public string Origin { get; } = origin;

    public IReadOnlyList<IndexedDbDatabaseInfo> Databases
    {
        get
        {
            lock (_databases)
            {
                foreach (var name in persistence?.Names() ?? [])
                {
                    Load(name);
                }

                return [.. _databases.Values.Where(d => d.Version > 0).OrderBy(d => d.Name, StringComparer.Ordinal)
                    .Select(d => new IndexedDbDatabaseInfo(d.Name, d.Version))];
            }
        }
    }

    public IIndexedDbDatabase Open(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_databases)
        {
            return Load(name);
        }
    }

    public bool Delete(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (_databases)
        {
            var existed = Load(name).Version > 0;
            _databases.Remove(name);
            persistence?.Delete(name);
            return existed;
        }
    }

    private MemoryIndexedDb Load(string name)
    {
        if (!_databases.TryGetValue(name, out var database))
        {
            _databases[name] = database = new MemoryIndexedDb(name, persistence is null ? null : changes => persistence.Append(name, changes));
            if (persistence?.Read(name) is { Count: > 0 } blocks)
            {
                var replayed = database.Replay(blocks);
                if (replayed < blocks.Count)
                {
                    persistence.Keep(name, replayed);
                }
            }
        }

        return database;
    }
}

/// <summary>Where the file backend keeps the committed changes of the databases of one origin.</summary>
internal interface IIndexedDbPersistence
{
    IEnumerable<string> Names();

    /// <summary>The changes of the committed transactions of the database, one list per transaction, in order.</summary>
    IReadOnlyList<IReadOnlyList<IndexedDbChange>> Read(string name);

    /// <summary>Cuts the log of the database back to its first <paramref name="blocks"/> transactions (the rest did not replay).</summary>
    void Keep(string name, int blocks);

    void Append(string name, IReadOnlyList<IndexedDbChange> changes);

    void Delete(string name);
}

/// <summary>One change of a committed transaction, as the file backend logs and replays it.</summary>
internal abstract record IndexedDbChange;

internal sealed record SetVersionChange(long Version) : IndexedDbChange;

internal sealed record CreateStoreChange(string Name, IndexedDbKeyPath? KeyPath, bool AutoIncrement) : IndexedDbChange;

internal sealed record DeleteStoreChange(string Name) : IndexedDbChange;

internal sealed record RenameStoreChange(string Name, string NewName) : IndexedDbChange;

internal sealed record CreateIndexChange(string Store, IndexedDbIndexSchema Index,
    IReadOnlyList<KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>> Entries) : IndexedDbChange;

internal sealed record DeleteIndexChange(string Store, string Name) : IndexedDbChange;

internal sealed record RenameIndexChange(string Store, string Name, string NewName) : IndexedDbChange;

internal sealed record GenerateKeyChange(string Store) : IndexedDbChange;

internal sealed record PutChange(string Store, IndexedDbKey Key, byte[] Value, IReadOnlyDictionary<string, IReadOnlyList<IndexedDbKey>> IndexKeys)
    : IndexedDbChange;

internal sealed record DeleteChange(string Store, IndexedDbKeyRange Range) : IndexedDbChange;

internal sealed record ClearChange(string Store) : IndexedDbChange;

/// <summary>
/// A database in memory. A transaction changes the live data at once and keeps an undo list (abort runs it backwards) and
/// the list of its changes (handed to <c>committed</c> on commit). The engine's scheduling keeps transactions that write to
/// the same object store apart; every operation takes the database's lock.
/// </summary>
internal sealed class MemoryIndexedDb(string name, Action<IReadOnlyList<IndexedDbChange>>? committed) : IIndexedDbDatabase
{
    private readonly Dictionary<string, StoreData> _stores = new(StringComparer.Ordinal);
    private readonly Action<IReadOnlyList<IndexedDbChange>>? _committed = committed;

    public string Name { get; } = name;

    public long Version { get; private set; }

    public IReadOnlyList<IndexedDbStoreSchema> Stores
    {
        get
        {
            lock (_stores)
            {
                return Schema();
            }
        }
    }

    public IIndexedDbTransaction Begin(bool versionChange) => new Transaction(this, versionChange);

    /// <summary>
    /// Applies logged transactions, each as a committed transaction that is not logged again, and returns how many applied:
    /// the first one that does not fit the state before it (a damaged log) is undone and ends the replay.
    /// </summary>
    public int Replay(IReadOnlyList<IReadOnlyList<IndexedDbChange>> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            var transaction = new Transaction(this, versionChange: true) { Replaying = true };
            try
            {
                foreach (var change in blocks[i])
                {
                    Apply(transaction, change);
                }
            }
            catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or ArgumentException)
            {
                transaction.Abort();
                return i;
            }

            transaction.Commit();
        }

        return blocks.Count;
    }

    private static void Apply(Transaction transaction, IndexedDbChange change)
    {
        switch (change)
        {
            case SetVersionChange c: transaction.SetVersion(c.Version); break;
            case CreateStoreChange c: transaction.CreateStore(c.Name, c.KeyPath, c.AutoIncrement); break;
            case DeleteStoreChange c: transaction.DeleteStore(c.Name); break;
            case RenameStoreChange c: transaction.RenameStore(c.Name, c.NewName); break;
            case CreateIndexChange c:
                if (!transaction.CreateIndex(c.Store, c.Index, c.Entries))
                {
                    throw new InvalidOperationException("A logged unique index does not fit its records.");
                }

                break;
            case DeleteIndexChange c: transaction.DeleteIndex(c.Store, c.Name); break;
            case RenameIndexChange c: transaction.RenameIndex(c.Store, c.Name, c.NewName); break;
            case GenerateKeyChange c: transaction.GenerateKey(c.Store); break;
            case PutChange c:
                if (transaction.Put(c.Store, c.Key, c.Value, c.IndexKeys, noOverwrite: false) != IndexedDbPutResult.Stored)
                {
                    throw new InvalidOperationException("A logged record does not fit its unique indexes.");
                }

                break;
            case DeleteChange c: transaction.Delete(c.Store, c.Range); break;
            case ClearChange c: transaction.Clear(c.Store); break;
        }
    }

    private IndexedDbStoreSchema[] Schema() =>
    [
        .. _stores.Values.OrderBy(s => s.Name, StringComparer.Ordinal).Select(s => new IndexedDbStoreSchema(s.Name, s.KeyPath, s.AutoIncrement,
            [.. s.Indexes.Values.OrderBy(i => i.Schema.Name, StringComparer.Ordinal).Select(i => i.Schema)])),
    ];

    /// <summary>A record of a store: its value and its keys per index.</summary>
    private sealed record Record(byte[] Value, IReadOnlyDictionary<string, IReadOnlyList<IndexedDbKey>> IndexKeys);

    private sealed class StoreData(string name, IndexedDbKeyPath? keyPath, bool autoIncrement)
    {
        public string Name { get; set; } = name;

        public IndexedDbKeyPath? KeyPath { get; } = keyPath;

        public bool AutoIncrement { get; } = autoIncrement;

        /// <summary>The key generator's current number.</summary>
        public double Generator { get; set; } = 1;

        public Dictionary<IndexedDbKey, Record> Records { get; } = [];

        public SortedSet<Entry> Keys { get; } = new(EntryComparer.Instance);

        public Dictionary<string, IndexData> Indexes { get; } = new(StringComparer.Ordinal);
    }

    private sealed class IndexData(IndexedDbIndexSchema schema)
    {
        public IndexedDbIndexSchema Schema { get; set; } = schema;

        public SortedSet<Entry> Entries { get; } = new(EntryComparer.Instance);
    }

    /// <summary>
    /// A key and primary key in sorted order; a bound has no primary key and sorts before (<c>Edge</c> -1) or after (+1) every
    /// entry of its key.
    /// </summary>
    private readonly record struct Entry(IndexedDbKey Key, IndexedDbKey? Primary, int Edge);

    private sealed class EntryComparer : IComparer<Entry>
    {
        public static EntryComparer Instance { get; } = new();

        public int Compare(Entry a, Entry b)
        {
            var c = IndexedDbKey.Compare(a.Key, b.Key);
            if (c != 0)
            {
                return c;
            }

            return a.Primary is not null && b.Primary is not null ? IndexedDbKey.Compare(a.Primary, b.Primary) : a.Edge.CompareTo(b.Edge);
        }
    }

    private sealed class Transaction(MemoryIndexedDb database, bool versionChange) : IIndexedDbTransaction
    {
        private readonly List<Action> _undo = [];
        private readonly List<IndexedDbChange> _changes = [];
        private bool _finished;

        public bool Replaying { get; init; }

        private Dictionary<string, StoreData> Data => database._stores;

        public IReadOnlyList<IndexedDbStoreSchema> Stores => Locked(database.Schema);

        public void SetVersion(long version) => Locked(() =>
        {
            RequireVersionChange();
            var old = database.Version;
            database.Version = version;
            Done(() => database.Version = old, new SetVersionChange(version));
        });

        public void CreateStore(string name, IndexedDbKeyPath? keyPath, bool autoIncrement) => Locked(() =>
        {
            RequireVersionChange();
            if (Data.ContainsKey(name))
            {
                throw new InvalidOperationException($"The object store '{name}' exists already.");
            }

            Data[name] = new StoreData(name, keyPath, autoIncrement);
            Done(() => Data.Remove(name), new CreateStoreChange(name, keyPath, autoIncrement));
        });

        public void DeleteStore(string name) => Locked(() =>
        {
            RequireVersionChange();
            var store = Store(name);
            Data.Remove(name);
            Done(() => Data[name] = store, new DeleteStoreChange(name));
        });

        public void RenameStore(string name, string newName) => Locked(() =>
        {
            RequireVersionChange();
            var store = Store(name);
            if (name == newName)
            {
                return;
            }

            if (Data.ContainsKey(newName))
            {
                throw new InvalidOperationException($"The object store '{newName}' exists already.");
            }

            Data.Remove(name);
            Data[newName] = store;
            store.Name = newName;
            Done(() =>
            {
                Data.Remove(newName);
                Data[name] = store;
                store.Name = name;
            }, new RenameStoreChange(name, newName));
        });

        public bool CreateIndex(string store, IndexedDbIndexSchema index, IReadOnlyList<KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>> entries) =>
            Locked(() =>
            {
                RequireVersionChange();
                var data = Store(store);
                if (data.Indexes.ContainsKey(index.Name))
                {
                    throw new InvalidOperationException($"The index '{index.Name}' exists already.");
                }

                var created = new IndexData(index);
                var keys = new Dictionary<IndexedDbKey, Dictionary<string, IReadOnlyList<IndexedDbKey>>>();
                foreach (var (primary, indexKeys) in entries)
                {
                    if (!data.Records.ContainsKey(primary))
                    {
                        continue;
                    }

                    foreach (var key in indexKeys.Distinct())
                    {
                        if (index.Unique && created.Entries.GetViewBetween(new(key, null, -1), new(key, null, 1)).Any())
                        {
                            return false;
                        }

                        created.Entries.Add(new(key, primary, 0));
                    }

                    keys[primary] = new(data.Records[primary].IndexKeys, StringComparer.Ordinal) { [index.Name] = indexKeys };
                }

                var old = data.Records.Where(r => keys.ContainsKey(r.Key)).ToArray();
                foreach (var (primary, indexKeys) in keys)
                {
                    data.Records[primary] = data.Records[primary] with { IndexKeys = indexKeys };
                }

                data.Indexes[index.Name] = created;
                Done(() =>
                {
                    data.Indexes.Remove(index.Name);
                    foreach (var (primary, record) in old)
                    {
                        data.Records[primary] = record;
                    }
                }, new CreateIndexChange(store, index, entries));
                return true;
            });

        public void DeleteIndex(string store, string name) => Locked(() =>
        {
            RequireVersionChange();
            var data = Store(store);
            var index = Index(data, name);
            data.Indexes.Remove(name);
            Done(() => data.Indexes[name] = index, new DeleteIndexChange(store, name));
        });

        public void RenameIndex(string store, string name, string newName) => Locked(() =>
        {
            RequireVersionChange();
            var data = Store(store);
            var index = Index(data, name);
            if (name == newName)
            {
                return;
            }

            if (data.Indexes.ContainsKey(newName))
            {
                throw new InvalidOperationException($"The index '{newName}' exists already.");
            }

            var old = index.Schema;
            data.Indexes.Remove(name);
            data.Indexes[newName] = index;
            index.Schema = old with { Name = newName };
            Done(() =>
            {
                data.Indexes.Remove(newName);
                data.Indexes[name] = index;
                index.Schema = old;
            }, new RenameIndexChange(store, name, newName));
        });

        public IndexedDbKey? GenerateKey(string store) => Locked(() =>
        {
            var data = Store(store);
            if (!data.AutoIncrement || data.Generator > 9007199254740992d)
            {
                return null;
            }

            var key = data.Generator;
            data.Generator = key + 1;
            Done(() => data.Generator = key, new GenerateKeyChange(store));
            return IndexedDbKey.FromNumber(key);
        });

        public IndexedDbPutResult Put(string store, IndexedDbKey key, byte[] value, IReadOnlyDictionary<string, IReadOnlyList<IndexedDbKey>> indexKeys,
            bool noOverwrite) => Locked(() =>
        {
            RequireOpen();
            var data = Store(store);
            var exists = data.Records.TryGetValue(key, out var old);
            if (exists && noOverwrite)
            {
                return IndexedDbPutResult.KeyExists;
            }

            foreach (var (name, keys) in indexKeys)
            {
                var index = Index(data, name);
                if (index.Schema.Unique && keys.Any(k => index.Entries.GetViewBetween(new(k, null, -1), new(k, null, 1)).Any(e => !e.Primary!.Equals(key))))
                {
                    return IndexedDbPutResult.IndexConstraint;
                }
            }

            if (old is not null)
            {
                RemoveRecord(data, key, old);
            }

            var record = new Record([.. value], new Dictionary<string, IReadOnlyList<IndexedDbKey>>(indexKeys, StringComparer.Ordinal));
            AddRecord(data, key, record);
            var generator = data.Generator;
            if (data.AutoIncrement && key.Type == IndexedDbKeyType.Number && key.Number >= data.Generator)
            {
                data.Generator = Math.Floor(Math.Min(key.Number, 9007199254740992d)) + 1;
            }

            Done(() =>
            {
                data.Generator = generator;
                RemoveRecord(data, key, record);
                if (old is not null)
                {
                    AddRecord(data, key, old);
                }
            }, new PutChange(store, key, record.Value, record.IndexKeys));
            return IndexedDbPutResult.Stored;
        });

        public int Delete(string store, IndexedDbKeyRange range) => Locked(() =>
        {
            RequireOpen();
            var data = Store(store);
            var removed = View(data.Keys, range).Select(e => (e.Key, data.Records[e.Key])).ToArray();
            foreach (var (key, record) in removed)
            {
                RemoveRecord(data, key, record);
            }

            Done(() =>
            {
                foreach (var (key, record) in removed)
                {
                    AddRecord(data, key, record);
                }
            }, new DeleteChange(store, range));
            return removed.Length;
        });

        public void Clear(string store) => Locked(() =>
        {
            RequireOpen();
            var data = Store(store);
            var removed = data.Records.ToArray();
            foreach (var (key, record) in removed)
            {
                RemoveRecord(data, key, record);
            }

            Done(() =>
            {
                foreach (var (key, record) in removed)
                {
                    AddRecord(data, key, record);
                }
            }, new ClearChange(store));
        });

        public IReadOnlyList<IndexedDbRecord> GetAll(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, int count) =>
            Locked(() =>
            {
                RequireOpen();
                var data = Store(store);
                var result = new List<IndexedDbRecord>();
                IndexedDbKey? key = null;
                IndexedDbKey? primary = null;
                while ((count <= 0 || result.Count < count) && Step(data, index, range, direction, key, primary, null, null) is { } record)
                {
                    result.Add(record);
                    (key, primary) = (record.Key, record.PrimaryKey);
                }

                return (IReadOnlyList<IndexedDbRecord>)result;
            });

        public int Count(string store, string? index, IndexedDbKeyRange? range) => Locked(() =>
        {
            RequireOpen();
            var data = Store(store);
            return View(index is null ? data.Keys : Index(data, index).Entries, range).Count();
        });

        public IndexedDbRecord? Next(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, IndexedDbKey? key,
            IndexedDbKey? primaryKey, IndexedDbKey? target, IndexedDbKey? targetPrimaryKey) => Locked(() =>
        {
            RequireOpen();
            return Step(Store(store), index, range, direction, key, primaryKey, target, targetPrimaryKey);
        });

        public void Commit() => Locked(() =>
        {
            RequireOpen();
            if (!Replaying && _changes.Count > 0 && database._committed is { } committed)
            {
                try
                {
                    committed(_changes);
                }
                catch
                {
                    // Not kept (e.g. the disk is full): the transaction is undone, so memory and the log agree.
                    Undo();
                    throw;
                }
            }

            _finished = true;
        });

        public void Abort() => Locked(() =>
        {
            RequireOpen();
            Undo();
        });

        private void Undo()
        {
            _finished = true;
            for (var i = _undo.Count - 1; i >= 0; i--)
            {
                _undo[i]();
            }
        }

        private IndexedDbRecord? Step(StoreData data, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, IndexedDbKey? key,
            IndexedDbKey? primaryKey, IndexedDbKey? target, IndexedDbKey? targetPrimaryKey)
        {
            var entries = index is null ? data.Keys : Index(data, index).Entries;
            if (entries.Count == 0)
            {
                return null;
            }

            var comparer = EntryComparer.Instance;
            var forward = direction is IndexedDbDirection.Next or IndexedDbDirection.NextUnique;
            var unique = direction is IndexedDbDirection.NextUnique or IndexedDbDirection.PrevUnique;
            var low = range?.Lower is { } lower ? new Entry(lower, null, range.LowerOpen ? 1 : -1) : entries.Min;
            var high = range?.Upper is { } upper ? new Entry(upper, null, range.UpperOpen ? -1 : 1) : entries.Max;
            Entry? skip = null;
            if (key is not null)
            {
                // A store's entries are their own primary key; an index entry without a primary key position skips its whole key.
                var position = unique || primaryKey is null ? new Entry(key, null, forward ? 1 : -1) : new Entry(key, index is null ? key : primaryKey, 0);
                if (forward ? comparer.Compare(position, low) >= 0 : comparer.Compare(position, high) <= 0)
                {
                    (low, high) = forward ? (position, high) : (low, position);
                    skip = position;
                }
            }

            if (target is not null)
            {
                var bound = targetPrimaryKey is not null ? new Entry(target, targetPrimaryKey, 0) : new Entry(target, null, forward ? -1 : 1);
                if (forward ? comparer.Compare(bound, low) > 0 : comparer.Compare(bound, high) < 0)
                {
                    (low, high) = forward ? (bound, high) : (low, bound);
                    skip = null;
                }
            }

            if (comparer.Compare(low, high) > 0)
            {
                return null;
            }

            var view = entries.GetViewBetween(low, high);
            Entry? found = null;
            foreach (var entry in forward ? view : view.Reverse())
            {
                if (skip is { } s && comparer.Compare(entry, s) == 0)
                {
                    continue;
                }

                found = entry;
                break;
            }

            if (found is not { } result)
            {
                return null;
            }

            if (direction == IndexedDbDirection.PrevUnique)
            {
                var first = new Entry(result.Key, null, -1);
                result = entries.GetViewBetween(comparer.Compare(first, low) > 0 ? first : low, result).Min;
            }

            var primary = result.Primary ?? result.Key;
            return new IndexedDbRecord(result.Key, primary, data.Records[primary].Value);
        }

        private static IEnumerable<Entry> View(SortedSet<Entry> entries, IndexedDbKeyRange? range)
        {
            if (entries.Count == 0)
            {
                return [];
            }

            var low = range?.Lower is { } lower ? new Entry(lower, null, range.LowerOpen ? 1 : -1) : entries.Min;
            var high = range?.Upper is { } upper ? new Entry(upper, null, range.UpperOpen ? -1 : 1) : entries.Max;
            return EntryComparer.Instance.Compare(low, high) > 0 ? [] : entries.GetViewBetween(low, high).ToArray();
        }

        private static void AddRecord(StoreData data, IndexedDbKey key, Record record)
        {
            data.Records[key] = record;
            data.Keys.Add(new(key, key, 0));
            foreach (var (name, keys) in record.IndexKeys)
            {
                if (data.Indexes.TryGetValue(name, out var index))
                {
                    foreach (var k in keys)
                    {
                        index.Entries.Add(new(k, key, 0));
                    }
                }
            }
        }

        private static void RemoveRecord(StoreData data, IndexedDbKey key, Record record)
        {
            data.Records.Remove(key);
            data.Keys.Remove(new(key, key, 0));
            foreach (var (name, keys) in record.IndexKeys)
            {
                if (data.Indexes.TryGetValue(name, out var index))
                {
                    foreach (var k in keys)
                    {
                        index.Entries.Remove(new(k, key, 0));
                    }
                }
            }
        }

        private StoreData Store(string name) =>
            Data.TryGetValue(name, out var store) ? store : throw new KeyNotFoundException($"No object store '{name}'.");

        private static IndexData Index(StoreData store, string name) =>
            store.Indexes.TryGetValue(name, out var index) ? index : throw new KeyNotFoundException($"No index '{name}' in '{store.Name}'.");

        private void Done(Action undo, IndexedDbChange change)
        {
            _undo.Add(undo);
            _changes.Add(change);
        }

        private void RequireOpen()
        {
            if (_finished)
            {
                throw new InvalidOperationException("The transaction has finished.");
            }
        }

        private void RequireVersionChange()
        {
            RequireOpen();
            if (!versionChange)
            {
                throw new InvalidOperationException("Only a version change transaction may change the schema.");
            }
        }

        private T Locked<T>(Func<T> body)
        {
            lock (Data)
            {
                return body();
            }
        }

        private void Locked(Action body)
        {
            lock (Data)
            {
                body();
            }
        }
    }
}
