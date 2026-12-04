using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net.Cookies;

/// <summary>
/// The in-memory cookie jar (RFC 6265bis): one instance shared by all pages of an engine, gone when the engine ends.
/// Domain cookies on a public suffix are rejected using the small built-in list of <see cref="PublicSuffixes"/>.
/// </summary>
public sealed class InMemoryCookieStore : ICookieStore
{
    /// <summary>The most cookies kept per registrable domain; the least recently used go first.</summary>
    internal const int MaxCookiesPerDomain = 50;

    /// <summary>The most cookies kept in total; the least recently used go first.</summary>
    internal const int MaxCookies = 3000;

    /// <summary>Expires and Max-Age are capped at 400 days (RFC 6265bis, section 5.6.1 and 5.6.2).</summary>
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(400);

    private readonly TimeProvider _time;
    private readonly Lock _lock = new();
    private readonly List<Entry> _entries = [];
    private readonly Action? _changed;

    /// <param name="time">The clock for expiry; the system clock if null.</param>
    public InMemoryCookieStore(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    /// <summary>
    /// A jar that calls <paramref name="changed"/> (under its lock, so it must only take note) after a cookie was stored,
    /// replaced or removed and after a persistent cookie was read (its last access changed); <see cref="FileCookieStore"/>
    /// writes its file then.
    /// </summary>
    internal InMemoryCookieStore(TimeProvider? time, Action changed)
        : this(time) => _changed = changed;

    /// <inheritdoc/>
    public IReadOnlyList<Cookie> GetCookies(Url url, CookieContext context)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(context);
        if (!IsHttp(url))
        {
            return [];
        }

        var host = url.Host.ToLowerInvariant();
        var secure = url.Scheme == "https";
        var sameSite = IsSameSiteRequest(url, context);
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            RemoveExpired(now);
            var matching = _entries
                .Where(e => e.Cookie.HostOnly ? host == e.Cookie.Domain : DomainMatches(host, e.Cookie.Domain))
                .Where(e => PathMatches(url.Path, e.Cookie.Path))
                .Where(e => secure || !e.Cookie.Secure)
                .Where(e => !context.FromScript || !e.Cookie.HttpOnly)
                .Where(e => e.Cookie.SameSite switch
                {
                    CookieSameSite.Strict => sameSite,
                    CookieSameSite.Lax => sameSite || context.IsTopLevelNavigation,
                    _ => true,
                })
                .OrderByDescending(e => e.Cookie.Path.Length)
                .ThenBy(e => e.Cookie.Created)
                .ToList();
            foreach (var entry in matching)
            {
                entry.LastAccess = now;
            }

            if (matching.Any(e => e.Cookie.Expires is not null))
            {
                _changed?.Invoke();
            }

            return matching.Select(e => e.Cookie).ToList();
        }
    }

    /// <inheritdoc/>
    public void SetCookies(Url url, HeaderList responseHeaders, CookieContext context)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(responseHeaders);
        ArgumentNullException.ThrowIfNull(context);
        if (!IsHttp(url))
        {
            return;
        }

        foreach (var (name, value) in responseHeaders.All)
        {
            if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase) && SetCookieParser.Parse(value) is { } cookie)
            {
                Store(cookie, url, context);
            }
        }
    }

    /// <inheritdoc/>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _changed?.Invoke();
        }
    }

    /// <summary>The persistent cookies (those with an expiry) that have not expired, with their last access, in storage order.</summary>
    internal List<(Cookie Cookie, DateTimeOffset LastAccess)> SnapshotPersistent()
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            return [.. _entries.Where(e => e.Cookie.Expires > now).Select(e => (e.Cookie, e.LastAccess))];
        }
    }

    /// <summary>
    /// Adds cookies read back from storage, as they were (attributes, creation and last access); expired and session cookies
    /// are dropped. The storage was written by a jar within its limits, so none are evicted here; the next stored cookie
    /// applies them again.
    /// </summary>
    internal void Load(IEnumerable<(Cookie Cookie, DateTimeOffset LastAccess)> cookies)
    {
        var now = _time.GetUtcNow();
        lock (_lock)
        {
            foreach (var (cookie, lastAccess) in cookies)
            {
                if (cookie.Expires > now)
                {
                    _entries.Add(new Entry(cookie, lastAccess));
                }
            }
        }
    }

    /// <summary>The storage model of RFC 6265bis, section 5.7.</summary>
    private void Store(SetCookie parsed, Url url, CookieContext context)
    {
        var now = _time.GetUtcNow();
        var host = url.Host.ToLowerInvariant();
        var secureOrigin = url.Scheme == "https";

        DateTimeOffset? expires = null;
        if (parsed.MaxAge is { } maxAge)
        {
            expires = maxAge <= 0 ? DateTimeOffset.MinValue : now + TimeSpan.FromSeconds(Math.Min(maxAge, MaxLifetime.TotalSeconds));
        }
        else if (parsed.Expires is { } date)
        {
            expires = date > now + MaxLifetime ? now + MaxLifetime : date;
        }

        string domain;
        bool hostOnly;
        if (parsed.Domain is { } attribute)
        {
            if (PublicSuffixes.IsPublicSuffix(attribute) && attribute != host)
            {
                return;
            }

            if (attribute == host)
            {
                // A Domain attribute equal to a public-suffix host makes a host-only cookie (section 5.7, step 5).
                hostOnly = PublicSuffixes.IsPublicSuffix(attribute);
            }
            else if (DomainMatches(host, attribute))
            {
                hostOnly = false;
            }
            else
            {
                return;
            }

            domain = attribute;
        }
        else
        {
            hostOnly = true;
            domain = host;
        }

        var path = parsed.Path ?? DefaultPath(url);
        if (parsed.HttpOnly && context.FromScript)
        {
            return;
        }

        if (parsed.Secure && !secureOrigin)
        {
            return;
        }

        if (parsed.SameSite == CookieSameSite.None && !parsed.Secure)
        {
            return;
        }

        if (parsed.SameSite != CookieSameSite.None && !context.IsTopLevelNavigation && !IsSameSiteRequest(url, context))
        {
            return;
        }

        if (!PrefixAllows(parsed, secureOrigin, path))
        {
            return;
        }

        var cookie = new Cookie(parsed.Name, parsed.Value, domain, path)
        {
            HostOnly = hostOnly,
            Expires = expires,
            Secure = parsed.Secure,
            HttpOnly = parsed.HttpOnly,
            SameSite = parsed.SameSite,
            Created = now,
        };

        lock (_lock)
        {
            // An insecure origin must not overwrite or shadow a Secure cookie (section 5.7, step 16).
            if (!parsed.Secure && !secureOrigin && _entries.Any(e => e.Cookie.Secure && e.Cookie.Name == cookie.Name
                    && (DomainMatches(e.Cookie.Domain, domain) || DomainMatches(domain, e.Cookie.Domain))
                    && PathMatches(path, e.Cookie.Path)))
            {
                return;
            }

            var index = _entries.FindIndex(e => e.Cookie.Name == cookie.Name && e.Cookie.Domain == domain
                && e.Cookie.HostOnly == hostOnly && e.Cookie.Path == path);
            var expired = expires <= now;
            if (index >= 0)
            {
                // A script must not replace (or delete) an HttpOnly cookie (RFC 6265bis, section 5.7).
                if (context.FromScript && _entries[index].Cookie.HttpOnly)
                {
                    return;
                }

                if (expired)
                {
                    _entries.RemoveAt(index);
                    _changed?.Invoke();
                    return;
                }

                // A replaced cookie keeps its creation time and its place in the Cookie header order.
                _entries[index] = new Entry(cookie with { Created = _entries[index].Cookie.Created }, now);
                _changed?.Invoke();
                return;
            }

            if (!expired)
            {
                _entries.Add(new Entry(cookie, now));
                Evict(now, domain);
                _changed?.Invoke();
            }
        }
    }

    // __Secure- needs Secure from a secure origin; __Host- also needs a host-only cookie with Path=/ (section 4.1.3).
    private static bool PrefixAllows(SetCookie cookie, bool secureOrigin, string path)
    {
        if (cookie.Name.Length == 0)
        {
            return !HasPrefix(cookie.Value, "__Secure-") && !HasPrefix(cookie.Value, "__Host-");
        }

        if (HasPrefix(cookie.Name, "__Secure-"))
        {
            return cookie.Secure && secureOrigin;
        }

        if (HasPrefix(cookie.Name, "__Host-"))
        {
            return cookie.Secure && secureOrigin && cookie.Domain is null && cookie.Path == "/" && path == "/";
        }

        return true;

        static bool HasPrefix(string text, string prefix) => text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void RemoveExpired(DateTimeOffset now) => _entries.RemoveAll(e => e.Cookie.Expires <= now);

    // Expired cookies first, then the least recently used of the domain over its limit, then the least recently used overall.
    private void Evict(DateTimeOffset now, string domain)
    {
        RemoveExpired(now);
        var site = SiteOf(domain);
        var ofSite = _entries.Where(e => SiteOf(e.Cookie.Domain) == site).ToList();
        foreach (var entry in ofSite.OrderBy(e => e.LastAccess).Take(ofSite.Count - MaxCookiesPerDomain))
        {
            _entries.Remove(entry);
        }

        foreach (var entry in _entries.OrderBy(e => e.LastAccess).Take(_entries.Count - MaxCookies).ToList())
        {
            _entries.Remove(entry);
        }
    }

    private static bool IsHttp(Url url) => url.Scheme is "http" or "https" && url.Host.Length > 0;

    /// <summary>Schemeful same-site: same scheme and same registrable domain (or the same host if it has none).</summary>
    private static bool IsSameSiteRequest(Url url, CookieContext context)
    {
        if (context.SiteForCookies is not { } site)
        {
            // A navigation started by the host or the user counts as same-site; a subresource without a document does not.
            return context.IsTopLevelNavigation;
        }

        return site.Scheme == url.Scheme && SiteOf(site.Host.ToLowerInvariant()) == SiteOf(url.Host.ToLowerInvariant());
    }

    private static string SiteOf(string host) => PublicSuffixes.RegistrableDomain(host) ?? host;

    /// <summary>Domain matching of RFC 6265bis, section 5.1.3.</summary>
    internal static bool DomainMatches(string host, string domain) =>
        host == domain || (host.EndsWith(domain, StringComparison.Ordinal) && host.Length > domain.Length
            && host[host.Length - domain.Length - 1] == '.' && !PublicSuffixes.IsIpAddress(host));

    /// <summary>Path matching of RFC 6265bis, section 5.1.4.</summary>
    internal static bool PathMatches(string requestPath, string cookiePath) =>
        requestPath == cookiePath || (requestPath.StartsWith(cookiePath, StringComparison.Ordinal)
            && (cookiePath.EndsWith('/') || requestPath[cookiePath.Length] == '/'));

    /// <summary>The default path of RFC 6265bis, section 5.1.4: the request path up to, not including, its last "/".</summary>
    internal static string DefaultPath(Url url)
    {
        var path = url.Path;
        var last = path.LastIndexOf('/');
        return path.Length == 0 || path[0] != '/' || last <= 0 ? "/" : path[..last];
    }

    private sealed class Entry(Cookie cookie, DateTimeOffset lastAccess)
    {
        public Cookie Cookie { get; } = cookie;

        public DateTimeOffset LastAccess { get; set; } = lastAccess;
    }
}
