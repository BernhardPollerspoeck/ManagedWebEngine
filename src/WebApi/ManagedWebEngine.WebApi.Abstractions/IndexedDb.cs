using System.Text;

namespace ManagedWebEngine.WebApi;

/// <summary>
/// Where an engine keeps the IndexedDB databases of its pages (#1196): one <see cref="IIndexedDbOrigin"/> per origin, which the
/// host picks (in memory, a folder, or its own persistence). Every page of the engine with the same origin shares the
/// databases. Used on the engine thread; an implementation shared by several engines must be safe for concurrent use.
/// </summary>
public interface IIndexedDbBackend
{
    /// <summary>The databases of <paramref name="origin"/>, the serialized origin as for <see cref="IStorageBackend.Open"/>.</summary>
    IIndexedDbOrigin Open(string origin);
}

/// <summary>The databases of one origin, by name.</summary>
public interface IIndexedDbOrigin
{
    /// <summary>The origin, as passed to <see cref="IIndexedDbBackend.Open"/>.</summary>
    string Origin { get; }

    /// <summary>The names and versions of the databases that exist (version above 0), ordered by name.</summary>
    IReadOnlyList<IndexedDbDatabaseInfo> Databases { get; }

    /// <summary>
    /// The database <paramref name="name"/>; a database that does not exist yet comes back with version 0 and no object
    /// stores, and exists once a version change transaction that sets its version commits.
    /// </summary>
    IIndexedDbDatabase Open(string name);

    /// <summary>Deletes the database <paramref name="name"/> and everything in it; false if it did not exist.</summary>
    bool Delete(string name);
}

/// <summary>The name and version of an existing database.</summary>
public sealed record IndexedDbDatabaseInfo(string Name, long Version);

/// <summary>
/// One database: its committed version and schema, and its transactions. The engine schedules the transactions (only one
/// at a time writes to an object store, a version change transaction runs alone); the backend applies their operations in
/// order and keeps them only when they commit.
/// </summary>
public interface IIndexedDbDatabase
{
    string Name { get; }

    /// <summary>The version; 0 for a database that does not exist yet.</summary>
    long Version { get; }

    /// <summary>The object stores with their indexes, ordered by name.</summary>
    IReadOnlyList<IndexedDbStoreSchema> Stores { get; }

    /// <summary>
    /// Starts a transaction. <paramref name="versionChange"/>: it may change the version and the schema (and sees every object
    /// store). The transaction's changes are visible to itself at once, to others once it commits. A backend shared by several
    /// engines (the network process's, #1565) may make Begin wait while another engine has a transaction open on the database,
    /// and throw <see cref="IOException"/> when that does not end in time: the engine then fails the transaction. An engine
    /// aborts the transactions a realm leaves open when it ends.
    /// </summary>
    IIndexedDbTransaction Begin(bool versionChange);
}

/// <summary>
/// The operations of one transaction. Every operation throws <see cref="InvalidOperationException"/> after
/// <see cref="Commit"/> or <see cref="Abort"/>, and <see cref="KeyNotFoundException"/> for an object store or index that
/// does not exist. Values are the structured clone's bytes, opaque to the backend.
/// </summary>
public interface IIndexedDbTransaction
{
    /// <summary>The schema as the transaction sees it (its own schema changes included).</summary>
    IReadOnlyList<IndexedDbStoreSchema> Stores { get; }

    /// <summary>Version change only: the new version.</summary>
    void SetVersion(long version);

    /// <summary>Version change only: a new, empty object store (its key generator starts at 1).</summary>
    void CreateStore(string name, IndexedDbKeyPath? keyPath, bool autoIncrement);

    void DeleteStore(string name);

    void RenameStore(string name, string newName);

    /// <summary>
    /// Version change only: a new index of <paramref name="store"/>, filled with <paramref name="entries"/> (the index keys of
    /// each record by primary key, computed by the engine from the values). False, and nothing changes, if the index is unique
    /// and two records share a key.
    /// </summary>
    bool CreateIndex(string store, IndexedDbIndexSchema index, IReadOnlyList<KeyValuePair<IndexedDbKey, IReadOnlyList<IndexedDbKey>>> entries);

    void DeleteIndex(string store, string name);

    void RenameIndex(string store, string name, string newName);

    /// <summary>
    /// The next key of the store's key generator (and advances it); null if the store has none or the generator passed
    /// 2^53 (a ConstraintError for the engine).
    /// </summary>
    IndexedDbKey? GenerateKey(string store);

    /// <summary>
    /// Stores <paramref name="value"/> under <paramref name="key"/> with the index keys of the value per index name
    /// (several for a multiEntry index, none if the value has no key there). A number key at or above the key generator's
    /// current number moves it past the key.
    /// </summary>
    IndexedDbPutResult Put(string store, IndexedDbKey key, byte[] value, IReadOnlyDictionary<string, IReadOnlyList<IndexedDbKey>> indexKeys,
        bool noOverwrite);

    /// <summary>Removes the records whose key is in <paramref name="range"/>; returns how many.</summary>
    int Delete(string store, IndexedDbKeyRange range);

    void Clear(string store);

    /// <summary>
    /// The records of the store (<paramref name="index"/> null) or of an index whose key is in <paramref name="range"/>
    /// (null: all), in <paramref name="direction"/>, at most <paramref name="count"/> (0: all).
    /// </summary>
    IReadOnlyList<IndexedDbRecord> GetAll(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, int count);

    /// <summary>How many records of the store or index have a key in <paramref name="range"/> (null: all).</summary>
    int Count(string store, string? index, IndexedDbKeyRange? range);

    /// <summary>
    /// A cursor step: the first record of the store or index in <paramref name="direction"/> with a key in
    /// <paramref name="range"/> that comes after the position <paramref name="key"/> / <paramref name="primaryKey"/> (null
    /// key: the first record at all). With a <paramref name="target"/> (continue(key)) the record's key must also be at or
    /// beyond it, with a <paramref name="targetPrimaryKey"/> (continuePrimaryKey) so must the pair. The unique directions
    /// skip records whose key equals the position's; for prevunique the record of a key is its first one in primary key
    /// order.
    /// </summary>
    IndexedDbRecord? Next(string store, string? index, IndexedDbKeyRange? range, IndexedDbDirection direction, IndexedDbKey? key,
        IndexedDbKey? primaryKey, IndexedDbKey? target, IndexedDbKey? targetPrimaryKey);

    /// <summary>
    /// Keeps the changes (a backend with persistence writes them now). If they cannot be kept (an <see cref="IOException"/>,
    /// for example a full disk), the transaction is undone as by <see cref="Abort"/> and the exception propagates.
    /// </summary>
    void Commit();

    /// <summary>Undoes every change of the transaction, the key generators and the schema included.</summary>
    void Abort();
}

/// <summary>A record: its key in the store or index, its primary key (the same for a store) and its value.</summary>
public sealed record IndexedDbRecord(IndexedDbKey Key, IndexedDbKey PrimaryKey, byte[] Value);

/// <summary>The outcome of <see cref="IIndexedDbTransaction.Put"/>.</summary>
public enum IndexedDbPutResult
{
    Stored,

    /// <summary>noOverwrite and the key exists already.</summary>
    KeyExists,

    /// <summary>A unique index has the value's key already for another record.</summary>
    IndexConstraint,
}

/// <summary>The direction of a cursor.</summary>
public enum IndexedDbDirection
{
    Next,
    NextUnique,
    Prev,
    PrevUnique,
}

/// <summary>An object store's schema: name, key path (null: out-of-line keys), key generator and indexes ordered by name.</summary>
public sealed record IndexedDbStoreSchema(string Name, IndexedDbKeyPath? KeyPath, bool AutoIncrement, IReadOnlyList<IndexedDbIndexSchema> Indexes);

/// <summary>An index's schema.</summary>
public sealed record IndexedDbIndexSchema(string Name, IndexedDbKeyPath KeyPath, bool Unique, bool MultiEntry);

/// <summary>
/// A key path: one string (<c>"a.b"</c>, the empty string for the value itself) or a sequence of them
/// (<see cref="IsArray"/>).
/// </summary>
public sealed record IndexedDbKeyPath(IReadOnlyList<string> Paths, bool IsArray)
{
    public static IndexedDbKeyPath Of(string path) => new([path], false);

    public bool Equals(IndexedDbKeyPath? other) => other is not null && IsArray == other.IsArray && Paths.SequenceEqual(other.Paths);

    public override int GetHashCode() => HashCode.Combine(IsArray, Paths.Count);
}

/// <summary>The type of a key, in the order keys of different types compare (IndexedDB 3.0, "compare two keys").</summary>
public enum IndexedDbKeyType
{
    Number,
    Date,
    String,
    Binary,
    Array,
}

/// <summary>
/// An IndexedDB key: a number (not NaN), a date (its time value), a string, binary data or an array of keys. Keys compare as
/// the IndexedDB specification says: by type (array, binary, string, date, number from highest to lowest), then numbers and
/// dates by value, strings by UTF-16 code unit, binary by byte, arrays element by element and then by length.
/// </summary>
public sealed class IndexedDbKey : IComparable<IndexedDbKey>, IEquatable<IndexedDbKey>
{
    private IndexedDbKey(IndexedDbKeyType type, double number, string? text, byte[]? binary, IReadOnlyList<IndexedDbKey>? array)
    {
        Type = type;
        Number = number;
        Text = text;
        Binary = binary;
        Array = array;
    }

    public IndexedDbKeyType Type { get; }

    /// <summary>The number, or the date's time value.</summary>
    public double Number { get; }

    public string? Text { get; }

    public byte[]? Binary { get; }

    public IReadOnlyList<IndexedDbKey>? Array { get; }

    public static IndexedDbKey FromNumber(double value) => double.IsNaN(value)
        ? throw new ArgumentException("NaN is no key.", nameof(value))
        : new(IndexedDbKeyType.Number, value, null, null, null);

    public static IndexedDbKey FromDate(double time) => double.IsNaN(time)
        ? throw new ArgumentException("An invalid date is no key.", nameof(time))
        : new(IndexedDbKeyType.Date, time, null, null, null);

    public static IndexedDbKey FromString(string value) => new(IndexedDbKeyType.String, 0, value ?? throw new ArgumentNullException(nameof(value)), null, null);

    public static IndexedDbKey FromBinary(byte[] value) => new(IndexedDbKeyType.Binary, 0, null, [.. value], null);

    public static IndexedDbKey FromArray(IReadOnlyList<IndexedDbKey> items) => new(IndexedDbKeyType.Array, 0, null, null, [.. items]);

    /// <summary>Compares two keys: negative if <paramref name="a"/> sorts first, 0 if they are equal.</summary>
    public static int Compare(IndexedDbKey a, IndexedDbKey b)
    {
        if (a.Type != b.Type)
        {
            return a.Type < b.Type ? -1 : 1;
        }

        switch (a.Type)
        {
            case IndexedDbKeyType.Number:
            case IndexedDbKeyType.Date:
                return a.Number.CompareTo(b.Number);
            case IndexedDbKeyType.String:
                return Math.Sign(string.CompareOrdinal(a.Text, b.Text));
            case IndexedDbKeyType.Binary:
                return Math.Sign(a.Binary.AsSpan().SequenceCompareTo(b.Binary));
            default:
                var length = Math.Min(a.Array!.Count, b.Array!.Count);
                for (var i = 0; i < length; i++)
                {
                    var c = Compare(a.Array[i], b.Array[i]);
                    if (c != 0)
                    {
                        return c;
                    }
                }

                return a.Array.Count.CompareTo(b.Array.Count);
        }
    }

    public int CompareTo(IndexedDbKey? other) => other is null ? 1 : Compare(this, other);

    public bool Equals(IndexedDbKey? other) => other is not null && Compare(this, other) == 0;

    public override bool Equals(object? obj) => obj is IndexedDbKey key && Equals(key);

    public override int GetHashCode() => Type switch
    {
        IndexedDbKeyType.Number or IndexedDbKeyType.Date => HashCode.Combine(Type, Number == 0 ? 0 : Number),
        IndexedDbKeyType.String => HashCode.Combine(Type, string.GetHashCode(Text, StringComparison.Ordinal)),
        IndexedDbKeyType.Binary => HashCode.Combine(Type, Binary!.Length),
        _ => HashCode.Combine(Type, Array!.Count),
    };

    public override string ToString()
    {
        var text = new StringBuilder();
        Append(text);
        return text.ToString();
    }

    private void Append(StringBuilder text)
    {
        switch (Type)
        {
            case IndexedDbKeyType.Number:
                text.Append(Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case IndexedDbKeyType.Date:
                text.Append("Date(").Append(Number.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(')');
                break;
            case IndexedDbKeyType.String:
                text.Append('"').Append(Text).Append('"');
                break;
            case IndexedDbKeyType.Binary:
                text.Append("0x").Append(Convert.ToHexString(Binary!));
                break;
            default:
                text.Append('[');
                for (var i = 0; i < Array!.Count; i++)
                {
                    if (i > 0)
                    {
                        text.Append(',');
                    }

                    Array[i].Append(text);
                }

                text.Append(']');
                break;
        }
    }
}

/// <summary>A key range: a lower and an upper bound (null: unbounded), each open or closed.</summary>
public sealed record IndexedDbKeyRange(IndexedDbKey? Lower, IndexedDbKey? Upper, bool LowerOpen, bool UpperOpen)
{
    /// <summary>The range of exactly <paramref name="key"/>.</summary>
    public static IndexedDbKeyRange Only(IndexedDbKey key) => new(key, key, false, false);

    /// <summary>Whether <paramref name="key"/> is in the range.</summary>
    public bool Includes(IndexedDbKey key)
    {
        if (Lower is not null)
        {
            var c = IndexedDbKey.Compare(Lower, key);
            if (c > 0 || (c == 0 && LowerOpen))
            {
                return false;
            }
        }

        if (Upper is not null)
        {
            var c = IndexedDbKey.Compare(Upper, key);
            if (c < 0 || (c == 0 && UpperOpen))
            {
                return false;
            }
        }

        return true;
    }
}
