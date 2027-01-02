namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// A cache with a fixed budget (#1617): at most <see cref="Capacity"/> entries and <see cref="MaxCost"/> in total of their
/// costs (the style engine's caches: the characters of the parsed texts). When an entry does not fit, the least recently
/// used ones go; an entry that costs more than <see cref="MaxEntryCost"/> is made every time and never kept. Not
/// thread-safe: the style engine runs on the page's engine thread (contracts.md 2.7).
/// </summary>
internal sealed class LruCache<TKey, TValue>(int capacity, long maxCost, int maxEntryCost) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value, int Cost)>> _entries = [];
    private readonly LinkedList<(TKey Key, TValue Value, int Cost)> _order = [];

    public int Capacity { get; } = capacity;

    public long MaxCost { get; } = maxCost;

    public int MaxEntryCost { get; } = maxEntryCost;

    public int Count => _entries.Count;

    /// <summary>The sum of the costs of the kept entries.</summary>
    public long Cost { get; private set; }

    /// <summary>The cached value of the key, made by <paramref name="create"/> on a miss.</summary>
    public TValue GetOrAdd<TState>(TKey key, int cost, TState state, Func<TKey, TState, TValue> create)
    {
        if (_entries.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Value;
        }

        var value = create(key, state);
        if (cost > MaxEntryCost)
        {
            return value;
        }

        while (_order.Last is { } last && (_entries.Count >= Capacity || Cost + cost > MaxCost))
        {
            _order.RemoveLast();
            _entries.Remove(last.Value.Key);
            Cost -= last.Value.Cost;
        }

        _entries[key] = _order.AddFirst((key, value, cost));
        Cost += cost;
        return value;
    }
}
