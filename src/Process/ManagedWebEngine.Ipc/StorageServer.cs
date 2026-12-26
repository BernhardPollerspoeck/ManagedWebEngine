using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The localStorage and IndexedDB of every renderer of an engine (#1565), served by the network process: the renderers are
/// sandboxed and write no file, so the backends (in memory or in the host's folders) live here, and every renderer sees the
/// same items and databases. One lock serialises the calls of all renderers, as an engine thread does in one process.
/// </summary>
/// <remarks>
/// Each renderer's engine schedules its own transactions (the IndexedDB contract), but no engine sees another renderer's. The
/// backends write a transaction's changes at once and undo them on abort, so two renderers' transactions must never be open
/// at the same time: an abort would undo the other's commit as well. So IndexedDB has a turn: a renderer's first open
/// transaction waits until no other renderer has one open, and its transactions keep the turn until the last of them commits
/// or aborts (or the renderer is gone). One turn for all databases, so no two renderers can wait on each other. A transaction
/// ends within its own tasks; the wait has a limit only as a safety net, after which the transaction fails.
/// </remarks>
internal sealed class StorageServer(IStorageBackend storage, IIndexedDbBackend indexedDb, TimeSpan? turnTimeout = null)
{
    private readonly Lock _lock = new();
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly TimeSpan _turnTimeout = turnTimeout ?? TimeSpan.FromSeconds(10);
    private readonly IStorageBackend _storage = storage;
    private readonly IIndexedDbBackend _indexedDb = indexedDb;

    public static bool Handles(NetworkMessageKind kind) => kind is >= NetworkMessageKind.StorageKeys and <= NetworkMessageKind.IndexedDbOperation;

    /// <summary>A renderer's connection: its open transactions and its IndexedDB turn.</summary>
    public Session Connect() => new(this);

    internal sealed class Session(StorageServer server) : IDisposable
    {
        private readonly Dictionary<int, IIndexedDbTransaction> _transactions = [];
        private int _nextTransaction;
        private bool _hasTurn;
        private bool _disposed;

        /// <summary>The reply to a storage message; a transaction's begin may first wait for the renderer's turn.</summary>
        public async Task<byte[]> AnswerAsync(NetworkMessageKind kind, int id, ArraySegment<byte> payload, CancellationToken cancellationToken)
        {
            lock (server._lock)
            {
                if (kind != NetworkMessageKind.IndexedDbBegin || _hasTurn)
                {
                    return Locked(kind, id, payload);
                }
            }

            if (!await server._turn.WaitAsync(server._turnTimeout, cancellationToken).ConfigureAwait(false))
            {
                return Status(id, StorageStatus.Io, "An IndexedDB transaction of another tab did not end.");
            }

            lock (server._lock)
            {
                if (_hasTurn || _disposed)
                {
                    // Another begin of this renderer got the turn meanwhile, or the renderer is gone.
                    server._turn.Release();
                }
                else
                {
                    _hasTurn = true;
                }

                return _disposed ? Status(id, StorageStatus.Io, "The connection has ended.") : Locked(kind, id, payload);
            }
        }

        /// <summary>The renderer is gone: its open transactions are undone, and it gives up its turn.</summary>
        public void Dispose()
        {
            lock (server._lock)
            {
                _disposed = true;
                foreach (var transaction in _transactions.Values)
                {
                    try
                    {
                        transaction.Abort();
                    }
                    catch (InvalidOperationException)
                    {
                        // Already finished in the backend: nothing to undo.
                    }
                }

                _transactions.Clear();
                GiveUpTurn();
            }
        }

        // Under the server's lock: the answer, and the turn given up once the renderer's last transaction ended.
        private byte[] Locked(NetworkMessageKind kind, int id, ArraySegment<byte> payload)
        {
            using var reader = NetworkWire.Reader(payload);
            try
            {
                return Answer(kind, id, reader);
            }
            catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or IOException or ArgumentException)
            {
                return Status(id, exception switch
                {
                    KeyNotFoundException => StorageStatus.KeyNotFound,
                    IOException => StorageStatus.Io,
                    ArgumentException => StorageStatus.Argument,
                    _ => StorageStatus.InvalidOperation,
                }, exception.Message);
            }
            finally
            {
                if (_transactions.Count == 0)
                {
                    GiveUpTurn();
                }
            }
        }

        private void GiveUpTurn()
        {
            if (_hasTurn)
            {
                _hasTurn = false;
                server._turn.Release();
            }
        }

        private static byte[] Status(int id, StorageStatus status, string message) => NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
        {
            w.Write((byte)status);
            w.Write(message);
        });

        private byte[] Answer(NetworkMessageKind kind, int id, BinaryReader reader)
        {
            switch (kind)
            {
                case NetworkMessageKind.StorageKeys:
                {
                    var keys = server._storage.Open(reader.ReadString()).Keys;
                    return Ok(id, w =>
                    {
                        w.Write(keys.Count);
                        foreach (var key in keys)
                        {
                            w.Write(key);
                        }
                    });
                }

                case NetworkMessageKind.StorageGet:
                {
                    var value = server._storage.Open(reader.ReadString()).Get(reader.ReadString());
                    return Ok(id, w => w.WriteNullableString(value));
                }

                case NetworkMessageKind.StorageSet:
                {
                    var stored = server._storage.Open(reader.ReadString()).Set(reader.ReadString(), reader.ReadString());
                    return Ok(id, w => w.Write(stored));
                }

                case NetworkMessageKind.StorageRemove:
                {
                    var removed = server._storage.Open(reader.ReadString()).Remove(reader.ReadString());
                    return Ok(id, w => w.Write(removed));
                }

                case NetworkMessageKind.StorageClear:
                    server._storage.Open(reader.ReadString()).Clear();
                    return Ok(id);
                case NetworkMessageKind.StorageUsage:
                {
                    var area = server._storage.Open(reader.ReadString());
                    return Ok(id, w =>
                    {
                        w.Write(area.Quota);
                        w.Write(area.Usage);
                    });
                }

                case NetworkMessageKind.IndexedDbDatabases:
                {
                    var databases = server._indexedDb.Open(reader.ReadString()).Databases;
                    return Ok(id, w =>
                    {
                        w.Write(databases.Count);
                        foreach (var database in databases)
                        {
                            w.Write(database.Name);
                            w.Write(database.Version);
                        }
                    });
                }

                case NetworkMessageKind.IndexedDbDelete:
                {
                    var deleted = server._indexedDb.Open(reader.ReadString()).Delete(reader.ReadString());
                    return Ok(id, w => w.Write(deleted));
                }

                case NetworkMessageKind.IndexedDbInfo:
                {
                    var database = server._indexedDb.Open(reader.ReadString()).Open(reader.ReadString());
                    return Ok(id, w =>
                    {
                        w.Write(database.Version);
                        w.WriteStores(database.Stores);
                    });
                }

                case NetworkMessageKind.IndexedDbBegin:
                {
                    var database = server._indexedDb.Open(reader.ReadString()).Open(reader.ReadString());
                    var transaction = database.Begin(reader.ReadBoolean());
                    var number = ++_nextTransaction;
                    _transactions[number] = transaction;
                    return Ok(id, w => w.Write(number));
                }

                case NetworkMessageKind.IndexedDbOperation:
                    return Operate(id, reader);
                default:
                    throw new InvalidOperationException($"No storage call {kind}.");
            }
        }

        private byte[] Operate(int id, BinaryReader reader)
        {
            var number = reader.ReadInt32();
            if (!_transactions.TryGetValue(number, out var transaction))
            {
                throw new InvalidOperationException("The transaction has finished.");
            }

            switch ((IndexedDbOperation)reader.ReadByte())
            {
                case IndexedDbOperation.Stores:
                    return Ok(id, w => w.WriteStores(transaction.Stores));
                case IndexedDbOperation.SetVersion:
                    transaction.SetVersion(reader.ReadInt64());
                    return Ok(id);
                case IndexedDbOperation.CreateStore:
                    transaction.CreateStore(reader.ReadString(), reader.ReadKeyPath(), reader.ReadBoolean());
                    return Ok(id);
                case IndexedDbOperation.DeleteStore:
                    transaction.DeleteStore(reader.ReadString());
                    return Ok(id);
                case IndexedDbOperation.RenameStore:
                    transaction.RenameStore(reader.ReadString(), reader.ReadString());
                    return Ok(id);
                case IndexedDbOperation.CreateIndex:
                {
                    var store = reader.ReadString();
                    var index = reader.ReadIndex();
                    var entries = new KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>[reader.ReadCount()];
                    for (var i = 0; i < entries.Length; i++)
                    {
                        entries[i] = new(reader.ReadKey(), reader.ReadKeys());
                    }

                    var created = transaction.CreateIndex(store, index, entries);
                    return Ok(id, w => w.Write(created));
                }

                case IndexedDbOperation.DeleteIndex:
                    transaction.DeleteIndex(reader.ReadString(), reader.ReadString());
                    return Ok(id);
                case IndexedDbOperation.RenameIndex:
                    transaction.RenameIndex(reader.ReadString(), reader.ReadString(), reader.ReadString());
                    return Ok(id);
                case IndexedDbOperation.GenerateKey:
                {
                    var key = transaction.GenerateKey(reader.ReadString());
                    return Ok(id, w => w.WriteNullableKey(key));
                }

                case IndexedDbOperation.Put:
                {
                    var store = reader.ReadString();
                    var key = reader.ReadKey();
                    var value = reader.ReadBytes();
                    var indexKeys = new Dictionary<string, IReadOnlyList<IndexedDbKey>>(StringComparer.Ordinal);
                    for (var count = reader.ReadCount(); count > 0; count--)
                    {
                        indexKeys[reader.ReadString()] = reader.ReadKeys();
                    }

                    var result = transaction.Put(store, key, value, indexKeys, reader.ReadBoolean());
                    return Ok(id, w => w.Write((byte)result));
                }

                case IndexedDbOperation.Delete:
                {
                    var deleted = transaction.Delete(reader.ReadString(), reader.ReadRange()!);
                    return Ok(id, w => w.Write(deleted));
                }

                case IndexedDbOperation.Clear:
                    transaction.Clear(reader.ReadString());
                    return Ok(id);
                case IndexedDbOperation.GetAll:
                {
                    var records = transaction.GetAll(reader.ReadString(), reader.ReadNullableString(), reader.ReadRange(),
                        (IndexedDbDirection)reader.ReadByte(), reader.ReadInt32());
                    return Ok(id, w =>
                    {
                        w.Write(records.Count);
                        foreach (var record in records)
                        {
                            w.WriteRecord(record);
                        }
                    });
                }

                case IndexedDbOperation.Count:
                {
                    var count = transaction.Count(reader.ReadString(), reader.ReadNullableString(), reader.ReadRange());
                    return Ok(id, w => w.Write(count));
                }

                case IndexedDbOperation.Next:
                {
                    var record = transaction.Next(reader.ReadString(), reader.ReadNullableString(), reader.ReadRange(),
                        (IndexedDbDirection)reader.ReadByte(), reader.ReadNullableKey(), reader.ReadNullableKey(), reader.ReadNullableKey(),
                        reader.ReadNullableKey());
                    return Ok(id, w =>
                    {
                        w.Write(record is not null);
                        if (record is not null)
                        {
                            w.WriteRecord(record);
                        }
                    });
                }

                case IndexedDbOperation.Commit:
                    // Finished either way: a commit that fails is undone by the backend.
                    _transactions.Remove(number);
                    transaction.Commit();
                    return Ok(id);
                case IndexedDbOperation.Abort:
                    _transactions.Remove(number);
                    transaction.Abort();
                    return Ok(id);
                default:
                    throw new InvalidOperationException("No such IndexedDB operation.");
            }
        }

        private static byte[] Ok(int id, Action<BinaryWriter>? payload = null) => NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
        {
            w.Write((byte)StorageStatus.Ok);
            payload?.Invoke(w);
        });
    }

}
