using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>
/// The cookie jar of an engine (RFC 6265bis), shared by all its pages. Hosts can supply their own store, e.g. to persist cookies.
/// Used concurrently: by the engine thread (the requests of the pages and of their workers start there) and by the loader's
/// thread-pool continuations of several requests at once, so an implementation must be safe for concurrent use. Only <c>http</c> and
/// <c>https</c> URLs have cookies; for every other scheme the store returns nothing and stores nothing.
/// </summary>
public interface ICookieStore
{
    /// <summary>
    /// The cookies to send with a request to <paramref name="url"/>, in the order of the <c>Cookie</c> header (longer paths first,
    /// then earlier creation first). Expired, Secure-on-http and SameSite-excluded cookies are left out.
    /// </summary>
    IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context);

    /// <summary>Stores the cookies of every <c>Set-Cookie</c> header of a response from <paramref name="url"/>; invalid ones are ignored.</summary>
    void SetCookies(Url url, HeaderList responseHeaders, CookieContext context);

    /// <summary>Removes all cookies.</summary>
    void Clear();
}

/// <summary>
/// The context of a request (and of its response) for SameSite: the URL of the top-level document that makes the request
/// (the site for cookies) and whether the request is a top-level navigation.
/// </summary>
/// <param name="SiteForCookies">The top-level document's URL; for a navigation the initiating document, null if the host or the user started it.</param>
/// <param name="IsTopLevelNavigation">True for the request of a top-level document (every hop of its redirect chain).</param>
public sealed record CookieContext(Url? SiteForCookies, bool IsTopLevelNavigation)
{
    /// <summary>
    /// True for a script's <c>document.cookie</c> (RFC 6265bis "non-HTTP API"): <see cref="ICookieStore.GetCookies"/> leaves out
    /// HttpOnly cookies, and <see cref="ICookieStore.SetCookies"/> ignores a cookie with HttpOnly and one that would replace an
    /// HttpOnly cookie.
    /// </summary>
    public bool FromScript { get; init; }

    /// <summary>A script's <c>document.cookie</c> in a document whose top-level document is at <paramref name="topLevelUrl"/>.</summary>
    public static CookieContext Script(Url topLevelUrl) => new(topLevelUrl, false) { FromScript = true };

    /// <summary>A top-level navigation started by the host or the user (address bar, link click handled by the host).</summary>
    public static CookieContext Navigation { get; } = new(null, true);

    /// <summary>A subresource request (style sheet, image) of the document at <paramref name="documentUrl"/>.</summary>
    public static CookieContext Subresource(Url documentUrl) => new(documentUrl, false);
}

/// <summary>A stored cookie (RFC 6265bis, section 5.7 storage model).</summary>
/// <param name="Name">The name; empty for a cookie set without "=".</param>
/// <param name="Value">The value.</param>
/// <param name="Domain">The canonical host (host-only) or the Domain attribute without a leading dot, in lower case.</param>
/// <param name="Path">The Path attribute or the default path of the request URL.</param>
public sealed record Cookie(string Name, string Value, string Domain, string Path)
{
    /// <summary>True if the cookie was set without a Domain attribute: only sent to exactly <see cref="Domain"/>.</summary>
    public bool HostOnly { get; init; }

    /// <summary>The expiry from Max-Age (which wins) or Expires; null for a session cookie.</summary>
    public DateTimeOffset? Expires { get; init; }

    public bool Secure { get; init; }

    public bool HttpOnly { get; init; }

    /// <summary>Lax when the attribute is absent or unknown.</summary>
    public CookieSameSite SameSite { get; init; }

    public DateTimeOffset Created { get; init; }
}

/// <summary>The SameSite attribute; <see cref="Lax"/> is the default.</summary>
public enum CookieSameSite : byte { Lax, Strict, None }
