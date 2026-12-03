using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ManagedWebEngine.WebApi.Storage;

/// <summary>
/// The IndexedDB databases of an engine as append-only logs in <c>folder</c>: one subfolder per origin, one file per database
/// (<c>&lt;escaped name&gt;.idblog</c>, created by the first committed transaction). Every committed transaction appends one
/// block (its length, the first four bytes of their SHA-256 and its changes in a binary form) and flushes it to disk; a database is read by
/// replaying its blocks when it is first opened. A block cut short by a crash, or one whose checksum does not match, ends
/// the log there: the database is as after the last complete transaction. Deleting a database deletes its file. The log is
/// never compacted. The backend does not watch the folder: two backends on one folder do not see each other's changes.
/// </summary>
public sealed class FileIndexedDbBackend(string folder) : IIndexedDbBackend
{
    private const string Extension = ".idblog";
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
                _origins[origin] = databases = new IndexedDbOrigin(origin, new Logs(Path.Combine(Folder, Uri.EscapeDataString(origin))));
            }

            return databases;
        }
    }

    /// <summary>The log file of database <paramref name="name"/> of <paramref name="origin"/>.</summary>
    public string PathOf(string origin, string name) =>
        Path.Combine(Folder, Uri.EscapeDataString(origin), Uri.EscapeDataString(name) + Extension);

    private sealed class Logs(string folder) : IIndexedDbPersistence
    {
        public IEnumerable<string> Names() => Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*" + Extension).Select(f => Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(f))).ToArray()
            : [];

        public IReadOnlyList<IndexedDbChange> Read(string name)
        {
            var path = PathOf(name);
            var changes = new List<IndexedDbChange>();
            byte[] bytes;
            try
            {
                if (!File.Exists(path))
                {
                    return changes;
                }

                bytes = File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return changes;
            }

            var offset = 0;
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
                    var blockChanges = new List<IndexedDbChange>();
                    while (reader.BaseStream.Position < reader.BaseStream.Length)
                    {
                        blockChanges.Add(IndexedDbLogFormat.ReadChange(reader));
                    }

                    changes.AddRange(blockChanges);
                }
                catch (Exception e) when (e is EndOfStreamException or InvalidDataException or ArgumentException)
                {
                    break;
                }

                offset += 8 + length;
            }

            return changes;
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

        private static uint Checksum(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(bytes));

        private string PathOf(string name) => Path.Combine(folder, Uri.EscapeDataString(name) + Extension);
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
