using System.Globalization;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cache;

/// <summary>
/// The RFC 9111 rules both caches apply (<see cref="MemoryHttpCache"/> and <see cref="FileHttpCache"/>): what may be stored,
/// the cache key with its partition, freshness lifetime and age, and the headers a 304 updates.
/// </summary>
internal static class CacheRules
{
    private static readonly HashSet<int> StorableStatuses = [200, 203, 204, 300, 301, 404, 410];

    // Not taken over from a 304 (RFC 9111 section 3.2).
    private static readonly string[] KeptOnFreshen = ["Content-Length", "Content-Encoding", "Transfer-Encoding", "Content-Range"];

    public static bool Storable(HttpRequest request, HttpResponse response)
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

    /// <summary>The cache key: the partition (top-level site, frame site) and the URL without fragment (#1431).</summary>
    public static string Key(HttpRequest request)
    {
        var href = request.Url.Href;
        var hash = href.IndexOf('#');
        var url = hash < 0 ? href : href[..hash];
        return request.TopLevelSite is null && request.FrameSite is null ? url : $"{request.TopLevelSite} {request.FrameSite} {url}";
    }

    /// <summary>
    /// True if a response of <paramref name="url"/> stored for <paramref name="topLevelSite"/> belongs to <paramref name="site"/>,
    /// whatever the scheme: clearing https://example.com clears http://example.com too.
    /// </summary>
    public static bool OfSite(string site, Url url, string? topLevelSite) =>
        string.Equals(WithoutScheme(PublicSuffixes.Site(url)), WithoutScheme(site), StringComparison.OrdinalIgnoreCase) ||
        (topLevelSite is not null && string.Equals(WithoutScheme(topLevelSite), WithoutScheme(site), StringComparison.OrdinalIgnoreCase));

    private static string WithoutScheme(string site) => site.IndexOf("://", StringComparison.Ordinal) is var at and >= 0 ? site[(at + 3)..] : site;

    public static HeaderList Copy(HeaderList source)
    {
        var headers = new HeaderList();
        foreach (var (name, value) in source.All)
        {
            headers.Add(name, value);
        }

        return headers;
    }

    /// <summary>The request header values the response varies on.</summary>
    public static (string Name, string? Value)[] Vary(HeaderList responseHeaders, HeaderList requestHeaders) =>
        (responseHeaders.Get("Vary") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(name => (name, requestHeaders.Get(name)))
            .ToArray();

    public static bool VaryMatches((string Name, string? Value)[] vary, HeaderList requestHeaders) =>
        vary.All(v => string.Equals(v.Value?.Trim(), requestHeaders.Get(v.Name)?.Trim(), StringComparison.Ordinal));

    /// <summary>The bytes an entry counts against the size limit: the body plus the header text.</summary>
    public static long Size(long bodyLength, HeaderList headers) =>
        bodyLength + headers.All.Sum(h => (long)(h.Key.Length + h.Value.Length) * sizeof(char));

    /// <summary>
    /// The freshness lifetime (RFC 9111 section 4.2.1, plus the heuristic of section 4.2.2: 10 % of the time since
    /// Last-Modified) and the age when the response arrived (section 4.2.3, the response delay counted as zero).
    /// </summary>
    public static (TimeSpan Lifetime, TimeSpan InitialAge) Freshness(HeaderList headers, DateTimeOffset now)
    {
        var directives = Directives.Parse(headers.Get("Cache-Control"));
        var date = ParseHttpDate(headers.Get("Date")) ?? now;
        var apparentAge = date < now ? now - date : TimeSpan.Zero;
        var ageValue = long.TryParse(headers.Get("Age"), NumberStyles.None, CultureInfo.InvariantCulture, out var age)
            ? TimeSpan.FromSeconds(age)
            : TimeSpan.Zero;
        return (Lifetime(headers, directives, date), apparentAge > ageValue ? apparentAge : ageValue);
    }

    /// <summary>Whether a stored response of <paramref name="age"/> may be used without asking the server, for the request's directives.</summary>
    public static bool IsFresh(HeaderList storedHeaders, TimeSpan age, TimeSpan lifetime, Directives request)
    {
        // A request's max-age=0 always revalidates (what a reload sends), even at age zero.
        return !Directives.Parse(storedHeaders.Get("Cache-Control")).NoCache && !request.NoCache && age < lifetime &&
            (request.MaxAge is not { } maxAge || (maxAge > 0 && age <= TimeSpan.FromSeconds(maxAge)));
    }

    /// <summary>The stored headers with those of a 304 replacing the ones of the same name (RFC 9111 section 4.3.4).</summary>
    public static HeaderList Freshened(HeaderList stored, HeaderList notModified)
    {
        var replaced = notModified.All.Select(h => h.Key)
            .Where(name => !KeptOnFreshen.Contains(name, StringComparer.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var headers = new HeaderList();
        foreach (var (name, value) in stored.All.Where(h => !replaced.Contains(h.Key)))
        {
            headers.Add(name, value);
        }

        foreach (var (name, value) in notModified.All.Where(h => replaced.Contains(h.Key)))
        {
            headers.Add(name, value);
        }

        return headers;
    }

    public static void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders)
    {
        if (stored.Headers.Get("ETag") is { } etag)
        {
            requestHeaders.Add("If-None-Match", etag);
        }

        if (stored.Headers.Get("Last-Modified") is { } lastModified)
        {
            requestHeaders.Add("If-Modified-Since", lastModified);
        }
    }

    public static DateTimeOffset? ParseHttpDate(string? value) =>
        value is not null && DateTimeOffset.TryParseExact(value.Trim(), ["r", "dddd, dd-MMM-yy HH:mm:ss 'GMT'", "ddd MMM d HH:mm:ss yyyy"],
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;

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

    /// <summary>The Cache-Control directives the caches read (RFC 9111 section 5.2).</summary>
    public readonly record struct Directives(bool NoStore, bool NoCache, long? MaxAge)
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
