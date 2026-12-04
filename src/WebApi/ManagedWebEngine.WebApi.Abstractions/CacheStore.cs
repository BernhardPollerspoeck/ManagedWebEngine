namespace ManagedWebEngine.WebApi;

/// <summary>
/// The storage behind the Cache API (Service Workers, "CacheStorage" and "Cache"): per origin a list of named caches in the
/// order they were created, each a list of request URL and response pairs in the order they were put. Only GET requests
/// are stored, so an entry is keyed by its request URL (without fragment, as the engine passes it). Every member is safe
/// to call from several threads at once (service workers run on threads of their own). The origin is its serialization
/// (<c>https://example.com</c>, <c>http://127.0.0.1:8080</c>).
/// </summary>
public interface ICacheStore
{
    /// <summary>The names of the origin's caches, in the order they were created (<c>caches.keys()</c>).</summary>
    IReadOnlyList<string> CacheNames(string origin);

    /// <summary>True if the origin has a cache of this name (<c>caches.has()</c>).</summary>
    bool HasCache(string origin, string cacheName);

    /// <summary>Creates the origin's cache of this name if it does not exist yet (<c>caches.open()</c>).</summary>
    void OpenCache(string origin, string cacheName);

    /// <summary>Deletes the origin's cache of this name with its entries; false if there was none (<c>caches.delete()</c>).</summary>
    bool DeleteCache(string origin, string cacheName);

    /// <summary>
    /// Stores <paramref name="response"/> under its request URL in the cache (created if missing), replacing an entry of the
    /// same request URL; a new request URL goes to the end (<c>cache.put()</c>, <c>add()</c>, <c>addAll()</c>).
    /// </summary>
    void Put(string origin, string cacheName, CachedResponse response);

    /// <summary>The entry of the request URL, or null if the cache or the entry does not exist (<c>cache.match()</c>).</summary>
    CachedResponse? Match(string origin, string cacheName, string requestUrl);

    /// <summary>Deletes the entry of the request URL; false if there was none (<c>cache.delete()</c>).</summary>
    bool Delete(string origin, string cacheName, string requestUrl);

    /// <summary>The request URLs of the cache's entries in order; empty for a cache that does not exist (<c>cache.keys()</c>).</summary>
    IReadOnlyList<string> Keys(string origin, string cacheName);
}

/// <summary>
/// One entry of a cache: the request URL it is stored under, and the response: status, status text, the response URL
/// (after redirects; empty for a response a script built), the headers in order and the body.
/// </summary>
public sealed record CachedResponse(string RequestUrl, int Status, string StatusText, string ResponseUrl,
    IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body);
