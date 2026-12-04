using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>The values of the <c>Cross-Origin-Opener-Policy</c> response header (HTML); <see cref="UnsafeNone"/> is the default.</summary>
public enum CrossOriginOpenerPolicy : byte
{
    UnsafeNone,
    SameOriginAllowPopups,
    SameOrigin,
    NoopenerAllowPopups,
}

/// <summary>The values of the <c>Cross-Origin-Embedder-Policy</c> response header (HTML); <see cref="UnsafeNone"/> is the default.</summary>
public enum CrossOriginEmbedderPolicy : byte
{
    UnsafeNone,
    RequireCorp,
    Credentialless,
}

/// <summary>
/// Cross-origin isolation as Chrome applies it: parsing COOP and COEP (structured-header tokens; parameters such as
/// <c>report-to</c> are ignored, an unknown or malformed value is the default), deciding whether a document is
/// cross-origin isolated, and the Cross-Origin-Resource-Policy check of a no-cors response under the embedder policy.
/// Report-only headers and reporting are not implemented.
/// </summary>
public static class CrossOriginIsolation
{
    /// <summary>The <c>Cross-Origin-Opener-Policy</c> header; null or an unknown value gives <see cref="CrossOriginOpenerPolicy.UnsafeNone"/>.</summary>
    public static CrossOriginOpenerPolicy ParseOpenerPolicy(string? value) => Token(value) switch
    {
        "same-origin" => CrossOriginOpenerPolicy.SameOrigin,
        "same-origin-allow-popups" => CrossOriginOpenerPolicy.SameOriginAllowPopups,
        "noopener-allow-popups" => CrossOriginOpenerPolicy.NoopenerAllowPopups,
        _ => CrossOriginOpenerPolicy.UnsafeNone,
    };

    /// <summary>The <c>Cross-Origin-Embedder-Policy</c> header; null or an unknown value gives <see cref="CrossOriginEmbedderPolicy.UnsafeNone"/>.</summary>
    public static CrossOriginEmbedderPolicy ParseEmbedderPolicy(string? value) => Token(value) switch
    {
        "require-corp" => CrossOriginEmbedderPolicy.RequireCorp,
        "credentialless" => CrossOriginEmbedderPolicy.Credentialless,
        _ => CrossOriginEmbedderPolicy.UnsafeNone,
    };

    /// <summary>
    /// Whether a document is cross-origin isolated (<c>crossOriginIsolated</c>, <c>SharedArrayBuffer</c>): a secure
    /// context whose response sent COOP <c>same-origin</c> and COEP <c>require-corp</c> or <c>credentialless</c>.
    /// </summary>
    public static bool IsIsolated(bool secureContext, CrossOriginOpenerPolicy opener, CrossOriginEmbedderPolicy embedder) =>
        secureContext && opener == CrossOriginOpenerPolicy.SameOrigin && embedder != CrossOriginEmbedderPolicy.UnsafeNone;

    /// <summary>
    /// The Cross-Origin-Resource-Policy check (Fetch) of a no-cors response for a document at <paramref name="requester"/>:
    /// <c>same-origin</c> and <c>same-site</c> in the header restrict the response everywhere; without a header a
    /// cross-origin response is blocked under <c>require-corp</c>, and under <c>credentialless</c> only when the request
    /// carried credentials (Chrome sends cross-origin no-cors requests of such a document without them). An unknown value
    /// is ignored, as no header.
    /// </summary>
    public static bool AllowsResponse(Origin requester, Url response, string? corpHeader, CrossOriginEmbedderPolicy embedder, bool credentialsIncluded)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(response);
        var target = response.Origin;
        var policy = corpHeader?.Trim();
        switch (policy)
        {
            case "same-origin":
                return requester.IsSameOrigin(target);
            case "same-site":
                return Sites.IsSameSite(requester, target);
            case "cross-origin":
                return true;
        }

        if (requester.IsSameOrigin(target))
        {
            return true;
        }

        return embedder switch
        {
            CrossOriginEmbedderPolicy.RequireCorp => false,
            CrossOriginEmbedderPolicy.Credentialless => !credentialsIncluded,
            _ => true,
        };
    }

    // A structured-header item that is a token: the bare token before any parameters, lower-case; null when there is none.
    private static string? Token(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var item = value.Split(';')[0].Trim();
        return item.Length > 0 && !item.Contains(',') && !item.Contains(' ') ? item : null;
    }
}
