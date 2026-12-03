namespace ManagedWebEngine.WebApi.Storage;

/// <summary>The caches of one origin in creation order, each with its entries in the order they were put; not thread-safe.</summary>
internal sealed class OriginCaches
{
    public List<NamedCache> Caches { get; init; } = [];

    public IReadOnlyList<string> Names() => Caches.Select(c => c.Name).ToArray();

    public NamedCache? Find(string name) => Caches.Find(c => c.Name == name);

    public NamedCache Open(string name)
    {
        var cache = Find(name);
        if (cache is null)
        {
            cache = new NamedCache { Name = name };
            Caches.Add(cache);
        }

        return cache;
    }

    public bool Remove(string name) => Caches.RemoveAll(c => c.Name == name) > 0;
}

/// <summary>A named cache: its entries in the order they were put.</summary>
internal sealed class NamedCache
{
    public required string Name { get; init; }

    public List<CachedResponse> Entries { get; init; } = [];

    public void Put(CachedResponse response)
    {
        var index = Entries.FindIndex(e => e.RequestUrl == response.RequestUrl);
        if (index >= 0)
        {
            // A replaced entry keeps no place of its own: it goes to the end, as a new one (Cache API, "put" removes the old entry).
            Entries.RemoveAt(index);
        }

        Entries.Add(response);
    }

    public CachedResponse? Match(string requestUrl) => Entries.Find(e => e.RequestUrl == requestUrl);

    public bool Delete(string requestUrl) => Entries.RemoveAll(e => e.RequestUrl == requestUrl) > 0;

    public IReadOnlyList<string> Keys() => Entries.Select(e => e.RequestUrl).ToArray();
}
