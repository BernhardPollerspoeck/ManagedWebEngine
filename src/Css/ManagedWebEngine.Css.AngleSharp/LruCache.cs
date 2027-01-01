namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// A cache with a fixed number of entries: when it is full, the least recently used entry goes (#1617). Not thread-safe:
/// the style engine runs on the page's engine thread (contracts.md 2.7).
/// </summary>
internal sealed class LruCache<TKey, TValue>(int capacity) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _entries = new(capacity);
    private readonly LinkedList<(TKey Key, TValue Value)> _order = [];

    public int Capacity { get; } = capacity;

    public int Count => _entries.Count;

    /// <summary>The cached value of the key, made by <paramref name="create"/> on a miss.</summary>
    public TValue GetOrAdd<TState>(TKey key, TState state, Func<TKey, TState, TValue> create)
    {
        if (_entries.TryGetValue(key, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Value;
        }

        var value = create(key, state);
        if (_entries.Count >= Capacity && _order.Last is { } last)
        {
            _order.RemoveLast();
            _entries.Remove(last.Value.Key);
        }

        _entries[key] = _order.AddFirst((key, value));
        return value;
    }
}
