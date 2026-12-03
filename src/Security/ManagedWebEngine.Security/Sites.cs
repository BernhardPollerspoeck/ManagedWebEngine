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
}
