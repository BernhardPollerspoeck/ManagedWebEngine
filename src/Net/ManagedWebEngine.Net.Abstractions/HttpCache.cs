using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>
/// A private HTTP cache (RFC 9111 subset): stores GET responses, answers lookups with their freshness, and helps to
/// revalidate stale ones with ETag and Last-Modified. Safe to use from several threads. Partitioned (#1431): a response is
/// stored and found under its URL together with the request's <see cref="HttpRequest.TopLevelSite"/> and
/// <see cref="HttpRequest.FrameSite"/>, so one site never sees what another site's pages loaded.
/// </summary>
public interface IHttpCache
{
    /// <summary>
    /// The stored response for a GET request whose URL (without fragment) and <c>Vary</c> request headers match, fresh or
    /// stale; null if there is none or the request says <c>Cache-Control: no-store</c>. Request directives count:
    /// <c>no-cache</c> and <c>max-age=0</c> make the response stale, <c>max-age=N</c> makes it stale when older than N seconds.
    /// </summary>
    CachedResponse? Lookup(HttpRequest request);

    /// <summary>
    /// Stores a response with its already read body if HTTP allows it, replacing the stored response of the same URL.
    /// Returns false (and drops a stored response of the URL) if it may not be stored.
    /// </summary>
    bool Store(HttpRequest request, HttpResponse response, byte[] body);

    /// <summary>Adds <c>If-None-Match</c> (from ETag) and <c>If-Modified-Since</c> (from Last-Modified) of a stored response to request headers.</summary>
    void AddConditionalHeaders(CachedResponse stored, HeaderList requestHeaders);

    /// <summary>Applies a 304 Not Modified to a stored response: its headers replace the stored ones of the same name, the age starts again.</summary>
    CachedResponse Freshen(HttpRequest request, CachedResponse stored, HttpResponse notModified);

    /// <summary>
    /// Removes stored responses (#1431): all of them when <paramref name="site"/> is null, otherwise those whose URL is of that
    /// site or that were stored for a top-level document of that site, whatever the scheme (<c>https://example.com</c> clears
    /// <c>http://example.com</c> too). <paramref name="site"/> is a site as <see cref="PublicSuffixes.Site"/> writes it.
    /// </summary>
    void Clear(string? site = null);
}

/// <summary>A response from the cache. <see cref="Headers"/> and <see cref="Body"/> belong to the cache: read them, do not change them.</summary>
public sealed record CachedResponse(Url Url, int Status, string StatusText, HeaderList Headers, byte[] Body)
{
    /// <summary>True if it may be used without asking the server, for the request it was looked up for.</summary>
    public bool IsFresh { get; init; }
}
