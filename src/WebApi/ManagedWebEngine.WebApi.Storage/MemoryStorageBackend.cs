namespace ManagedWebEngine.WebApi.Storage;

/// <summary>The <c>localStorage</c> of an engine in memory: gone when the backend is.</summary>
public sealed class MemoryStorageBackend(long quota = StorageQuota.DefaultBytes) : IStorageBackend
{
    private readonly Dictionary<string, MemoryStorageArea> _areas = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public IStorageArea Open(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_areas)
        {
            if (!_areas.TryGetValue(origin, out var area))
            {
                _areas[origin] = area = new MemoryStorageArea(origin, quota, [], null);
            }

            return area;
        }
    }
}

/// <summary>The items of one origin in memory; <c>changed</c> runs after every change, inside the area's lock.</summary>
internal sealed class MemoryStorageArea : IStorageArea
{
    private readonly List<string> _keys = [];
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly Action<IReadOnlyList<KeyValuePair<string, string>>>? _changed;
    private long _usage;

    public MemoryStorageArea(string origin, long quota, IEnumerable<KeyValuePair<string, string>> items,
        Action<IReadOnlyList<KeyValuePair<string, string>>>? changed)
    {
        Origin = origin;
        Quota = quota;
        _changed = changed;
        foreach (var (key, value) in items)
        {
            if (_values.TryAdd(key, value))
            {
                _keys.Add(key);
                _usage += StorageQuota.SizeOf(key, value);
            }
        }
    }

    public string Origin { get; }

    public long Quota { get; }

    public long Usage
    {
        get
        {
            lock (_values)
            {
                return _usage;
            }
        }
    }

    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_values)
            {
                return [.. _keys];
            }
        }
    }

    public string? Get(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_values)
        {
            return _values.GetValueOrDefault(key);
        }
    }

    public bool Set(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        lock (_values)
        {
            var old = _values.TryGetValue(key, out var existing) ? StorageQuota.SizeOf(key, existing) : 0;
            var usage = _usage - old + StorageQuota.SizeOf(key, value);
            if (usage > Quota)
            {
                return false;
            }

            if (existing is null)
            {
                _keys.Add(key);
            }
            else if (existing == value)
            {
                return true;
            }

            _values[key] = value;
            _usage = usage;
            Changed();
            return true;
        }
    }

    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_values)
        {
            if (!_values.Remove(key, out var value))
            {
                return false;
            }

            _keys.Remove(key);
            _usage -= StorageQuota.SizeOf(key, value);
            Changed();
            return true;
        }
    }

    public void Clear()
    {
        lock (_values)
        {
            if (_keys.Count == 0)
            {
                return;
            }

            _keys.Clear();
            _values.Clear();
            _usage = 0;
            Changed();
        }
    }

    private void Changed() => _changed?.Invoke([.. _keys.Select(k => new KeyValuePair<string, string>(k, _values[k]))]);
}
