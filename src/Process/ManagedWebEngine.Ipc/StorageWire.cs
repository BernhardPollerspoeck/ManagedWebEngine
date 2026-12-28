using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Ipc;

/// <summary>The first byte of a storage reply (#1565): ok, or the exception the backend threw, rethrown in the renderer.</summary>
internal enum StorageStatus : byte
{
    Ok = 0,
    InvalidOperation = 1,
    KeyNotFound = 2,
    Io = 3,
    Argument = 4,
}

/// <summary>A transaction's operation in an <see cref="NetworkMessageKind.IndexedDbOperation"/> (#1565), one per call of the contract.</summary>
internal enum IndexedDbOperation : byte
{
    Stores = 0,
    SetVersion = 1,
    CreateStore = 2,
    DeleteStore = 3,
    RenameStore = 4,
    CreateIndex = 5,
    DeleteIndex = 6,
    RenameIndex = 7,
    GenerateKey = 8,
    Put = 9,
    Delete = 10,
    Clear = 11,
    GetAll = 12,
    Count = 13,
    Next = 14,
    Commit = 15,
    Abort = 16,
}

/// <summary>The IndexedDB types on the network process's wire (#1565): keys, key ranges, key paths, schemas and records.</summary>
internal static class StorageWire
{
    public static void WriteKey(this BinaryWriter writer, IndexedDbKey key)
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
                writer.WriteBytes(key.Binary!);
                break;
            default:
                writer.Write(key.Array!.Count);
                foreach (var item in key.Array)
                {
                    writer.WriteKey(item);
                }

                break;
        }
    }

    public static IndexedDbKey ReadKey(this BinaryReader reader)
    {
        switch ((IndexedDbKeyType)reader.ReadByte())
        {
            case IndexedDbKeyType.Number:
                return IndexedDbKey.FromNumber(reader.ReadDouble());
            case IndexedDbKeyType.Date:
                return IndexedDbKey.FromDate(reader.ReadDouble());
            case IndexedDbKeyType.String:
                return IndexedDbKey.FromString(reader.ReadString());
            case IndexedDbKeyType.Binary:
                return IndexedDbKey.FromBinary(reader.ReadBytes());
            case IndexedDbKeyType.Array:
                var items = new IndexedDbKey[reader.ReadCount()];
                for (var i = 0; i < items.Length; i++)
                {
                    items[i] = reader.ReadKey();
                }

                return IndexedDbKey.FromArray(items);
            default:
                throw new InvalidDataException("An IndexedDB key of an unknown type.");
        }
    }

    public static void WriteNullableKey(this BinaryWriter writer, IndexedDbKey? key)
    {
        writer.Write(key is not null);
        if (key is not null)
        {
            writer.WriteKey(key);
        }
    }

    public static IndexedDbKey? ReadNullableKey(this BinaryReader reader) => reader.ReadBoolean() ? reader.ReadKey() : null;

    public static void WriteKeys(this BinaryWriter writer, IReadOnlyList<IndexedDbKey> keys)
    {
        writer.Write(keys.Count);
        foreach (var key in keys)
        {
            writer.WriteKey(key);
        }
    }

    public static IndexedDbKey[] ReadKeys(this BinaryReader reader)
    {
        var keys = new IndexedDbKey[reader.ReadCount()];
        for (var i = 0; i < keys.Length; i++)
        {
            keys[i] = reader.ReadKey();
        }

        return keys;
    }

    public static void WriteRange(this BinaryWriter writer, IndexedDbKeyRange? range)
    {
        writer.Write(range is not null);
        if (range is not null)
        {
            writer.WriteNullableKey(range.Lower);
            writer.WriteNullableKey(range.Upper);
            writer.Write(range.LowerOpen);
            writer.Write(range.UpperOpen);
        }
    }

    public static IndexedDbKeyRange? ReadRange(this BinaryReader reader) => reader.ReadBoolean()
        ? new IndexedDbKeyRange(reader.ReadNullableKey(), reader.ReadNullableKey(), reader.ReadBoolean(), reader.ReadBoolean())
        : null;

    public static void WriteKeyPath(this BinaryWriter writer, IndexedDbKeyPath? path)
    {
        writer.Write(path is not null);
        if (path is not null)
        {
            writer.Write(path.IsArray);
            writer.Write(path.Paths.Count);
            foreach (var item in path.Paths)
            {
                writer.Write(item);
            }
        }
    }

    public static IndexedDbKeyPath? ReadKeyPath(this BinaryReader reader)
    {
        if (!reader.ReadBoolean())
        {
            return null;
        }

        var isArray = reader.ReadBoolean();
        var paths = new string[reader.ReadCount()];
        for (var i = 0; i < paths.Length; i++)
        {
            paths[i] = reader.ReadString();
        }

        return new IndexedDbKeyPath(paths, isArray);
    }

    public static void WriteIndex(this BinaryWriter writer, IndexedDbIndexSchema index)
    {
        writer.Write(index.Name);
        writer.WriteKeyPath(index.KeyPath);
        writer.Write(index.Unique);
        writer.Write(index.MultiEntry);
    }

    public static IndexedDbIndexSchema ReadIndex(this BinaryReader reader) =>
        new(reader.ReadString(), reader.ReadKeyPath()!, reader.ReadBoolean(), reader.ReadBoolean());

    public static void WriteStores(this BinaryWriter writer, IReadOnlyList<IndexedDbStoreSchema> stores)
    {
        writer.Write(stores.Count);
        foreach (var store in stores)
        {
            writer.Write(store.Name);
            writer.WriteKeyPath(store.KeyPath);
            writer.Write(store.AutoIncrement);
            writer.Write(store.Indexes.Count);
            foreach (var index in store.Indexes)
            {
                writer.WriteIndex(index);
            }
        }
    }

    public static IndexedDbStoreSchema[] ReadStores(this BinaryReader reader)
    {
        var stores = new IndexedDbStoreSchema[reader.ReadCount()];
        for (var i = 0; i < stores.Length; i++)
        {
            var name = reader.ReadString();
            var keyPath = reader.ReadKeyPath();
            var autoIncrement = reader.ReadBoolean();
            var indexes = new IndexedDbIndexSchema[reader.ReadCount()];
            for (var j = 0; j < indexes.Length; j++)
            {
                indexes[j] = reader.ReadIndex();
            }

            stores[i] = new IndexedDbStoreSchema(name, keyPath, autoIncrement, indexes);
        }

        return stores;
    }

    public static void WriteRecord(this BinaryWriter writer, IndexedDbRecord record)
    {
        writer.WriteKey(record.Key);
        writer.WriteKey(record.PrimaryKey);
        writer.WriteBytes(record.Value);
    }

    public static IndexedDbRecord ReadRecord(this BinaryReader reader) => new(reader.ReadKey(), reader.ReadKey(), reader.ReadBytes());

    /// <summary>
    /// A count of items that follow: a renderer is not trusted, so a negative one, or one larger than the bytes left, ends the
    /// connection as damaged data instead of allocating for it.
    /// </summary>
    public static int ReadCount(this BinaryReader reader)
    {
        var count = reader.ReadInt32();
        return count >= 0 && count <= reader.BaseStream.Length - reader.BaseStream.Position
            ? count
            : throw new InvalidDataException("A storage message with an impossible count.");
    }
}
