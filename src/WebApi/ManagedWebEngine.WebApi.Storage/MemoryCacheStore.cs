namespace ManagedWebEngine.WebApi.Storage;

/// <summary>The cache store of the Cache API in memory: gone with the process. Safe for concurrent use (one lock).</summary>
public sealed class MemoryCacheStore : ICacheStore
{
    private readonly Dictionary<string, OriginCaches> _origins = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public IReadOnlyList<string> CacheNames(string origin) => Read(origin, caches => caches?.Names() ?? []);

    public bool HasCache(string origin, string cacheName) => Read(origin, caches => caches?.Find(cacheName) is not null);

    public void OpenCache(string origin, string cacheName) => Write(origin, caches => caches.Open(cacheName));

    public bool DeleteCache(string origin, string cacheName) => Write(origin, caches => caches.Remove(cacheName));

    public void Put(string origin, string cacheName, CachedResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        Write(origin, caches =>
        {
            caches.Open(cacheName).Put(response);
            return true;
        });
    }

    public CachedResponse? Match(string origin, string cacheName, string requestUrl) =>
        Read(origin, caches => caches?.Find(cacheName)?.Match(requestUrl));

    public bool Delete(string origin, string cacheName, string requestUrl) =>
        Write(origin, caches => caches.Find(cacheName)?.Delete(requestUrl) ?? false);

    public IReadOnlyList<string> Keys(string origin, string cacheName) =>
        Read(origin, caches => caches?.Find(cacheName)?.Keys() ?? []);

    private T Read<T>(string origin, Func<OriginCaches?, T> read)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            return read(_origins.GetValueOrDefault(origin));
        }
    }

    private T Write<T>(string origin, Func<OriginCaches, T> write)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            if (!_origins.TryGetValue(origin, out var caches))
            {
                _origins[origin] = caches = new OriginCaches();
            }

            return write(caches);
        }
    }

    private void Write(string origin, Action<OriginCaches> write) => Write(origin, caches =>
    {
        write(caches);
        return true;
    });
}
