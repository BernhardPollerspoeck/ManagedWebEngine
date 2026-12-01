using System.Globalization;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cache;

/// <summary>
/// <see cref="IHttpCache"/> in memory (design section 9.7): one response per URL, bodies as byte arrays, at most
/// <see cref="MaxBytes"/> in total; when a new response does not fit, the least recently used ones go. A private cache:
/// <c>private</c> responses are stored, <c>s-maxage</c> is ignored. One instance is shared by all pages of an engine.
/// </summary>
public sealed class MemoryHttpCache : IHttpCache
{
    /// <summary>The size limit when none is given: 50 MB.</summary>
    public const long DefaultMaxBytes = 50L * 1024 * 1024;

    private static readonly HashSet<int> StorableStatuses = [200, 203, 204, 300, 301, 404, 410];

    // Not taken over from a 304 (RFC 9111 section 3.2).
    private static readonly string[] KeptOnFreshen = ["Content-Length", "Content-Encoding", "Transfer-Encoding", "Content-Range"];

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
        var directives = Directives.Parse(request.Headers.Get("Cache-Control"));
        if (request.Method != "GET" || directives.NoStore)
        {
            return null;
        }

        lock (_lock)
        {
            if (!_byKey.TryGetValue(Key(request.Url), out var node) || !node.Value.VaryMatches(request.Headers))
            {
                return null;
            }

            _recency.Remove(node);
            _recency.AddFirst(node);
            var entry = node.Value;
            var age = entry.CurrentAge(_clock.GetUtcNow());
            // A request's max-age=0 always revalidates (what a reload sends), even at age zero.
            var fresh = !entry.Directives.NoCache && !directives.NoCache && age < entry.FreshnessLifetime &&
                (directives.MaxAge is not { } maxAge || (maxAge > 0 && age <= TimeSpan.FromSeconds(maxAge)));
            return entry.Response with { IsFresh = fresh };
        }
    }

    public bool Store(HttpRequest request, HttpResponse response, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(body);
        var key = Key(request.Url);
        var entry = Storable(request, response) ? Entry.Create(request, response, body, _clock.GetUtcNow()) : null;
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
        if (stored.Headers.Get("ETag") is { } etag)
        {
            requestHeaders.Add("If-None-Match", etag);
        }

        if (stored.Headers.Get("Last-Modified") is { } lastModified)
        {
            requestHeaders.Add("If-Modified-Since", lastModified);
        }
    }

    public CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(notModified);
        var replaced = notModified.Headers.All.Select(h => h.Key)
            .Where(name => !KeptOnFreshen.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var headers = new HeaderList();
        foreach (var (name, value) in stored.Headers.All.Where(h => !replaced.Contains(h.Key)))
        {
            headers.Add(name, value);
        }

        foreach (var (name, value) in notModified.Headers.All.Where(h => replaced.Contains(h.Key)))
        {
            headers.Add(name, value);
        }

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

    private static bool Storable(HttpRequest request, HttpResponse response)
    {
        if (request.Method != "GET" || !StorableStatuses.Contains(response.Status) ||
            Directives.Parse(request.Headers.Get("Cache-Control")).NoStore)
        {
            return false;
        }

        var directives = Directives.Parse(response.Headers.Get("Cache-Control"));
        if (directives.NoStore || response.Headers.Get("Vary")?.Split(',').Any(name => name.Trim() == "*") == true)
        {
            return false;
        }

        // A response that is never fresh and cannot be revalidated would only take room.
        return directives.MaxAge is not null || response.Headers.Get("Expires") is not null ||
            response.Headers.Get("ETag") is not null || response.Headers.Get("Last-Modified") is not null;
    }

    private void Remove(string key)
    {
        if (_byKey.Remove(key, out var node))
        {
            _recency.Remove(node);
            _bytes -= node.Value.Size;
        }
    }

    private static string Key(Url url)
    {
        var href = url.Href;
        var hash = href.IndexOf('#');
        return hash < 0 ? href : href[..hash];
    }

    internal static DateTimeOffset? ParseHttpDate(string? value) =>
        value is not null && DateTimeOffset.TryParseExact(value.Trim(), ["r", "dddd, dd-MMM-yy HH:mm:ss 'GMT'", "ddd MMM d HH:mm:ss yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;

    private sealed class Entry
    {
        private Entry(string key, CachedResponse response, Directives directives, (string Name, string? Value)[] vary, long size)
        {
            Key = key;
            Response = response;
            Directives = directives;
            Vary = vary;
            Size = size;
        }

        public string Key { get; }

        public CachedResponse Response { get; }

        public Directives Directives { get; }

        public (string Name, string? Value)[] Vary { get; }

        public long Size { get; }

        public TimeSpan FreshnessLifetime { get; private init; }

        /// <summary>The age when the response arrived (RFC 9111 section 4.2.3, the response delay counted as zero).</summary>
        private TimeSpan InitialAge { get; init; }

        private DateTimeOffset ResponseTime { get; init; }

        public static Entry Create(HttpRequest request, HttpResponse response, byte[] body, DateTimeOffset now)
        {
            var headers = new HeaderList();
            foreach (var (name, value) in response.Headers.All)
            {
                headers.Add(name, value);
            }

            var directives = Directives.Parse(headers.Get("Cache-Control"));
            var vary = (headers.Get("Vary") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(name => (name, request.Headers.Get(name)))
                .ToArray();
            var size = body.LongLength + headers.All.Sum(h => (long)(h.Key.Length + h.Value.Length) * sizeof(char));
            var date = ParseHttpDate(headers.Get("Date")) ?? now;
            var apparentAge = date < now ? now - date : TimeSpan.Zero;
            var ageValue = long.TryParse(headers.Get("Age"), NumberStyles.None, CultureInfo.InvariantCulture, out var age)
                ? TimeSpan.FromSeconds(age)
                : TimeSpan.Zero;
            return new Entry(Key(request.Url), new CachedResponse(request.Url, response.Status, response.StatusText, headers, body),
                directives, vary, size)
            {
                FreshnessLifetime = Lifetime(headers, directives, date),
                InitialAge = apparentAge > ageValue ? apparentAge : ageValue,
                ResponseTime = now,
            };
        }

        public TimeSpan CurrentAge(DateTimeOffset now) => InitialAge + (now > ResponseTime ? now - ResponseTime : TimeSpan.Zero);

        public bool VaryMatches(HeaderList requestHeaders) =>
            Vary.All(v => string.Equals(v.Value?.Trim(), requestHeaders.Get(v.Name)?.Trim(), StringComparison.Ordinal));

        /// <summary>RFC 9111 section 4.2.1, plus the heuristic of section 4.2.2: 10 % of the time since Last-Modified.</summary>
        private static TimeSpan Lifetime(HeaderList headers, Directives directives, DateTimeOffset date)
        {
            if (directives.MaxAge is { } maxAge)
            {
                return TimeSpan.FromSeconds(maxAge);
            }

            if (headers.Get("Expires") is { } expiresText)
            {
                // An invalid Expires (e.g. "0") means already expired.
                return ParseHttpDate(expiresText) is { } expires && expires > date ? expires - date : TimeSpan.Zero;
            }

            if (ParseHttpDate(headers.Get("Last-Modified")) is { } lastModified && lastModified < date)
            {
                return (date - lastModified) / 10;
            }

            return TimeSpan.Zero;
        }
    }

    /// <summary>The Cache-Control directives this cache reads (RFC 9111 section 5.2).</summary>
    private readonly record struct Directives(bool NoStore, bool NoCache, long? MaxAge)
    {
        public static Directives Parse(string? value)
        {
            var result = default(Directives);
            if (value is null)
            {
                return result;
            }

            foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
                var name = pair[0].ToLowerInvariant();
                var argument = pair.Length == 2 ? pair[1].Trim('"') : null;
                switch (name)
                {
                    case "no-store":
                        result = result with { NoStore = true };
                        break;
                    case "no-cache":
                        result = result with { NoCache = true };
                        break;
                    case "max-age" when long.TryParse(argument, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds):
                        result = result with { MaxAge = seconds };
                        break;
                }
            }

            return result;
        }
    }
}
