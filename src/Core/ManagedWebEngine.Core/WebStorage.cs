using ManagedWebEngine.WebApi;

namespace ManagedWebEngine.Core;

/// <summary>
/// The web storage of an engine (#1195): the localStorage areas of <see cref="EngineServices.Storage"/>, and the pages whose
/// documents get the storage events of a change. Used on the engine thread only. With a <see cref="StorageRelay"/> (#1565) a
/// change of localStorage also goes to the engine's other renderers, and theirs come in here (<see cref="ChangedElsewhere"/>).
/// </summary>
internal sealed class WebStorage(IStorageBackend? backend, StorageRelay? relay = null)
{
    private readonly List<Page> _pages = [];

    public void Add(Page page) => _pages.Add(page);

    public void Remove(Page page) => _pages.Remove(page);

    /// <summary>The localStorage area of <paramref name="origin"/>; null without a backend.</summary>
    public IStorageArea? Local(string origin) => backend?.Open(origin);

    /// <summary>
    /// A script of <paramref name="source"/> changed an area of <paramref name="origin"/>: every other document of that
    /// origin that sees the area (localStorage: in every page of the engine; sessionStorage: in the same page) gets a storage
    /// event.
    /// </summary>
    public void Changed(ScriptRunner source, Page page, bool session, string origin, string? key, string? oldValue, string? newValue,
        string url)
    {
        Fire(source, session ? [page] : [.. _pages], session, origin, key, oldValue, newValue, url);
        if (!session)
        {
            relay?.Post(origin, key, oldValue, newValue, url);
        }
    }

    /// <summary>A change of localStorage in another renderer (#1565): every document of that origin here gets a storage event.</summary>
    public void ChangedElsewhere(string origin, string? key, string? oldValue, string? newValue, string url) =>
        Fire(null, [.. _pages], false, origin, key, oldValue, newValue, url);

    private static void Fire(ScriptRunner? source, Page[] pages, bool session, string origin, string? key, string? oldValue,
        string? newValue, string url)
    {
        foreach (var target in pages)
        {
            foreach (var context in target.Top.Descendants())
            {
                if (context.Scripts is { } runner && runner != source && runner.StorageOrigin == origin)
                {
                    _ = runner.QueueStorageEvent(session, key, oldValue, newValue, url);
                }
            }
        }
    }
}

/// <summary>The sessionStorage items of one origin in one page: in memory, with the default quota.</summary>
internal sealed class SessionStorageArea(string origin) : IStorageArea
{
    private readonly List<string> _keys = [];
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public string Origin { get; } = origin;

    public long Quota => StorageQuota.DefaultBytes;

    public long Usage { get; private set; }

    public IReadOnlyList<string> Keys => _keys;

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public bool Set(string key, string value)
    {
        var existing = _values.GetValueOrDefault(key);
        var usage = Usage - (existing is null ? 0 : StorageQuota.SizeOf(key, existing)) + StorageQuota.SizeOf(key, value);
        if (usage > Quota)
        {
            return false;
        }

        if (existing is null)
        {
            _keys.Add(key);
        }

        _values[key] = value;
        Usage = usage;
        return true;
    }

    public bool Remove(string key)
    {
        if (!_values.Remove(key, out var value))
        {
            return false;
        }

        _keys.Remove(key);
        Usage -= StorageQuota.SizeOf(key, value);
        return true;
    }

    public void Clear()
    {
        _keys.Clear();
        _values.Clear();
        Usage = 0;
    }
}
