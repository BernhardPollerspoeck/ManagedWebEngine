using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>
/// The allowlist of a policy-controlled feature (Permissions Policy): every origin (<c>*</c>) or a set of origins. An empty
/// set matches no origin (<c>()</c>, <c>'none'</c>).
/// </summary>
public sealed class PermissionsAllowlist
{
    private PermissionsAllowlist(bool all, IReadOnlyList<Origin> origins)
    {
        All = all;
        Origins = origins;
    }

    /// <summary><c>*</c>: every origin.</summary>
    public static PermissionsAllowlist Everyone { get; } = new(true, []);

    /// <summary>The empty allowlist: no origin.</summary>
    public static PermissionsAllowlist Nobody { get; } = new(false, []);

    /// <summary>The allowlist of exactly these origins.</summary>
    public static PermissionsAllowlist Of(IEnumerable<Origin> origins) => new(false, [.. origins.DistinctBy(o => o)]);

    public bool All { get; }

    public IReadOnlyList<Origin> Origins { get; }

    /// <summary>Whether the allowlist matches <paramref name="origin"/> (<c>*</c> matches every origin, a set its same-origin members).</summary>
    public bool Matches(Origin origin) => All || Origins.Any(each => each.IsSameOrigin(origin));

    /// <summary>The origins both allowlists match.</summary>
    public PermissionsAllowlist Intersect(PermissionsAllowlist other) =>
        All ? other : other.All ? this : Of(Origins.Where(other.Matches));
}

/// <summary>
/// Permissions Policy as Chrome applies it (W3C Permissions Policy; HTML's iframe <c>allow</c> and <c>allowfullscreen</c>):
/// the policy of a document is the policy it inherits from its container (the document around its iframe and the iframe's
/// container policy, or for a top-level document none) and the policy its <c>Permissions-Policy</c> response header declares.
/// A feature is enabled in a document for an origin when the inherited policy does not disable it and the declared
/// allowlist, else the feature's default allowlist (<c>'self'</c> or <c>*</c>, as Chrome's), matches the origin.
/// Unknown features are ignored, as in Chrome. The legacy <c>Feature-Policy</c> header is not read (Chrome no longer
/// applies it when a <c>Permissions-Policy</c> header is present, and treats it as a report-only hint otherwise).
/// </summary>
public sealed class PermissionsPolicy
{
    /// <summary>
    /// The policy-controlled features the engine knows (<c>document.featurePolicy.features()</c>) with Chrome's default
    /// allowlist: true for <c>*</c>, false for <c>'self'</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, bool> Features { get; } = new SortedDictionary<string, bool>(StringComparer.Ordinal)
    {
        ["accelerometer"] = false,
        ["attribution-reporting"] = true,
        ["autoplay"] = false,
        ["bluetooth"] = false,
        ["browsing-topics"] = true,
        ["camera"] = false,
        ["ch-ua"] = true,
        ["ch-ua-mobile"] = true,
        ["ch-ua-platform"] = true,
        ["clipboard-read"] = false,
        ["clipboard-write"] = false,
        ["compute-pressure"] = false,
        ["cross-origin-isolated"] = false,
        ["display-capture"] = false,
        ["encrypted-media"] = false,
        ["fullscreen"] = false,
        ["geolocation"] = false,
        ["gyroscope"] = false,
        ["hid"] = false,
        ["identity-credentials-get"] = false,
        ["idle-detection"] = false,
        ["join-ad-interest-group"] = true,
        ["keyboard-map"] = false,
        ["local-fonts"] = false,
        ["magnetometer"] = false,
        ["microphone"] = false,
        ["midi"] = false,
        ["otp-credentials"] = false,
        ["payment"] = false,
        ["picture-in-picture"] = true,
        ["private-aggregation"] = true,
        ["private-state-token-issuance"] = false,
        ["private-state-token-redemption"] = false,
        ["publickey-credentials-create"] = false,
        ["publickey-credentials-get"] = false,
        ["run-ad-auction"] = true,
        ["screen-wake-lock"] = false,
        ["serial"] = false,
        ["shared-storage"] = true,
        ["shared-storage-select-url"] = true,
        ["storage-access"] = true,
        ["sync-xhr"] = true,
        ["unload"] = true,
        ["usb"] = false,
        ["web-share"] = false,
        ["window-management"] = false,
        ["xr-spatial-tracking"] = false,
    };

    private readonly IReadOnlySet<string> _inheritedDisabled;
    private readonly IReadOnlyDictionary<string, PermissionsAllowlist> _declared;

    private PermissionsPolicy(Origin origin, IReadOnlySet<string> inheritedDisabled, IReadOnlyDictionary<string, PermissionsAllowlist> declared)
    {
        Origin = origin;
        _inheritedDisabled = inheritedDisabled;
        _declared = declared;
    }

    /// <summary>The origin of the document the policy belongs to.</summary>
    public Origin Origin { get; }

    /// <summary>
    /// The policy of a document at <paramref name="origin"/> (Permissions Policy, "create a Permissions Policy for a navigable
    /// from response"): <paramref name="inherited"/> is what its container passes down (<see cref="ForFrame"/>; null for a
    /// top-level document: nothing is disabled), a feature whose inherited allowlist does not match the origin is disabled;
    /// <paramref name="header"/> is the document's <c>Permissions-Policy</c> response header (null: none).
    /// </summary>
    public static PermissionsPolicy Create(Origin origin, IReadOnlyDictionary<string, PermissionsAllowlist>? inherited, string? header)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var disabled = new HashSet<string>(StringComparer.Ordinal);
        if (inherited is not null)
        {
            foreach (var (feature, allowlist) in inherited)
            {
                if (!allowlist.Matches(origin))
                {
                    disabled.Add(feature);
                }
            }
        }

        return new PermissionsPolicy(origin, disabled, ParseHeader(header, origin));
    }

    /// <summary>Whether <paramref name="feature"/> is enabled in the document for its own origin.</summary>
    public bool IsEnabled(string feature) => IsEnabled(feature, Origin);

    /// <summary>
    /// "Is feature enabled in document for origin": false for an unknown feature, a feature the inherited policy disables, or
    /// one whose declared allowlist (else its default allowlist) does not match <paramref name="origin"/>.
    /// </summary>
    public bool IsEnabled(string feature, Origin origin) => Allowlist(feature).Matches(origin);

    /// <summary>
    /// The allowlist the document applies to <paramref name="feature"/>: none if unknown or disabled by the inherited policy,
    /// else the declared one, else the default (<c>*</c>, or <c>'self'</c>: the document's origin).
    /// </summary>
    public PermissionsAllowlist Allowlist(string feature)
    {
        if (!Features.TryGetValue(feature, out var everyone) || _inheritedDisabled.Contains(feature))
        {
            return PermissionsAllowlist.Nobody;
        }

        return _declared.TryGetValue(feature, out var declared) ? declared
            : everyone ? PermissionsAllowlist.Everyone : PermissionsAllowlist.Of([Origin]);
    }

    /// <summary>
    /// What this document passes down to the document of one of its iframes ("define an inherited policy for feature in
    /// container at origin", Chrome's InheritedValueForFeature), per known feature as one allowlist the child's origin must
    /// match: the feature must not be disabled here for this document's own origin nor for the child's origin (the
    /// declared allowlist, without the default), and the iframe's container policy (<paramref name="containerPolicy"/>,
    /// <see cref="ParseContainerPolicy"/>) must match it where it declares the feature, else the feature's default allowlist
    /// (<c>*</c>, or <c>'self'</c>: this document's origin).
    /// </summary>
    public IReadOnlyDictionary<string, PermissionsAllowlist> ForFrame(IReadOnlyDictionary<string, PermissionsAllowlist> containerPolicy)
    {
        ArgumentNullException.ThrowIfNull(containerPolicy);
        var result = new SortedDictionary<string, PermissionsAllowlist>(StringComparer.Ordinal);
        foreach (var (feature, everyone) in Features)
        {
            var here = _inheritedDisabled.Contains(feature) ? PermissionsAllowlist.Nobody
                : _declared.TryGetValue(feature, out var declared) ? declared : PermissionsAllowlist.Everyone;
            var allowlist = here.Matches(Origin) ? here : PermissionsAllowlist.Nobody;
            result[feature] = allowlist.Intersect(containerPolicy.TryGetValue(feature, out var container) ? container
                : everyone ? PermissionsAllowlist.Everyone : PermissionsAllowlist.Of([Origin]));
        }

        return result;
    }

    /// <summary>
    /// The container policy of an iframe (HTML, "process permissions policy attributes"): the directives of its
    /// <paramref name="allow"/> attribute (<c>feature [allowlist]; ...</c>, the first directive of a feature wins; an empty
    /// allowlist is <c>'src'</c>; <c>*</c>, <c>'self'</c> (<paramref name="self"/>, the origin of the document around the
    /// iframe), <c>'src'</c> (<paramref name="src"/>, the origin the iframe's src or srcdoc declares), <c>'none'</c> and
    /// origins), then <c>allowfullscreen</c>: fullscreen for <c>*</c> unless allow names it. Unknown features are ignored.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionsAllowlist> ParseContainerPolicy(string? allow, bool allowFullscreen, Origin self, Origin src)
    {
        ArgumentNullException.ThrowIfNull(self);
        ArgumentNullException.ThrowIfNull(src);
        var policy = new Dictionary<string, PermissionsAllowlist>(StringComparer.Ordinal);
        foreach (var directive in (allow ?? string.Empty).Split(';'))
        {
            var tokens = directive.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0 || !Features.ContainsKey(tokens[0]) || policy.ContainsKey(tokens[0]))
            {
                continue;
            }

            if (tokens.Length == 1)
            {
                policy[tokens[0]] = PermissionsAllowlist.Of([src]);
                continue;
            }

            var all = false;
            var origins = new List<Origin>();
            foreach (var token in tokens.Skip(1))
            {
                switch (token.ToLowerInvariant())
                {
                    case "*":
                        all = true;
                        break;
                    case "'self'":
                        origins.Add(self);
                        break;
                    case "'src'":
                        origins.Add(src);
                        break;
                    case "'none'":
                        break;
                    default:
                        if (OriginOf(token) is { } origin)
                        {
                            origins.Add(origin);
                        }

                        break;
                }
            }

            policy[tokens[0]] = all ? PermissionsAllowlist.Everyone : PermissionsAllowlist.Of(origins);
        }

        if (allowFullscreen)
        {
            policy.TryAdd("fullscreen", PermissionsAllowlist.Everyone);
        }

        return policy;
    }

    /// <summary>
    /// The <c>Permissions-Policy</c> header (a structured field dictionary, RFC 8941): per known feature its allowlist, from
    /// the token <c>*</c>, the token <c>self</c> (<paramref name="self"/>), an origin as a string, or an inner list of these
    /// (<c>()</c> is empty). A header that is no valid dictionary declares nothing; members of unknown features, parameters
    /// and items of other kinds are ignored; a later member of a feature replaces an earlier one.
    /// </summary>
    public static IReadOnlyDictionary<string, PermissionsAllowlist> ParseHeader(string? header, Origin self)
    {
        var policy = new Dictionary<string, PermissionsAllowlist>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(header) || StructuredFields.ParseDictionary(header) is not { } members)
        {
            return policy;
        }

        foreach (var (key, value) in members)
        {
            if (!Features.ContainsKey(key))
            {
                continue;
            }

            var items = value as List<object> ?? [value];
            var all = false;
            var origins = new List<Origin>();
            foreach (var item in items)
            {
                switch (item)
                {
                    case StructuredFields.Token { Value: "*" }:
                        all = true;
                        break;
                    case StructuredFields.Token { Value: "self" }:
                        origins.Add(self);
                        break;
                    case string text when OriginOf(text) is { } origin:
                        origins.Add(origin);
                        break;
                }
            }

            policy[key] = all ? PermissionsAllowlist.Everyone : PermissionsAllowlist.Of(origins);
        }

        return policy;
    }

    /// <summary>
    /// An inherited policy (<see cref="ForFrame"/>) as the text of a <c>Permissions-Policy</c> header, which
    /// <see cref="ParseHeader"/> reads back, to hand it to a frame in another process. Opaque origins cannot be written
    /// and are left out (the frame's document then does not match them).
    /// </summary>
    public static string Serialize(IReadOnlyDictionary<string, PermissionsAllowlist> policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var text = new StringBuilder();
        foreach (var (feature, allowlist) in policy)
        {
            if (text.Length > 0)
            {
                text.Append(", ");
            }

            text.Append(feature).Append('=');
            if (allowlist.All)
            {
                text.Append('*');
                continue;
            }

            text.Append('(').AppendJoin(' ', allowlist.Origins.Where(o => !o.IsOpaque).Select(o => "\"" + o.Serialize() + "\"")).Append(')');
        }

        return text.ToString();
    }

    private static Origin? OriginOf(string text)
    {
        if (text.StartsWith('\'') || !Url.TryParse(text, null, out var url) || url!.Origin is not { IsOpaque: false } origin)
        {
            return null;
        }

        return origin;
    }
}
