using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>The referrer policies of the Referrer Policy specification; <see cref="StrictOriginWhenCrossOrigin"/> is the default.</summary>
public enum ReferrerPolicy : byte
{
    StrictOriginWhenCrossOrigin,
    NoReferrer,
    NoReferrerWhenDowngrade,
    SameOrigin,
    Origin,
    StrictOrigin,
    OriginWhenCrossOrigin,
    UnsafeUrl,
}

/// <summary>Parsing referrer policies and computing the Referer header of a request.</summary>
public static class Referrers
{
    /// <summary>
    /// One policy token, as a <c>referrerpolicy</c> attribute or <c>&lt;meta name=referrer&gt;</c> gives it (ASCII case-insensitive);
    /// null for an empty or unknown token.
    /// </summary>
    public static ReferrerPolicy? ParseToken(string? token) => token?.Trim().ToLowerInvariant() switch
    {
        "no-referrer" => ReferrerPolicy.NoReferrer,
        "no-referrer-when-downgrade" => ReferrerPolicy.NoReferrerWhenDowngrade,
        "same-origin" => ReferrerPolicy.SameOrigin,
        "origin" => ReferrerPolicy.Origin,
        "strict-origin" => ReferrerPolicy.StrictOrigin,
        "origin-when-cross-origin" => ReferrerPolicy.OriginWhenCrossOrigin,
        "strict-origin-when-cross-origin" => ReferrerPolicy.StrictOriginWhenCrossOrigin,
        "unsafe-url" => ReferrerPolicy.UnsafeUrl,
        _ => null,
    };

    /// <summary>The <c>Referrer-Policy</c> response header: the last known token of its comma-separated list wins; null if none.</summary>
    public static ReferrerPolicy? ParseHeader(string? value)
    {
        ReferrerPolicy? policy = null;
        foreach (var token in (value ?? string.Empty).Split(','))
        {
            policy = ParseToken(token) ?? policy;
        }

        return policy;
    }

    /// <summary>
    /// The value of the Referer header for a request from a document at <paramref name="referrer"/> to <paramref name="target"/>
    /// under <paramref name="policy"/> (Referrer Policy, "determine request's referrer"); null sends none. Only http and https
    /// documents send a referrer; the URL goes without its fragment and user info, the origin as "scheme://host[:port]/".
    /// </summary>
    public static string? Compute(Url? referrer, Url target, ReferrerPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (referrer is null || referrer.Scheme is not ("http" or "https"))
        {
            return null;
        }

        var full = StripForReferrer(referrer);
        var originOnly = referrer.Origin.Serialize() + "/";
        var sameOrigin = referrer.Origin.IsSameOrigin(target.Origin);
        // A downgrade: a request from a secure (https) document to a URL that is not (http).
        var downgrade = referrer.Scheme == "https" && target.Scheme != "https";
        return policy switch
        {
            ReferrerPolicy.NoReferrer => null,
            ReferrerPolicy.UnsafeUrl => full,
            ReferrerPolicy.Origin => originOnly,
            ReferrerPolicy.StrictOrigin => downgrade ? null : originOnly,
            ReferrerPolicy.NoReferrerWhenDowngrade => downgrade ? null : full,
            ReferrerPolicy.SameOrigin => sameOrigin ? full : null,
            ReferrerPolicy.OriginWhenCrossOrigin => sameOrigin ? full : originOnly,
            _ => sameOrigin ? full : downgrade ? null : originOnly,
        };
    }

    // The URL without user info and fragment (Referrer Policy, "strip url for use as a referrer").
    private static string StripForReferrer(Url url)
    {
        var builder = new UriBuilder(url.Href) { UserName = string.Empty, Password = string.Empty, Fragment = string.Empty };
        return builder.Uri.AbsoluteUri;
    }
}
