using System.Numerics;
using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// The entries of a Map or Set in insertion order, keyed by SameValueZero. A deleted entry leaves a hole, so a running
/// iterator (an index into the entries) sees entries added after it started and skips deleted ones; when holes pile up
/// the list is compacted and the live iterators' indices are moved with it.
/// </summary>
internal sealed class OrderedTable
{
    private static readonly object NullKey = new();
    private static readonly object Removed = new();

    private readonly Dictionary<object, int> _index = new(KeyComparer.Instance);
    private readonly List<WeakReference<CollectionIterator>> _iterators = [];
    private int _holes;

    /// <summary>The tracked iterators' count at which <see cref="Track"/> next drops the dead and finished ones.</summary>
    private int _pruneAt = 16;

    public List<object> Keys { get; } = [];

    public List<object> Values { get; } = [];

    public int Count => _index.Count;

    /// <summary>The key as the table stores it: -0 becomes +0 (Map.prototype.set and Set.prototype.add do that).</summary>
    public static object Normalize(object key) => key is double d && d == 0 ? 0.0 : key;

    public static bool IsRemoved(object key) => ReferenceEquals(key, Removed);

    public bool TryGet(object key, out object value)
    {
        if (_index.TryGetValue(key ?? NullKey, out var i))
        {
            value = Values[i];
            return true;
        }

        value = Undefined.Value;
        return false;
    }

    public bool Has(object key) => _index.ContainsKey(key ?? NullKey);

    public void Set(object key, object value)
    {
        key = Normalize(key);
        if (_index.TryGetValue(key ?? NullKey, out var i))
        {
            Values[i] = value;
            return;
        }

        _index[key ?? NullKey] = Keys.Count;
        Keys.Add(key!);
        Values.Add(value);
    }

    public bool Delete(object key)
    {
        if (!_index.Remove(key ?? NullKey, out var i))
        {
            return false;
        }

        Keys[i] = Removed;
        Values[i] = Undefined.Value;
        _holes++;
        if (_holes > 16 && _holes > Keys.Count / 2)
        {
            Compact();
        }

        return true;
    }

    public void Clear()
    {
        _index.Clear();
        for (var i = 0; i < Keys.Count; i++)
        {
            Keys[i] = Removed;
            Values[i] = Undefined.Value;
        }

        _holes = Keys.Count;
        Compact();
    }

    /// <summary>The iterators whose index a compaction moves (internal for the tests).</summary>
    internal int TrackedIterators => _iterators.Count;

    /// <summary>
    /// Tracks a new iterator. Collected and finished iterators are dropped whenever the list reached twice its size after
    /// the last pruning, so a table that is iterated often but seldom compacted keeps the list as small as its live iterators.
    /// </summary>
    public void Track(CollectionIterator iterator)
    {
        if (_iterators.Count >= _pruneAt)
        {
            Prune();
            _pruneAt = Math.Max(16, _iterators.Count * 2);
        }

        _iterators.Add(new WeakReference<CollectionIterator>(iterator));
    }

    private void Prune() =>
        _iterators.RemoveAll(reference => !reference.TryGetTarget(out var iterator) || !ReferenceEquals(iterator.Table, this));

    private void Compact()
    {
        // The new position of every old index: the number of live entries before it.
        var newIndex = new int[Keys.Count + 1];
        var live = 0;
        for (var i = 0; i < Keys.Count; i++)
        {
            newIndex[i] = live;
            if (!IsRemoved(Keys[i]))
            {
                Keys[live] = Keys[i];
                Values[live] = Values[i];
                _index[Keys[live] ?? NullKey] = live;
                live++;
            }
        }

        newIndex[Keys.Count] = live;
        Prune();
        foreach (var reference in _iterators)
        {
            if (reference.TryGetTarget(out var iterator) && iterator.Table is not null)
            {
                iterator.Index = newIndex[Math.Min(iterator.Index, Keys.Count)];
            }
        }

        Keys.RemoveRange(live, Keys.Count - live);
        Values.RemoveRange(live, Values.Count - live);
        _holes = 0;
    }

    /// <summary>SameValueZero on the engine's values (keys are normalized, so +0 and -0 are one key).</summary>
    private sealed class KeyComparer : IEqualityComparer<object>
    {
        public static readonly KeyComparer Instance = new();

        public new bool Equals(object? a, object? b) => (a, b) switch
        {
            (double x, double y) => x.Equals(y),
            (string x, string y) => x == y,
            (BigInteger x, BigInteger y) => x == y,
            (bool x, bool y) => x == y,
            _ => ReferenceEquals(a, b),
        };

        public int GetHashCode(object value) => value switch
        {
            double d => d.GetHashCode(),
            string s => s.GetHashCode(StringComparison.Ordinal),
            BigInteger n => n.GetHashCode(),
            bool b => b ? 1 : 2,
            _ => RuntimeHelpers.GetHashCode(value),
        };
    }
}

/// <summary>A Map, a Set or their prototype-less internal slot: [[MapData]] or [[SetData]].</summary>
internal sealed class JsCollection(JsObject? prototype, bool isMap) : JsObject(prototype)
{
    public OrderedTable Table { get; } = new();

    public bool IsMap { get; } = isMap;
}

/// <summary>A Map Iterator or Set Iterator: the table it walks (null when done), its index and its kind.</summary>
internal sealed class CollectionIterator : JsObject
{
    public CollectionIterator(JsObject prototype, OrderedTable table, string kind) : base(prototype)
    {
        Table = table;
        Kind = kind;
        Origin = prototype;
        table.Track(this);
    }

    public OrderedTable? Table;
    public int Index;

    public string Kind { get; }

    /// <summary>The prototype it was made with: a Map Iterator's next refuses a Set Iterator and the other way round.</summary>
    public JsObject Origin { get; }
}
