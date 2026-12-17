using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cache;

/// <summary>
/// <see cref="IHttpCache"/> in memory (design section 9.7): one response per URL and partition, bodies as byte arrays, at most
/// <see cref="MaxBytes"/> in total; when a new response does not fit, the least recently used ones go. A private cache:
/// <c>private</c> responses are stored, <c>s-maxage</c> is ignored. One instance is shared by all pages of an engine.
/// </summary>
public sealed class MemoryHttpCache : IHttpCache
{
    /// <summary>The size limit when none is given: 50 MB.</summary>
    public const long DefaultMaxBytes = 50L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _byKey = [];
    private readonly LinkedList<Entry> _recency = []; // most recently used first
    private readonly TimeProvider _clock;
    private long _bytes;

    public MemoryHttpCache(long maxBytes = DefaultMaxBytes, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        MaxBytes = maxBytes;
        _clock = clock ?? TimeProvider.System;
    }

    public long MaxBytes { get; }

    /// <summary>The bytes of all stored responses (bodies plus header text).</summary>
    public long SizeInBytes
    {
        get
        {
            lock (_lock)
            {
                return _bytes;
            }
        }
    }

    public CachedResponse? Lookup(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directives = CacheRules.Directives.Parse(request.Headers.Get("Cache-Control"));
        if (request.Method != "GET" || directives.NoStore)
        {
            return null;
        }

        lock (_lock)
        {
            if (!_byKey.TryGetValue(CacheRules.Key(request), out var node) || !CacheRules.VaryMatches(node.Value.Vary, request.Headers))
            {
                return null;
            }

            _recency.Remove(node);
            _recency.AddFirst(node);
            var entry = node.Value;
            var now = _clock.GetUtcNow();
            var age = entry.InitialAge + (now > entry.ResponseTime ? now - entry.ResponseTime : TimeSpan.Zero);
            return entry.Response with { IsFresh = CacheRules.IsFresh(entry.Response.Headers, age, entry.Lifetime, directives) };
        }
    }

    public bool Store(HttpRequest request, HttpResponse response, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(body);
        var key = CacheRules.Key(request);
        var entry = CacheRules.Storable(request, response) ? Entry.Create(key, request, response, body, _clock.GetUtcNow()) : null;
        lock (_lock)
        {
            Remove(key);
            if (entry is null || entry.Size > MaxBytes)
            {
                return false;
            }

            while (_bytes + entry.Size > MaxBytes && _recency.Last is { } oldest)
            {
                Remove(oldest.Value.Key);
            }

            _byKey[key] = _recency.AddFirst(entry);
            _bytes += entry.Size;
            return true;
        }
    }

    public void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(requestHeaders);
        CacheRules.AddConditionalHeaders(stored, requestHeaders);
    }

    public CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(notModified);
        var headers = CacheRules.Freshened(stored.Headers, notModified.Headers);
        var updated = new HttpResponse
        {
            Url = notModified.Url,
            Status = stored.Status,
            StatusText = stored.StatusText,
            Headers = headers,
            Protocol = notModified.Protocol,
            Body = Stream.Null,
        };
        Store(request, updated, stored.Body);
        return new CachedResponse(stored.Url, stored.Status, stored.StatusText, headers, stored.Body) { IsFresh = true };
    }

    public void Clear(string? site = null)
    {
        lock (_lock)
        {
            foreach (var entry in _recency.Where(e => site is null || CacheRules.OfSite(site, e.Response.Url, e.TopLevelSite)).ToList())
            {
                Remove(entry.Key);
            }
        }
    }

    private void Remove(string key)
    {
        if (_byKey.Remove(key, out var node))
        {
            _recency.Remove(node);
            _bytes -= node.Value.Size;
        }
    }

    private sealed record Entry(string Key, CachedResponse Response, string? TopLevelSite, (string Name, string? Value)[] Vary, long Size,
        TimeSpan Lifetime, TimeSpan InitialAge, DateTimeOffset ResponseTime)
    {
        public static Entry Create(string key, HttpRequest request, HttpResponse response, byte[] body, DateTimeOffset now)
        {
            var headers = CacheRules.Copy(response.Headers);
            var (lifetime, initialAge) = CacheRules.Freshness(headers, now);
            return new Entry(key, new CachedResponse(request.Url, response.Status, response.StatusText, headers, body), request.TopLevelSite,
                CacheRules.Vary(headers, request.Headers), CacheRules.Size(body.LongLength, headers), lifetime, initialAge, now);
        }
    }
}
