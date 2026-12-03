using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>A parsed <c>Strict-Transport-Security</c> header (RFC 6797, section 6.1): how long and whether for the subdomains too.</summary>
public sealed record HstsPolicy(TimeSpan MaxAge, bool IncludeSubDomains)
{
    /// <summary>
    /// Parses the header value: directives separated by ";", names case-insensitive, values optionally quoted, unknown
    /// directives ignored. Null for a header that must be ignored: no max-age, a max-age that is not a number, or a directive
    /// given twice.
    /// </summary>
    public static HstsPolicy? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        TimeSpan? maxAge = null;
        var includeSubDomains = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directive in value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = directive.Split('=', 2, StringSplitOptions.TrimEntries);
            var name = pair[0];
            if (!seen.Add(name))
            {
                return null;
            }

            if (name.Equals("max-age", StringComparison.OrdinalIgnoreCase))
            {
                var seconds = pair.Length == 2 ? pair[1].Trim('"') : string.Empty;
                if (seconds.Length == 0 || !seconds.All(char.IsAsciiDigit))
                {
                    return null;
                }

                // A huge max-age is as good as forever (10 000 years; TimeSpan holds about 29 000).
                maxAge = TimeSpan.FromSeconds(Math.Min(double.Parse(seconds, CultureInfo.InvariantCulture), 315_360_000_000));
            }
            else if (name.Equals("includeSubDomains", StringComparison.OrdinalIgnoreCase))
            {
                includeSubDomains = true;
            }
        }

        return maxAge is { } age ? new HstsPolicy(age, includeSubDomains) : null;
    }
}

/// <summary>
/// The known HSTS hosts of one engine (RFC 6797), in memory only: a host that sent <c>Strict-Transport-Security</c> over
/// https is only reached over https until its max-age runs out (max-age=0 forgets it), and with includeSubDomains its
/// subdomains too. IP addresses are never HSTS hosts. No preload list, nothing persists across runs. Thread-safe.
/// </summary>
public sealed class HstsStore(TimeProvider? time = null)
{
    private const string HeaderName = "Strict-Transport-Security";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Entry> _hosts = new(StringComparer.Ordinal);

    /// <summary>
    /// Notes the first <c>Strict-Transport-Security</c> header of a response to <paramref name="url"/> (RFC 6797, 8.1): only
    /// over https and only for a host name, not an IP address; a header that does not parse is ignored.
    /// </summary>
    public void Note(Url url, HeaderList responseHeaders)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(responseHeaders);
        if (url.Scheme != "https" || Normalize(url.Host) is not { } host)
        {
            return;
        }

        var header = responseHeaders.All.FirstOrDefault(h => h.Key.Equals(HeaderName, StringComparison.OrdinalIgnoreCase));
        if (header.Key is null || HstsPolicy.Parse(header.Value) is not { } policy)
        {
            return;
        }

        if (policy.MaxAge == TimeSpan.Zero)
        {
            _hosts.TryRemove(host, out _);
            return;
        }

        _hosts[host] = new Entry(_time.GetUtcNow() + policy.MaxAge, policy.IncludeSubDomains);
    }

    /// <summary>
    /// True if <paramref name="host"/> is a known HSTS host (RFC 6797, 8.2): its own unexpired entry, or an unexpired entry
    /// with includeSubDomains of one of its superdomains.
    /// </summary>
    public bool IsKnownHost(string host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (Normalize(host) is not { } name)
        {
            return false;
        }

        if (Lookup(name) is not null)
        {
            return true;
        }

        for (var dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
        {
            if (Lookup(name[(dot + 1)..]) is { IncludeSubDomains: true })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True for an http URL whose host is a known HSTS host: it must be requested over https instead.</summary>
    public bool Applies(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.Scheme == "http" && IsKnownHost(url.Host);
    }

    private Entry? Lookup(string host)
    {
        if (!_hosts.TryGetValue(host, out var entry))
        {
            return null;
        }

        if (entry.Expires <= _time.GetUtcNow())
        {
            _hosts.TryRemove(host, out _);
            return null;
        }

        return entry;
    }

    // Lower case without a trailing dot; null for an empty host or an IP address.
    private static string? Normalize(string host)
    {
        var name = host.TrimEnd('.').ToLowerInvariant();
        return name.Length == 0 || IPAddress.TryParse(name.Trim('[', ']'), out _) ? null : name;
    }

    private sealed record Entry(DateTimeOffset Expires, bool IncludeSubDomains);
}
