using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Net;

/// <summary>
/// A small built-in list of common public suffixes instead of the full Public Suffix List (MPL-2.0 data, out of scope).
/// As in the list's implicit "*" rule, every top-level label is a public suffix too.
/// </summary>
public static class PublicSuffixes
{
    private static readonly HashSet<string> Suffixes = new(StringComparer.Ordinal)
    {
        // Country second levels.
        "co.uk", "org.uk", "ac.uk", "gov.uk", "ltd.uk", "plc.uk", "me.uk", "net.uk", "nhs.uk", "sch.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au", "asn.au", "id.au",
        "co.nz", "org.nz", "net.nz", "govt.nz", "ac.nz",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp", "gr.jp", "ad.jp", "ed.jp", "lg.jp",
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn",
        "com.br", "net.br", "org.br", "gov.br", "edu.br",
        "co.in", "net.in", "org.in", "gov.in", "ac.in", "firm.in", "gen.in", "ind.in",
        "co.za", "org.za", "gov.za", "ac.za", "net.za",
        "co.kr", "or.kr", "ne.kr", "go.kr", "ac.kr",
        "com.mx", "org.mx", "gob.mx", "edu.mx", "net.mx",
        "com.tr", "org.tr", "net.tr", "gov.tr", "edu.tr",
        "com.ar", "org.ar", "gob.ar", "net.ar", "edu.ar",
        "com.sg", "org.sg", "gov.sg", "edu.sg", "net.sg",
        "com.hk", "org.hk", "gov.hk", "edu.hk", "net.hk",
        "com.tw", "org.tw", "gov.tw", "edu.tw", "net.tw",
        "co.il", "org.il", "gov.il", "ac.il", "net.il",
        "co.at", "or.at", "gv.at", "ac.at",
        "com.pl", "net.pl", "org.pl", "gov.pl",
        "com.ru", "org.ru", "net.ru",
        "com.ua", "org.ua", "net.ua", "gov.ua",
        "com.es", "org.es", "nom.es", "gob.es", "edu.es",
        "gouv.fr", "asso.fr", "com.fr",
        // Common hosting suffixes where every subdomain belongs to someone else.
        "github.io", "gitlab.io", "pages.dev", "workers.dev", "vercel.app", "netlify.app", "herokuapp.com", "azurewebsites.net",
        "cloudapp.net", "cloudfront.net", "blogspot.com", "appspot.com", "web.app", "firebaseapp.com", "s3.amazonaws.com",
        "onrender.com", "fly.dev", "glitch.me", "readthedocs.io", "ngrok.io", "ngrok-free.app",
    };

    /// <summary>True if <paramref name="domain"/> (lower case, no leading dot) is a public suffix.</summary>
    public static bool IsPublicSuffix(string domain) => !domain.Contains('.') || Suffixes.Contains(domain);

    /// <summary>The registrable domain (public suffix plus one label) of a host; null for an IP address or a public suffix itself.</summary>
    public static string? RegistrableDomain(string host)
    {
        if (IsIpAddress(host) || IsPublicSuffix(host))
        {
            return null;
        }

        // Walk from the longest candidate suffix to the shortest; the first public suffix decides.
        var labels = host.Split('.');
        for (var start = 1; start < labels.Length; start++)
        {
            var suffix = string.Join('.', labels[start..]);
            if (IsPublicSuffix(suffix))
            {
                return string.Join('.', labels[(start - 1)..]);
            }
        }

        return null;
    }

    /// <summary>
    /// The site of a URL (HTML, "site"): its scheme and registrable domain, or its whole host where it has none (an IP
    /// address, localhost, a public suffix). Site isolation puts documents of different sites into different processes.
    /// </summary>
    public static string Site(Url url)
    {
        var host = url.Host.ToLowerInvariant().TrimEnd('.');
        return $"{url.Scheme}://{RegistrableDomain(host) ?? host}";
    }

    /// <summary>An IPv6 literal or a dotted-decimal IPv4 address.</summary>
    public static bool IsIpAddress(string host) =>
        host.Contains(':') || host.StartsWith('[') || (host.Split('.') is { Length: 4 } parts && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)));
}
