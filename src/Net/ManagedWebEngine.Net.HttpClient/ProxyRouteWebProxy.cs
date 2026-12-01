using System.Net;

namespace ManagedWebEngine.Net.HttpClient;

/// <summary>
/// The <see cref="IWebProxy"/> of one <see cref="ProxyRoute"/>: every request goes to the proxy except loopback hosts and the
/// hosts that match a bypass pattern; user and password become the proxy credentials (HTTP proxy authentication and the
/// SOCKS5 user/password method).
/// </summary>
internal sealed class ProxyRouteWebProxy : IWebProxy
{
    private readonly Uri _proxy;
    private readonly IReadOnlyList<string> _bypass;

    public ProxyRouteWebProxy(ProxyRoute proxy)
    {
        var scheme = proxy.Scheme switch
        {
            ProxyProtocol.Https => "https",
            ProxyProtocol.Socks5 => "socks5",
            _ => "http",
        };
        _proxy = new UriBuilder(scheme, proxy.Host, proxy.Port).Uri;
        _bypass = proxy.Bypass;
        if (proxy.User is not null || proxy.Password is not null)
        {
            Credentials = new NetworkCredential(proxy.User ?? string.Empty, proxy.Password ?? string.Empty);
        }
    }

    public ICredentials? Credentials { get; set; }

    public Uri GetProxy(Uri destination) => _proxy;

    public bool IsBypassed(Uri host) => host.IsLoopback || IsBypassed(host.IdnHost.Trim('[', ']'), _bypass);

    /// <summary>
    /// True if <paramref name="host"/> matches one of the patterns (case-insensitive): a pattern with "*" is a wildcard
    /// match of the whole host, any other pattern matches the host itself and its subdomains (a leading "." is ignored).
    /// </summary>
    internal static bool IsBypassed(string host, IReadOnlyList<string> patterns)
    {
        foreach (var raw in patterns)
        {
            var pattern = raw.Trim();
            if (pattern.Length == 0)
            {
                continue;
            }

            if (pattern.Contains('*'))
            {
                if (WildcardMatch(host, pattern))
                {
                    return true;
                }

                continue;
            }

            pattern = pattern.TrimStart('.');
            if (host.Equals(pattern, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool WildcardMatch(string text, string pattern)
    {
        // Greedy match with backtracking to the last "*".
        int t = 0, p = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && char.ToLowerInvariant(pattern[p]) == char.ToLowerInvariant(text[t]))
            {
                t++;
                p++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}
