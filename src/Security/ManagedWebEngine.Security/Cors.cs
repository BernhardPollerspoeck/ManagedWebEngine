using System.Collections.Concurrent;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>
/// The CORS protocol of the Fetch standard: which requests are simple (no preflight), the CORS check of a response, the
/// check of a preflight response and the headers a script may read of a CORS response.
/// </summary>
public static class Cors
{
    private static readonly HashSet<string> SafelistedResponseHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache-Control", "Content-Language", "Content-Length", "Content-Type", "Expires", "Last-Modified", "Pragma",
    };

    private static readonly HashSet<string> SafelistedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/x-www-form-urlencoded", "multipart/form-data", "text/plain",
    };

    /// <summary>GET, HEAD and POST need no preflight.</summary>
    public static bool IsSafelistedMethod(string method) => method is "GET" or "HEAD" or "POST";

    /// <summary>
    /// Fetch, "CORS-safelisted request-header": Accept, Accept-Language, Content-Language and the three form content types,
    /// each with a value of at most 128 bytes and without the unsafe bytes the standard names.
    /// </summary>
    public static bool IsSafelistedRequestHeader(string name, string value)
    {
        if (value.Length > 128)
        {
            return false;
        }

        switch (name.ToLowerInvariant())
        {
            case "accept":
                return !value.Any(IsUnsafeByte);
            case "accept-language":
            case "content-language":
                return value.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '*' or ',' or '-' or '.' or ';' or '=');
            case "content-type":
                var essence = value.Split(';')[0].Trim();
                return !value.Any(IsUnsafeByte) && SafelistedContentTypes.Contains(essence);
            default:
                return false;
        }
    }

    /// <summary>
    /// The names, in lower case, sorted and without duplicates, of the request headers that are not CORS-safelisted: the value
    /// of <c>Access-Control-Request-Headers</c>.
    /// </summary>
    public static IReadOnlyList<string> UnsafeRequestHeaderNames(IEnumerable<KeyValuePair<string, string>> headers) =>
        headers.Where(header => !IsSafelistedRequestHeader(header.Key, header.Value))
            .Select(header => header.Key.ToLowerInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>A CORS request needs a preflight unless its method and all its headers are safelisted.</summary>
    public static bool NeedsPreflight(string method, IEnumerable<KeyValuePair<string, string>> headers) =>
        !IsSafelistedMethod(method) || UnsafeRequestHeaderNames(headers).Count > 0;

    /// <summary>
    /// Fetch, "CORS check": <c>Access-Control-Allow-Origin</c> is "*" (only without credentials) or exactly the serialized
    /// <paramref name="origin"/> ("null" for an opaque or tainted one), and with credentials
    /// <c>Access-Control-Allow-Credentials</c> is "true".
    /// </summary>
    public static bool Check(HeaderList responseHeaders, string origin, bool credentials)
    {
        ArgumentNullException.ThrowIfNull(responseHeaders);
        var allowOrigin = responseHeaders.Get("Access-Control-Allow-Origin");
        if (allowOrigin is null || (allowOrigin == "*" ? credentials : allowOrigin != origin))
        {
            return false;
        }

        return !credentials || responseHeaders.Get("Access-Control-Allow-Credentials") == "true";
    }

    /// <summary>
    /// Fetch, "CORS-preflight fetch": the preflight response passes the CORS check, its status is ok (200-299), and it allows
    /// <paramref name="method"/> and every name of <paramref name="headerNames"/> (a "*" only without credentials; the
    /// safelisted methods are always allowed). Gives the lists the preflight cache keeps.
    /// </summary>
    public static PreflightResult CheckPreflight(int status, HeaderList responseHeaders, string origin, bool credentials, string method,
        IReadOnlyList<string> headerNames)
    {
        if (status is < 200 or >= 300 || !Check(responseHeaders, origin, credentials))
        {
            return PreflightResult.Failed;
        }

        var methods = SplitList(responseHeaders.Get("Access-Control-Allow-Methods"));
        var headers = SplitList(responseHeaders.Get("Access-Control-Allow-Headers"));
        var wildcard = !credentials;
        var methodAllowed = IsSafelistedMethod(method) || methods.Contains(method, StringComparer.Ordinal)
            || (wildcard && methods.Contains("*"));
        var headersAllowed = headerNames.All(name => headers.Contains(name, StringComparer.OrdinalIgnoreCase)
            || (wildcard && headers.Contains("*") && name != "authorization"));
        if (!methodAllowed || !headersAllowed)
        {
            return PreflightResult.Failed;
        }

        var maxAge = int.TryParse(responseHeaders.Get("Access-Control-Max-Age"), out var seconds) && seconds >= 0 ? seconds : 5;
        return new PreflightResult(true, methods, headers, TimeSpan.FromSeconds(Math.Min(maxAge, 7200)));
    }

    /// <summary>
    /// The headers of a CORS response that a script may read (Fetch, "CORS filtered response"): the CORS-safelisted response
    /// headers and the names <c>Access-Control-Expose-Headers</c> lists ("*" exposes all but Set-Cookie without credentials).
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ExposedHeaders(HeaderList responseHeaders, bool credentials)
    {
        ArgumentNullException.ThrowIfNull(responseHeaders);
        var exposed = SplitList(responseHeaders.Get("Access-Control-Expose-Headers"));
        var all = !credentials && exposed.Contains("*");
        return responseHeaders.All.Where(header =>
                !header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase) && !header.Key.Equals("Set-Cookie2", StringComparison.OrdinalIgnoreCase)
                && (all || SafelistedResponseHeaders.Contains(header.Key) || exposed.Contains(header.Key, StringComparer.OrdinalIgnoreCase)))
            .ToList();
    }

    private static List<string> SplitList(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    // Fetch, "CORS-unsafe request-header byte".
    private static bool IsUnsafeByte(char c) =>
        (c < 0x20 && c != '\t') || c is '"' or '(' or ')' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '{' or '}' or (char)0x7F;
}

/// <summary>The outcome of a preflight: passed or not, the allowed methods and headers it listed and how long they may be cached.</summary>
public sealed record PreflightResult(bool Passed, IReadOnlyList<string> Methods, IReadOnlyList<string> Headers, TimeSpan MaxAge)
{
    public static PreflightResult Failed { get; } = new(false, [], [], TimeSpan.Zero);
}

/// <summary>
/// The CORS-preflight cache (Fetch): per origin, URL and credentials mode the methods and headers a preflight allowed, until
/// its <c>Access-Control-Max-Age</c> (default 5 s, at most 2 h) runs out. Thread-safe.
/// </summary>
public sealed class CorsPreflightCache(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<(string Origin, string Url, bool Credentials), Entry> _entries = new();

    /// <summary>Keeps what <paramref name="result"/> allowed for requests from <paramref name="origin"/> to <paramref name="url"/>.</summary>
    public void Store(string origin, Url url, bool credentials, PreflightResult result)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Passed && result.MaxAge > TimeSpan.Zero)
        {
            _entries[(origin, url.Href, credentials)] = new Entry(result, _time.GetUtcNow() + result.MaxAge);
        }
    }

    /// <summary>True if a cached preflight allows <paramref name="method"/> and every name of <paramref name="headerNames"/>.</summary>
    public bool Allows(string origin, Url url, bool credentials, string method, IReadOnlyList<string> headerNames)
    {
        ArgumentNullException.ThrowIfNull(url);
        var key = (origin, url.Href, credentials);
        if (!_entries.TryGetValue(key, out var entry))
        {
            return false;
        }

        if (entry.Expires <= _time.GetUtcNow())
        {
            _entries.TryRemove(key, out _);
            return false;
        }

        var wildcard = !credentials;
        var methods = entry.Result.Methods;
        var headers = entry.Result.Headers;
        return (Cors.IsSafelistedMethod(method) || methods.Contains(method, StringComparer.Ordinal) || (wildcard && methods.Contains("*")))
            && headerNames.All(name => headers.Contains(name, StringComparer.OrdinalIgnoreCase)
                || (wildcard && headers.Contains("*") && name != "authorization"));
    }

    private sealed record Entry(PreflightResult Result, DateTimeOffset Expires);
}
