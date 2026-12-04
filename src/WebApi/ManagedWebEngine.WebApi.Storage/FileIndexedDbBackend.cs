using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ManagedWebEngine.WebApi.Storage;

/// <summary>
/// The IndexedDB databases of an engine as append-only logs in <c>folder</c>: one subfolder per origin, one file per database,
/// both named by the SHA-256 of the origin or name in lower-case hex (so names that differ only in case, or hold characters
/// a file name may not, get files of their own on every file system; <see cref="PathOf"/>). A log starts with a header
/// (<c>IDB1</c>, the database's name) and is created by the first committed transaction. Every committed transaction
/// appends one block (its length, the first four bytes of the block's SHA-256 and its changes in a binary form) and flushes
/// it to disk; a database is read by replaying its blocks when it is first opened. A block cut short by a crash, one whose
/// checksum does not match, and one that does not fit the blocks before it end the log there: the file is cut back to the
/// last block that replayed, so the database is as after that transaction and later commits are appended after it.
/// Deleting a database deletes its file. The log is never compacted. The backend does not watch the folder: two backends on
/// one folder do not see each other's changes.
/// </summary>
public sealed class FileIndexedDbBackend(string folder) : IIndexedDbBackend
{
    private const string Extension = ".idblog";
    private static readonly byte[] Magic = "IDB1"u8.ToArray();
    private readonly Dictionary<string, IndexedDbOrigin> _origins = new(StringComparer.Ordinal);

    /// <summary>The folder of the logs.</summary>
    public string Folder { get; } = folder ?? throw new ArgumentNullException(nameof(folder));

    /// <inheritdoc/>
    public IIndexedDbOrigin Open(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_origins)
        {
            if (!_origins.TryGetValue(origin, out var databases))
            {
                _origins[origin] = databases = new IndexedDbOrigin(origin, new Logs(Path.Combine(Folder, FileName(origin))));
            }

            return databases;
        }
    }

    /// <summary>The log file of database <paramref name="name"/> of <paramref name="origin"/>.</summary>
    public string PathOf(string origin, string name) => Path.Combine(Folder, FileName(origin), FileName(name) + Extension);

    private static string FileName(string text) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    private sealed class Logs(string folder) : IIndexedDbPersistence
    {
        // Per database: where each block read by Read ends, so Keep can cut the log back.
        private readonly Dictionary<string, List<long>> _ends = new(StringComparer.Ordinal);

        public IEnumerable<string> Names()
        {
            if (!Directory.Exists(folder))
            {
                return [];
            }

            var names = new List<string>();
            foreach (var file in Directory.EnumerateFiles(folder, "*" + Extension))
            {
                try
                {
                    if (Header(File.ReadAllBytes(file), out _) is { } name && Path.GetFileName(file) == FileName(name) + Extension)
                    {
                        names.Add(name);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }

            return names;
        }

        public IReadOnlyList<IReadOnlyList<IndexedDbChange>> Read(string name)
        {
            var path = PathOf(name);
            var blocks = new List<IReadOnlyList<IndexedDbChange>>();
            var ends = _ends[name] = [];
            byte[] bytes;
            try
            {
                if (!File.Exists(path))
                {
                    return blocks;
                }

                bytes = File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return blocks;
            }

            if (Header(bytes, out var offset) != name)
            {
                // A damaged header (or another database's file): nothing in it can be trusted.
                Cut(path, 0);
                return blocks;
            }

            ends.Add(offset);
            while (offset + 8 <= bytes.Length)
            {
                var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
                var checksum = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
                if (length < 0 || offset + 8 + length > bytes.Length)
                {
                    break;
                }

                var block = bytes.AsMemory(offset + 8, length);
                if (Checksum(block.Span) != checksum)
                {
                    break;
                }

                try
                {
                    using var reader = new BinaryReader(new MemoryStream(block.ToArray()));
                    var changes = new List<IndexedDbChange>();
                    while (reader.BaseStream.Position < reader.BaseStream.Length)
                    {
                        changes.Add(IndexedDbLogFormat.ReadChange(reader));
                    }

                    blocks.Add(changes);
                }
                catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException)
                {
                    break;
                }

                offset += 8 + length;
                ends.Add(offset);
            }

            if (offset < bytes.Length)
            {
                // A block cut short or damaged: cut it off, so the next commit is not appended behind bytes no replay reads.
                Cut(path, offset);
            }

            return blocks;
        }

        public void Keep(string name, int blocks)
        {
            if (_ends.TryGetValue(name, out var ends) && blocks < ends.Count - 1)
            {
                Cut(PathOf(name), blocks == 0 ? 0 : ends[blocks]);
            }
        }

        public void Append(string name, IReadOnlyList<IndexedDbChange> changes)
        {
            var body = new MemoryStream();
            using (var writer = new BinaryWriter(body, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                foreach (var change in changes)
                {
                    IndexedDbLogFormat.WriteChange(writer, change);
                }
            }

            var bytes = body.ToArray();
            var header = new byte[8];
            BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), Checksum(bytes));
            Directory.CreateDirectory(folder);
            using var stream = new FileStream(PathOf(name), FileMode.Append, FileAccess.Write, FileShare.Read);
            if (stream.Length == 0)
            {
                var nameBytes = System.Text.Encoding.UTF8.GetBytes(name);
                var length = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(length, nameBytes.Length);
                stream.Write(Magic);
                stream.Write(length);
                stream.Write(nameBytes);
            }

            stream.Write(header);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        public void Delete(string name)
        {
            var path = PathOf(name);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        /// <summary>The database name of a log's header, and where its first block starts; null for a damaged header.</summary>
        private static string? Header(byte[] bytes, out int offset)
        {
            offset = 0;
            if (bytes.Length < 8 || !bytes.AsSpan(0, 4).SequenceEqual(Magic))
            {
                return null;
            }

            var length = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
            if (length < 0 || 8 + length > bytes.Length)
            {
                return null;
            }

            try
            {
                var name = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, 8, length);
                offset = 8 + length;
                return name;
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        private static void Cut(string path, long length)
        {
            if (length == 0)
            {
                File.Delete(path);
                return;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
            stream.SetLength(length);
            stream.Flush(flushToDisk: true);
        }

        private static uint Checksum(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(bytes));

        private string PathOf(string name) => Path.Combine(folder, FileName(name) + Extension);
    }
}

/// <summary>The binary form of the logged changes, keys and key paths.</summary>
internal static class IndexedDbLogFormat
{
    public static void WriteChange(BinaryWriter writer, IndexedDbChange change)
    {
        switch (change)
        {
            case SetVersionChange c:
                writer.Write((byte)1);
                writer.Write(c.Version);
                break;
            case CreateStoreChange c:
                writer.Write((byte)2);
                writer.Write(c.Name);
                WriteKeyPath(writer, c.KeyPath);
                writer.Write(c.AutoIncrement);
                break;
            case DeleteStoreChange c:
                writer.Write((byte)3);
                writer.Write(c.Name);
                break;
            case RenameStoreChange c:
                writer.Write((byte)4);
                writer.Write(c.Name);
                writer.Write(c.NewName);
                break;
            case CreateIndexChange c:
                writer.Write((byte)5);
                writer.Write(c.Store);
                writer.Write(c.Index.Name);
                WriteKeyPath(writer, c.Index.KeyPath);
                writer.Write(c.Index.Unique);
                writer.Write(c.Index.MultiEntry);
                writer.Write(c.Entries.Count);
                foreach (var (primary, keys) in c.Entries)
                {
                    WriteKey(writer, primary);
                    WriteKeys(writer, keys);
                }

                break;
            case DeleteIndexChange c:
                writer.Write((byte)6);
                writer.Write(c.Store);
                writer.Write(c.Name);
                break;
            case RenameIndexChange c:
                writer.Write((byte)7);
                writer.Write(c.Store);
                writer.Write(c.Name);
                writer.Write(c.NewName);
                break;
            case GenerateKeyChange c:
                writer.Write((byte)8);
                writer.Write(c.Store);
                break;
            case PutChange c:
                writer.Write((byte)9);
                writer.Write(c.Store);
                WriteKey(writer, c.Key);
                writer.Write(c.Value.Length);
                writer.Write(c.Value);
                writer.Write(c.IndexKeys.Count);
                foreach (var (index, keys) in c.IndexKeys)
                {
                    writer.Write(index);
                    WriteKeys(writer, keys);
                }

                break;
            case DeleteChange c:
                writer.Write((byte)10);
                writer.Write(c.Store);
                WriteOptionalKey(writer, c.Range.Lower);
                WriteOptionalKey(writer, c.Range.Upper);
                writer.Write(c.Range.LowerOpen);
                writer.Write(c.Range.UpperOpen);
                break;
            case ClearChange c:
                writer.Write((byte)11);
                writer.Write(c.Store);
                break;
            default:
                throw new ArgumentException($"Unknown change {change.GetType().Name}.", nameof(change));
        }
    }

    public static IndexedDbChange ReadChange(BinaryReader reader) => reader.ReadByte() switch
    {
        1 => new SetVersionChange(reader.ReadInt64()),
        2 => new CreateStoreChange(reader.ReadString(), ReadKeyPath(reader), reader.ReadBoolean()),
        3 => new DeleteStoreChange(reader.ReadString()),
        4 => new RenameStoreChange(reader.ReadString(), reader.ReadString()),
        5 => ReadCreateIndex(reader),
        6 => new DeleteIndexChange(reader.ReadString(), reader.ReadString()),
        7 => new RenameIndexChange(reader.ReadString(), reader.ReadString(), reader.ReadString()),
        8 => new GenerateKeyChange(reader.ReadString()),
        9 => ReadPut(reader),
        10 => new DeleteChange(reader.ReadString(),
            new IndexedDbKeyRange(ReadOptionalKey(reader), ReadOptionalKey(reader), reader.ReadBoolean(), reader.ReadBoolean())),
        11 => new ClearChange(reader.ReadString()),
        var kind => throw new InvalidDataException($"Unknown change {kind}."),
    };

    private static CreateIndexChange ReadCreateIndex(BinaryReader reader)
    {
        var store = reader.ReadString();
        var index = new IndexedDbIndexSchema(reader.ReadString(), ReadKeyPath(reader) ?? throw new InvalidDataException("An index without key path."),
            reader.ReadBoolean(), reader.ReadBoolean());
        var count = reader.ReadInt32();
        var entries = new List<KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>>(count);
        for (var i = 0; i < count; i++)
        {
            entries.Add(new(ReadKey(reader), ReadKeys(reader)));
        }

        return new CreateIndexChange(store, index, entries);
    }

    private static PutChange ReadPut(BinaryReader reader)
    {
        var store = reader.ReadString();
        var key = ReadKey(reader);
        var value = reader.ReadBytes(reader.ReadInt32());
        var count = reader.ReadInt32();
        var indexKeys = new Dictionary<string, IReadOnlyList<IndexedDbKey>>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            indexKeys[reader.ReadString()] = ReadKeys(reader);
        }

        return new PutChange(store, key, value, indexKeys);
    }

    private static void WriteKeyPath(BinaryWriter writer, IndexedDbKeyPath? keyPath)
    {
        writer.Write((byte)(keyPath is null ? 0 : keyPath.IsArray ? 2 : 1));
        if (keyPath is not null)
        {
            writer.Write(keyPath.Paths.Count);
            foreach (var path in keyPath.Paths)
            {
                writer.Write(path);
            }
        }
    }

    private static IndexedDbKeyPath? ReadKeyPath(BinaryReader reader)
    {
        var kind = reader.ReadByte();
        if (kind == 0)
        {
            return null;
        }

        var paths = new string[reader.ReadInt32()];
        for (var i = 0; i < paths.Length; i++)
        {
            paths[i] = reader.ReadString();
        }

        return new IndexedDbKeyPath(paths, kind == 2);
    }

    private static void WriteKeys(BinaryWriter writer, IReadOnlyList<IndexedDbKey> keys)
    {
        writer.Write(keys.Count);
        foreach (var key in keys)
        {
            WriteKey(writer, key);
        }
    }

    private static IndexedDbKey[] ReadKeys(BinaryReader reader)
    {
        var keys = new IndexedDbKey[reader.ReadInt32()];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = ReadKey(reader);
        }

        return keys;
    }

    private static void WriteOptionalKey(BinaryWriter writer, IndexedDbKey? key)
    {
        writer.Write(key is not null);
        if (key is not null)
        {
            WriteKey(writer, key);
        }
    }

    private static IndexedDbKey? ReadOptionalKey(BinaryReader reader) => reader.ReadBoolean() ? ReadKey(reader) : null;

    public static void WriteKey(BinaryWriter writer, IndexedDbKey key)
    {
        writer.Write((byte)key.Type);
        switch (key.Type)
        {
            case IndexedDbKeyType.Number:
            case IndexedDbKeyType.Date:
                writer.Write(key.Number);
                break;
            case IndexedDbKeyType.String:
                writer.Write(key.Text!);
                break;
            case IndexedDbKeyType.Binary:
                writer.Write(key.Binary!.Length);
                writer.Write(key.Binary);
                break;
            default:
                WriteKeys(writer, key.Array!);
                break;
        }
    }

    public static IndexedDbKey ReadKey(BinaryReader reader) => (IndexedDbKeyType)reader.ReadByte() switch
    {
        IndexedDbKeyType.Number => IndexedDbKey.FromNumber(reader.ReadDouble()),
        IndexedDbKeyType.Date => IndexedDbKey.FromDate(reader.ReadDouble()),
        IndexedDbKeyType.String => IndexedDbKey.FromString(reader.ReadString()),
        IndexedDbKeyType.Binary => IndexedDbKey.FromBinary(reader.ReadBytes(reader.ReadInt32())),
        IndexedDbKeyType.Array => IndexedDbKey.FromArray(ReadKeys(reader)),
        var type => throw new InvalidDataException($"Unknown key type {type}."),
    };
}
