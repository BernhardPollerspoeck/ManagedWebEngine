using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The localStorage and IndexedDB of every renderer of an engine (#1565), served by the network process: the renderers are
/// sandboxed and write no file, so the backends (in memory or in the host's folders) live here, and every renderer sees the
/// same items and databases. One lock serialises the calls of all renderers, as an engine thread does in one process. A
/// renderer's change of an origin's items goes to every other renderer, for their storage events.
/// </summary>
internal sealed class StorageServer(IStorageBackend storage, IIndexedDbBackend indexedDb)
{
    private readonly Lock _lock = new();
    private readonly List<Session> _sessions = [];

    public static bool Handles(NetworkMessageKind kind) => kind is >= NetworkMessageKind.StorageKeys and <= NetworkMessageKind.IndexedDbOperation;

    /// <summary>A renderer's connection: its transactions, and where the other renderers' changes go.</summary>
    public Session Connect(Func<byte[], Task> write)
    {
        var session = new Session(this, write);
        lock (_lock)
        {
            _sessions.Add(session);
        }

        return session;
    }

    internal sealed class Session(StorageServer server, Func<byte[], Task> write) : IDisposable
    {
        private readonly Func<byte[], Task> _write = write;
        private readonly Dictionary<int, IIndexedDbTransaction> _transactions = [];
        private int _nextTransaction;

        /// <summary>The reply to a storage message; null for <see cref="NetworkMessageKind.StorageChanged"/>, which has none.</summary>
        public async Task<byte[]?> AnswerAsync(NetworkMessageKind kind, int id, ArraySegment<byte> payload)
        {
            if (kind == NetworkMessageKind.StorageChanged)
            {
                await PassOnAsync(payload).ConfigureAwait(false);
                return null;
            }

            using var reader = NetworkWire.Reader(payload);
            try
            {
                lock (server._lock)
                {
                    return Answer(kind, id, reader);
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or KeyNotFoundException or IOException or ArgumentException)
            {
                var status = exception switch
                {
                    KeyNotFoundException => StorageStatus.KeyNotFound,
                    IOException => StorageStatus.Io,
                    ArgumentException => StorageStatus.Argument,
                    _ => StorageStatus.InvalidOperation,
                };
                return NetworkWire.Message(NetworkMessageKind.Reply, id, w =>
                {
                    w.Write((byte)status);
                    w.Write(exception.Message);
                });
            }
        }

        /// <summary>The renderer is gone: its open transactions are undone, and it gets no more changes.</summary>
        public void Dispose()
        {
            lock (server._lock)
            {
                server._sessions.Remove(this);
                foreach (var transaction in _transactions.Values)
                {
                    try
                    {
                        transaction.Abort();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }

                _transactions.Clear();
            }
        }

        private async Task PassOnAsync(ArraySegment<byte> payload)
        {
            Session[] others;
            lock (server._lock)
            {
                others = [.. server._sessions.Where(s => s != this)];
            }

            var message = NetworkWire.Message(NetworkMessageKind.StorageChanged, 0, w => w.Write(payload.AsSpan()));
            foreach (var other in others)
            {
                try
                {
                    await other._write(message).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
                {
                    // That renderer is gone; its connection ends on its own loop.
                }
            }
        }

        private byte[] Answer(NetworkMessageKind kind, int id, BinaryReader reader)
        {
            switch (kind)
            {
                case NetworkMessageKind.StorageKeys:
                {
                    var keys = server.Storage.Open(reader.ReadString()).Keys;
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
                    var value = server.Storage.Open(reader.ReadString()).Get(reader.ReadString());
                    return Ok(id, w => w.WriteNullableString(value));
                }

                case NetworkMessageKind.StorageSet:
                {
                    var stored = server.Storage.Open(reader.ReadString()).Set(reader.ReadString(), reader.ReadString());
                    return Ok(id, w => w.Write(stored));
                }

                case NetworkMessageKind.StorageRemove:
                {
                    var removed = server.Storage.Open(reader.ReadString()).Remove(reader.ReadString());
                    return Ok(id, w => w.Write(removed));
                }

                case NetworkMessageKind.StorageClear:
                    server.Storage.Open(reader.ReadString()).Clear();
                    return Ok(id);
                case NetworkMessageKind.StorageUsage:
                {
                    var area = server.Storage.Open(reader.ReadString());
                    return Ok(id, w =>
                    {
                        w.Write(area.Quota);
                        w.Write(area.Usage);
                    });
                }

                case NetworkMessageKind.IndexedDbDatabases:
                {
                    var databases = server.IndexedDb.Open(reader.ReadString()).Databases;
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
                    var deleted = server.IndexedDb.Open(reader.ReadString()).Delete(reader.ReadString());
                    return Ok(id, w => w.Write(deleted));
                }

                case NetworkMessageKind.IndexedDbInfo:
                {
                    var database = server.IndexedDb.Open(reader.ReadString()).Open(reader.ReadString());
                    return Ok(id, w =>
                    {
                        w.Write(database.Version);
                        w.WriteStores(database.Stores);
                    });
                }

                case NetworkMessageKind.IndexedDbBegin:
                {
                    var database = server.IndexedDb.Open(reader.ReadString()).Open(reader.ReadString());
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
                    var entries = new KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>[reader.ReadInt32()];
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
                    for (var count = reader.ReadInt32(); count > 0; count--)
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

    private IStorageBackend Storage { get; } = storage;

    private IIndexedDbBackend IndexedDb { get; } = indexedDb;
}
