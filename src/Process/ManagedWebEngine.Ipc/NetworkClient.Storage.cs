using ManagedWebEngine.Net;
using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// localStorage and IndexedDB through the network process (#1565, see <see cref="StorageServer"/>): the renderer writes no
/// file, and every renderer of the engine sees the same items and databases. Each call of the contracts is one message and
/// one reply, blocking like the cookie calls; the exceptions the backend throws there are thrown here.
/// </summary>
public sealed partial class NetworkClient
{
    private StorageProxy? _storage;
    private IndexedDbProxy? _indexedDb;

    /// <summary>The localStorage of every renderer of the engine, kept by the network process.</summary>
    public IStorageBackend Storage => _storage ??= new StorageProxy(this);

    /// <summary>The IndexedDB databases of every renderer of the engine, kept by the network process.</summary>
    public IIndexedDbBackend IndexedDb => _indexedDb ??= new IndexedDbProxy(this);

    /// <summary>
    /// Another renderer changed localStorage of an origin (#1565): the origin, the key, the old and the new value (all three
    /// null for a clear) and the URL of the document that changed it. Raised on the connection's reading thread.
    /// </summary>
    public event Action<string, string?, string?, string?, string>? StorageChanged;

    /// <summary>Tells the engine's other renderers of a change of localStorage, for their storage events; nothing waits for it.</summary>
    public void PostStorageChange(string origin, string? key, string? oldValue, string? newValue, string url)
    {
        var message = NetworkWire.Message(NetworkMessageKind.StorageChanged, 0, w =>
        {
            w.Write(origin);
            w.WriteNullableString(key);
            w.WriteNullableString(oldValue);
            w.WriteNullableString(newValue);
            w.Write(url);
        });
        _ = Task.Run(async () =>
        {
            try
            {
                var connection = await ConnectionAsync(CancellationToken.None).ConfigureAwait(false);
                await connection.WriteAsync(message, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is NetException or ObjectDisposedException)
            {
                // The network process is gone: the other renderers miss this event.
            }
        });
    }

    private void ReceiveStorageChange(ArraySegment<byte> payload)
    {
        using var reader = NetworkWire.Reader(payload);
        StorageChanged?.Invoke(reader.ReadString(), reader.ReadNullableString(), reader.ReadNullableString(), reader.ReadNullableString(),
            reader.ReadString());
    }

    /// <summary>A storage call: its reply after the status byte, or the backend's exception.</summary>
    private BinaryReader StorageCall(NetworkMessageKind kind, Action<BinaryWriter> payload)
    {
        BinaryReader reader;
        try
        {
            reader = Call(kind, payload);
        }
        catch (NetException exception)
        {
            throw new IOException($"The network process keeps the storage: {exception.Message}", exception);
        }

        var status = (StorageStatus)reader.ReadByte();
        if (status == StorageStatus.Ok)
        {
            return reader;
        }

        var message = reader.ReadString();
        reader.Dispose();
        throw status switch
        {
            StorageStatus.KeyNotFound => new KeyNotFoundException(message),
            StorageStatus.Io => new IOException(message),
            StorageStatus.Argument => new ArgumentException(message),
            _ => new InvalidOperationException(message),
        };
    }

    private sealed class StorageProxy(NetworkClient client) : IStorageBackend
    {
        public IStorageArea Open(string origin) => new Area(client, origin);
    }

    private sealed class Area(NetworkClient client, string origin) : IStorageArea
    {
        public string Origin { get; } = origin;

        public long Quota
        {
            get
            {
                using var reader = client.StorageCall(NetworkMessageKind.StorageUsage, w => w.Write(Origin));
                return reader.ReadInt64();
            }
        }

        public long Usage
        {
            get
            {
                using var reader = client.StorageCall(NetworkMessageKind.StorageUsage, w => w.Write(Origin));
                reader.ReadInt64();
                return reader.ReadInt64();
            }
        }

        public IReadOnlyList<string> Keys
        {
            get
            {
                using var reader = client.StorageCall(NetworkMessageKind.StorageKeys, w => w.Write(Origin));
                var keys = new string[reader.ReadInt32()];
                for (var i = 0; i < keys.Length; i++)
                {
                    keys[i] = reader.ReadString();
                }

                return keys;
            }
        }

        public string? Get(string key)
        {
            using var reader = client.StorageCall(NetworkMessageKind.StorageGet, w =>
            {
                w.Write(Origin);
                w.Write(key);
            });
            return reader.ReadNullableString();
        }

        public bool Set(string key, string value)
        {
            using var reader = client.StorageCall(NetworkMessageKind.StorageSet, w =>
            {
                w.Write(Origin);
                w.Write(key);
                w.Write(value);
            });
            return reader.ReadBoolean();
        }

        public bool Remove(string key)
        {
            using var reader = client.StorageCall(NetworkMessageKind.StorageRemove, w =>
            {
                w.Write(Origin);
                w.Write(key);
            });
            return reader.ReadBoolean();
        }

        public void Clear() => client.StorageCall(NetworkMessageKind.StorageClear, w => w.Write(Origin)).Dispose();
    }

    private sealed class IndexedDbProxy(NetworkClient client) : IIndexedDbBackend
    {
        public IIndexedDbOrigin Open(string origin) => new IndexedDbOrigin(client, origin);
    }

    private sealed class IndexedDbOrigin(NetworkClient client, string origin) : IIndexedDbOrigin
    {
        public string Origin { get; } = origin;

        public IReadOnlyList<IndexedDbDatabaseInfo> Databases
        {
            get
            {
                using var reader = client.StorageCall(NetworkMessageKind.IndexedDbDatabases, w => w.Write(Origin));
                var databases = new IndexedDbDatabaseInfo[reader.ReadInt32()];
                for (var i = 0; i < databases.Length; i++)
                {
                    databases[i] = new IndexedDbDatabaseInfo(reader.ReadString(), reader.ReadInt64());
                }

                return databases;
            }
        }

        public IIndexedDbDatabase Open(string name) => new IndexedDbDatabase(client, Origin, name);

        public bool Delete(string name)
        {
            using var reader = client.StorageCall(NetworkMessageKind.IndexedDbDelete, w =>
            {
                w.Write(Origin);
                w.Write(name);
            });
            return reader.ReadBoolean();
        }
    }

    private sealed class IndexedDbDatabase(NetworkClient client, string origin, string name) : IIndexedDbDatabase
    {
        public string Name { get; } = name;

        public long Version
        {
            get
            {
                using var reader = Info();
                return reader.ReadInt64();
            }
        }

        public IReadOnlyList<IndexedDbStoreSchema> Stores
        {
            get
            {
                using var reader = Info();
                reader.ReadInt64();
                return reader.ReadStores();
            }
        }

        public IIndexedDbTransaction Begin(bool versionChange)
        {
            using var reader = client.StorageCall(NetworkMessageKind.IndexedDbBegin, w =>
            {
                w.Write(origin);
                w.Write(Name);
                w.Write(versionChange);
            });
            return new IndexedDbTransaction(client, reader.ReadInt32());
        }

        private BinaryReader Info() => client.StorageCall(NetworkMessageKind.IndexedDbInfo, w =>
        {
            w.Write(origin);
            w.Write(Name);
        });
    }

    /// <summary>A transaction in the network process, named by the number it answered to IndexedDbBegin.</summary>
    private sealed class IndexedDbTransaction(NetworkClient client, int number) : IIndexedDbTransaction
    {
        public IReadOnlyList<IndexedDbStoreSchema> Stores
        {
            get
            {
                using var reader = Operate(IndexedDbOperation.Stores, _ => { });
                return reader.ReadStores();
            }
        }

        public void SetVersion(long version) => Operate(IndexedDbOperation.SetVersion, w => w.Write(version)).Dispose();

        public void CreateStore(string name, IndexedDbKeyPath? keyPath, bool autoIncrement) => Operate(IndexedDbOperation.CreateStore, w =>
        {
            w.Write(name);
            w.WriteKeyPath(keyPath);
            w.Write(autoIncrement);
        }).Dispose();

        public void DeleteStore(string name) => Operate(IndexedDbOperation.DeleteStore, w => w.Write(name)).Dispose();

        public void RenameStore(string name, string newName) => Operate(IndexedDbOperation.RenameStore, w =>
        {
            w.Write(name);
            w.Write(newName);
        }).Dispose();

        public bool CreateIndex(string store, IndexedDbIndexSchema index,
            IReadOnlyList<KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>> entries)
        {
            using var reader = Operate(IndexedDbOperation.CreateIndex, w =>
            {
                w.Write(store);
                w.WriteIndex(index);
                w.Write(entries.Count);
                foreach (var (key, keys) in entries)
                {
                    w.WriteKey(key);
                    w.WriteKeys(keys);
                }
            });
            return reader.ReadBoolean();
        }

        public void DeleteIndex(string store, string name) => Operate(IndexedDbOperation.DeleteIndex, w =>
        {
            w.Write(store);
            w.Write(name);
        }).Dispose();

        public void RenameIndex(string store, string name, string newName) => Operate(IndexedDbOperation.RenameIndex, w =>
        {
            w.Write(store);
            w.Write(name);
            w.Write(newName);
        }).Dispose();

        public IndexedDbKey? GenerateKey(string store)
        {
            using var reader = Operate(IndexedDbOperation.GenerateKey, w => w.Write(store));
            return reader.ReadNullableKey();
        }

        public IndexedDbPutResult Put(string store, IndexedDbKey key, byte[] value, IReadOnlyDictionary<string, IReadOnlyList<IndexedDbKey>> indexKeys,
            bool noOverwrite)
        {
            using var reader = Operate(IndexedDbOperation.Put, w =>
            {
                w.Write(store);
                w.WriteKey(key);
                w.WriteBytes(value);
                w.Write(indexKeys.Count);
                foreach (var (index, keys) in indexKeys)
                {
                    w.Write(index);
                    w.WriteKeys(keys);
                }

                w.Write(noOverwrite);
            });
            return (IndexedDbPutResult)reader.ReadByte();
        }

        public int Delete(string store, IndexedDbKeyRange range)
        {
            using var reader = Operate(IndexedDbOperation.Delete, w =>
            {
                w.Write(store);
                w.WriteRange(range);
            });
            return reader.ReadInt32();
        }

        public void Clear(string store) => Operate(IndexedDbOperation.Clear, w => w.Write(store)).Dispose();

        public IReadOnlyList<IndexedDbRecord> GetAll(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, int count)
        {
            using var reader = Operate(IndexedDbOperation.GetAll, w =>
            {
                w.Write(store);
                w.WriteNullableString(index);
                w.WriteRange(range);
                w.Write((byte)direction);
                w.Write(count);
            });
            var records = new IndexedDbRecord[reader.ReadInt32()];
            for (var i = 0; i < records.Length; i++)
            {
                records[i] = reader.ReadRecord();
            }

            return records;
        }

        public int Count(string store, string? index, IndexedDbKeyRange? range)
        {
            using var reader = Operate(IndexedDbOperation.Count, w =>
            {
                w.Write(store);
                w.WriteNullableString(index);
                w.WriteRange(range);
            });
            return reader.ReadInt32();
        }

        public IndexedDbRecord? Next(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, IndexedDbKey? key,
            IndexedDbKey? primaryKey, IndexedDbKey? target, IndexedDbKey? targetPrimaryKey)
        {
            using var reader = Operate(IndexedDbOperation.Next, w =>
            {
                w.Write(store);
                w.WriteNullableString(index);
                w.WriteRange(range);
                w.Write((byte)direction);
                w.WriteNullableKey(key);
                w.WriteNullableKey(primaryKey);
                w.WriteNullableKey(target);
                w.WriteNullableKey(targetPrimaryKey);
            });
            return reader.ReadBoolean() ? reader.ReadRecord() : null;
        }

        public void Commit() => Operate(IndexedDbOperation.Commit, _ => { }).Dispose();

        public void Abort() => Operate(IndexedDbOperation.Abort, _ => { }).Dispose();

        private BinaryReader Operate(IndexedDbOperation operation, Action<BinaryWriter> payload) =>
            client.StorageCall(NetworkMessageKind.IndexedDbOperation, w =>
            {
                w.Write(number);
                w.Write((byte)operation);
                payload(w);
            });
    }
}
