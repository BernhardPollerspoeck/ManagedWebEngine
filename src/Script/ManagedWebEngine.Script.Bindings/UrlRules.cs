using System.Globalization;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The URL rules of Location and History (HTML 7.2.4, 7.4.4; #1475): the parts Location shows, the URL a Location setter
/// navigates to, and whether pushState and replaceState may rewrite the document's URL to a target.
/// </summary>
public static class UrlRules
{
    /// <summary>host:port, or the host alone without a port.</summary>
    public static string Host(Url url) => url.Port is { } port ? $"{url.Host}:{port.ToString(CultureInfo.InvariantCulture)}" : url.Host;

    /// <summary>The serialized origin: scheme://host[:port] for the special schemes with a host, "null" (opaque) for the others.</summary>
    public static string Origin(Url url) =>
        url.Scheme is "http" or "https" or "ws" or "wss" or "ftp" ? $"{url.Scheme}://{Host(url)}" : "null";

    public static string Search(Url url) => url.Query.Length > 0 ? "?" + url.Query : string.Empty;

    public static string Hash(Url url) => url.Fragment.Length > 0 ? "#" + url.Fragment : string.Empty;

    /// <summary>The URL with one part replaced, as text, for the setters of Location (the navigation parses it again).</summary>
    public static string Rebuild(Url url, string? scheme = null, string? host = null, string? path = null, string? search = null, string? hash = null)
    {
        var authority = host ?? Host(url);
        var hasAuthority = authority.Length > 0 || url.Href.StartsWith(url.Scheme + "://", StringComparison.Ordinal);
        return (scheme ?? url.Scheme) + ":" + (hasAuthority ? "//" + authority : string.Empty) + (path ?? url.Path)
            + (search ?? Search(url)) + (hash ?? Hash(url));
    }

    /// <summary>
    /// HTML "can have its URL rewritten" (7.4.4): the scheme, user info, host and port stay; for http and https that is all,
    /// for file the path stays too (the query and the fragment may change), and for every other scheme the path and the
    /// query stay (only the fragment may change).
    /// </summary>
    public static bool CanRewrite(Url document, Url target)
    {
        if (document.Scheme != target.Scheme || document.UserInfo != target.UserInfo || document.Host != target.Host
            || document.Port != target.Port)
        {
            return false;
        }

        return target.Scheme switch
        {
            "http" or "https" => true,
            "file" => document.Path == target.Path,
            _ => document.Path == target.Path && document.Query == target.Query,
        };
    }
}
