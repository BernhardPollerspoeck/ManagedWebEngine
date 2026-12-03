using System.Net;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>
/// Mixed Content Level 2 and the "potentially trustworthy" URLs of Secure Contexts: a page of an https origin (as in
/// browsers, only https and wss origins restrict mixed content) gets its insecure images upgraded to https and its other
/// insecure requests (scripts, style sheets, fetch, iframes, fonts) blocked. A URL to a loopback host (localhost, its
/// subdomains, 127.0.0.0/8, ::1) is potentially trustworthy, so never mixed content.
/// </summary>
public static class MixedContent
{
    /// <summary>The outcome of the mixed content check of one request.</summary>
    public enum Verdict : byte { Allowed, Upgraded, Blocked }

    /// <summary>True if requests of a document of <paramref name="client"/> are checked for mixed content: an https or wss origin.</summary>
    public static bool RestrictsMixedContent(Origin client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return !client.IsOpaque && client.Scheme is "https" or "wss";
    }

    /// <summary>
    /// Secure Contexts, "potentially trustworthy URL": about:blank, about:srcdoc and data: URLs; https, wss and file: URLs;
    /// and any URL whose host is a loopback address or "localhost" (or a name below it).
    /// </summary>
    public static bool IsPotentiallyTrustworthy(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme is "https" or "wss" or "file" or "data" || url.Scheme == "about" && url.Path is "blank" or "srcdoc")
        {
            return true;
        }

        var host = url.Host.TrimEnd('.').ToLowerInvariant();
        if (host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal))
        {
            return true;
        }

        return IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address);
    }

    /// <summary>Mixed Content Level 2, "upgradeable content": images (audio and video once the engine loads them).</summary>
    public static bool IsUpgradeable(RequestDestination destination) => destination == RequestDestination.Image;

    /// <summary>
    /// The check of a request from a document of <paramref name="client"/> (null: a top-level navigation, never mixed
    /// content) to <paramref name="url"/>: allowed, upgraded to https (an insecure image) or blocked.
    /// </summary>
    public static Verdict Check(Origin? client, Url url, RequestDestination destination)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (client is null || !RestrictsMixedContent(client) || IsPotentiallyTrustworthy(url))
        {
            return Verdict.Allowed;
        }

        return IsUpgradeable(destination) && url.Scheme == "http" ? Verdict.Upgraded : Verdict.Blocked;
    }

    /// <summary>
    /// The https form of an http URL, as both Mixed Content and HSTS (RFC 6797, 8.3) build it: the scheme changes, port 80
    /// becomes the default port, any other port stays.
    /// </summary>
    public static Url UpgradeToHttps(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (url.Scheme != "http")
        {
            return url;
        }

        var builder = new UriBuilder(url.Href) { Scheme = "https" };
        builder.Port = url.Port is null or 80 ? -1 : url.Port.Value;
        return Url.TryParse(builder.Uri.AbsoluteUri, null, out var upgraded) ? upgraded! : url;
    }
}
