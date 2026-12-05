using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>Same-site checks (HTML, "same site"; schemeful): the same scheme and the same registrable domain.</summary>
public static class Sites
{
    /// <summary>
    /// True for the same opaque origin, or two tuple origins with the same scheme and the same registrable domain (the
    /// public suffix plus one label, <see cref="PublicSuffixes"/>); hosts without one (an IP address, localhost, a public
    /// suffix itself) must be equal.
    /// </summary>
    public static bool IsSameSite(Origin a, Origin b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.IsOpaque || b.IsOpaque)
        {
            return a.IsSameOrigin(b);
        }

        if (a.Scheme != b.Scheme)
        {
            return false;
        }

        var hostA = a.Host.TrimEnd('.');
        var hostB = b.Host.TrimEnd('.');
        return hostA == hostB || (PublicSuffixes.RegistrableDomain(hostA) is { } domain && domain == PublicSuffixes.RegistrableDomain(hostB));
    }

    /// <summary>
    /// The scheme-less site of an http, https, ws or wss URL (#1274, the mask list's entries): its registrable domain, or the
    /// host itself where it has none (an IP address, localhost); lower case, without a trailing dot. Null for other schemes.
    /// </summary>
    public static string? SiteOf(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme is not ("http" or "https" or "ws" or "wss") || url.Host.Length == 0)
        {
            return null;
        }

        var host = url.Host.TrimEnd('.').ToLowerInvariant();
        return PublicSuffixes.RegistrableDomain(host) ?? host;
    }
}
