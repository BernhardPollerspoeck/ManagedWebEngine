using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>
/// WebAuthn (#1386): the engine's half of <c>navigator.credentials.create</c> and <c>get</c>. It guarantees that a
/// credential is only used for the page's own domain: the RP ID is the document's host or a registrable suffix of it (never
/// a public suffix, never for an IP address), the origin is https or localhost, and the clientDataJSON with the page's
/// challenge and origin is built here, so the host's authenticator only ever signs its SHA-256. A frame asks through its page;
/// create and get need the Permissions Policy features publickey-credentials-create and -get in the document (#1425), so a
/// cross-origin frame needs its iframe's allow attribute (#1426). There the RP ID stays the frame's own, the clientDataJSON
/// says crossOrigin true with the topOrigin, and create needs transient user activation, as in Chrome.
/// </summary>
internal sealed partial class ScriptRunner
{
    private static readonly TimeSpan DefaultWebAuthnTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxWebAuthnTimeout = TimeSpan.FromMinutes(10);

    private CancellationTokenSource? _webAuthnEnd;

    Task<ScriptCredential>? IScriptHost.WebAuthn(ScriptCredentialRequest request, ScriptCallback completion, CancellationToken abort)
    {
        if (_worker is not null)
        {
            return null;
        }

        var task = _disposed || _context is null
            ? Task.FromException<ScriptCredential>(new ScriptCredentialException("NotAllowedError", "The document is gone."))
            : WebAuthnAsync(_context, request, abort);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    IReadOnlyList<string>? IScriptHost.PolicyFeatures => _worker is null ? [.. PermissionsPolicy.Features.Keys] : null;

    bool IScriptHost.AllowsFeature(string feature, string? origin)
    {
        if (_worker is not null || BrowsingContext.PermissionsPolicyOf(_document) is not { } policy)
        {
            return false;
        }

        if (origin is null)
        {
            return policy.IsEnabled(feature);
        }

        return Url.TryParse(origin, null, out var url) && policy.IsEnabled(feature, url!.Origin);
    }

    private async Task<ScriptCredential> WebAuthnAsync(BrowsingContext context, ScriptCredentialRequest request, CancellationToken abort)
    {
        // Permissions Policy (#1425): create and get need their feature in the document; a cross-origin frame gets them only
        // through its iframe's allow attribute (the default allowlist is 'self').
        var feature = request.Operation switch
        {
            ScriptCredentialOperation.Create => "publickey-credentials-create",
            ScriptCredentialOperation.Get => "publickey-credentials-get",
            _ => null,
        };
        if (feature is not null && !BrowsingContext.FeatureEnabled(_document, feature))
        {
            throw Failure("NotAllowedError", $"The '{feature}' feature is not enabled in this document. Permissions Policy may be used "
                + "to delegate Web Authentication capabilities to cross-origin child frames.");
        }

        // sameOriginWithAncestors (WebAuthn 5.1.3, 5.1.4) false: the top-level origin goes into the client data (#1426).
        var topOrigin = TopOriginIfCrossOrigin(context);
        if (topOrigin is not null && request.Operation == ScriptCredentialOperation.Create && !context.Page.ConsumeActivation(context))
        {
            throw Failure("NotAllowedError", "A user activation is required to create a credential in a cross-origin iframe.");
        }

        var origin = _document.Origin;
        var url = _document.Url;
        var host = url.Host ?? "";
        if (origin.IsOpaque || !(url.Scheme == "https" || (url.Scheme == "http" && IsLocalhost(host))))
        {
            throw Failure("SecurityError", "WebAuthn needs an https origin (or localhost).");
        }

        if (PublicSuffixes.IsIpAddress(host))
        {
            throw Failure("SecurityError", "An IP address is not a valid RP ID.");
        }

        _webAuthnEnd ??= new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(abort, _webAuthnEnd.Token);
        var serializedOrigin = origin.Serialize();
        if (request.Operation == ScriptCredentialOperation.IsUserVerifyingPlatformAuthenticatorAvailable)
        {
            var availability = await context.Page.RequestWebAuthnAsync(id => new WebAuthnRequested(context.Page.Id, id,
                WebAuthnOperation.IsUserVerifyingPlatformAuthenticatorAvailable, serializedOrigin, host, []), DefaultWebAuthnTimeout, linked.Token);
            return new ScriptCredential([], [], null, [], null, null, [], null, null, 0, null, availability.Error is null && availability.Available);
        }

        if (request.Operation == ScriptCredentialOperation.IsConditionalMediationAvailable)
        {
            var availability = await context.Page.RequestWebAuthnAsync(id => new WebAuthnRequested(context.Page.Id, id,
                WebAuthnOperation.IsConditionalMediationAvailable, serializedOrigin, host, []), DefaultWebAuthnTimeout, linked.Token);
            return new ScriptCredential([], [], null, [], null, null, [], null, null, 0, null, availability.Error is null && availability.Available);
        }

        using var json = JsonDocument.Parse(request.OptionsJson);
        var options = json.RootElement;
        var create = request.Operation == ScriptCredentialOperation.Create;
        var conditional = request.Operation == ScriptCredentialOperation.ConditionalGet;
        var timeout = WebAuthnTimeout(options);
        var challenge = FromBase64Url(options.GetProperty("challenge").GetString()!);
        var clientData = ClientDataJson(create ? "webauthn.create" : "webauthn.get", challenge, serializedOrigin, topOrigin);
        var clientDataHash = SHA256.HashData(clientData);
        WebAuthnAnswered answer;
        if (create)
        {
            var rp = options.GetProperty("rp");
            var rpId = RpId(String(rp, "id"), host);
            var user = options.GetProperty("user");
            var userId = FromBase64Url(user.GetProperty("id").GetString()!);
            if (userId.Length is < 1 or > 64)
            {
                throw new ScriptCredentialException("TypeError", "user.id must be 1 to 64 bytes long.");
            }

            var parameters = options.GetProperty("pubKeyCredParams");
            var algorithms = parameters.EnumerateArray()
                .Where(p => p.GetProperty("type").GetString() == "public-key")
                .Select(p => (int)p.GetProperty("alg").GetDouble())
                .ToArray();
            if (parameters.GetArrayLength() == 0)
            {
                algorithms = [-7, -257];
            }
            else if (algorithms.Length == 0)
            {
                throw Failure("NotSupportedError", "None of pubKeyCredParams is a public-key type.");
            }

            var selection = options.GetProperty("authenticatorSelection");
            var residentKey = String(selection, "residentKey") is { } keyRequirement && keyRequirement is "required" or "preferred" or "discouraged"
                ? keyRequirement
                : selection.GetProperty("requireResidentKey").GetBoolean() ? "required" : "discouraged";
            var attachment = String(selection, "authenticatorAttachment") is { } kind && kind is "platform" or "cross-platform" ? kind : null;
            var attestation = String(options, "attestation") is { } wanted && wanted is "indirect" or "direct" or "enterprise" ? wanted : "none";
            var credProps = options.GetProperty("extensions").GetProperty("credProps").GetBoolean();
            answer = await context.Page.RequestWebAuthnAsync(id => new WebAuthnRequested(context.Page.Id, id, WebAuthnOperation.Create,
                serializedOrigin, rpId, clientDataHash, String(rp, "name") ?? "", userId, String(user, "name") ?? "",
                String(user, "displayName") ?? "", algorithms, Descriptors(options, "excludeCredentials"), residentKey,
                Verification(String(selection, "userVerification")), attachment, attestation, (int)timeout.TotalMilliseconds, credProps, clientData),
                timeout, linked.Token, modal: true);
        }
        else
        {
            var rpId = RpId(String(options, "rpId"), host);
            answer = await context.Page.RequestWebAuthnAsync(id => new WebAuthnRequested(context.Page.Id, id, WebAuthnOperation.Get,
                serializedOrigin, rpId, clientDataHash, Credentials: Descriptors(options, "allowCredentials"),
                UserVerification: Verification(String(options, "userVerification")), TimeoutMs: (int)timeout.TotalMilliseconds,
                ClientDataJson: clientData, Conditional: conditional),
                timeout, linked.Token, modal: !conditional, conditional: conditional ? _document : null, conditionalRpId: rpId);
        }

        if (answer.Error is { } error)
        {
            throw Failure(error, answer.ErrorMessage);
        }

        var transports = TransportNames(answer.Transports);
        if (!create)
        {
            return new ScriptCredential(answer.CredentialId ?? [], clientData, null, answer.AuthenticatorData ?? [], answer.Signature ?? [],
                answer.UserHandle is { Length: > 0 } handle ? handle : null, transports, answer.Attachment, null, 0, null);
        }

        try
        {
            var attestationObject = Cbor.Decode(answer.AttestationObject ?? []) as CborMap ?? throw new FormatException("No CBOR map.");
            var authenticatorData = attestationObject.Get("authData") as byte[] ?? throw new FormatException("No authData.");
            var parsed = AuthenticatorData.Parse(authenticatorData);
            var key = parsed.CredentialPublicKey ?? throw new FormatException("No attested credential data.");
            var algorithm = key.Get(3) is long alg ? (int)alg : 0;
            return new ScriptCredential(answer.CredentialId ?? parsed.CredentialId!, clientData, answer.AttestationObject, authenticatorData, null,
                null, transports, answer.Attachment, SubjectPublicKeyInfo(key), algorithm, answer.ResidentKey);
        }
        catch (FormatException exception)
        {
            throw Failure("NotAllowedError", "The authenticator's attestation object is malformed: " + exception.Message);
        }
    }

    // The document ends (navigation, close): its pending WebAuthn operation is cancelled at the host.
    private void EndWebAuthn() => _webAuthnEnd?.Cancel();

    private static ScriptCredentialException Failure(string name, string message) => new(name, message);

    private static bool IsLocalhost(string host) => host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal);

    /// <summary>
    /// The RP ID of a request (WebAuthn 5.1.3 step 8, 5.1.4 step 8): the origin's host by default; else it must equal the
    /// host or be a registrable domain suffix of it that is not a public suffix (SecurityError otherwise).
    /// </summary>
    internal static string RpId(string? requested, string host)
    {
        if (requested is null)
        {
            return host;
        }

        var rpId = requested.ToLowerInvariant();
        if (rpId == host || (host.EndsWith("." + rpId, StringComparison.Ordinal) && !PublicSuffixes.IsPublicSuffix(rpId)
                && !PublicSuffixes.IsIpAddress(rpId)))
        {
            return rpId;
        }

        throw Failure("SecurityError", $"The relying party ID '{requested}' is not a registrable domain suffix of, nor equal to, the current domain.");
    }

    /// <summary>
    /// The clientDataJSON (WebAuthn 5.8.1.1): type, challenge, origin and crossOrigin in this order, and with a
    /// <paramref name="topOrigin"/> (a cross-origin frame, #1426) crossOrigin true and the topOrigin after it.
    /// </summary>
    internal static byte[] ClientDataJson(string type, byte[] challenge, string origin, string? topOrigin = null) => Encoding.UTF8.GetBytes(
        $"{{\"type\":{JsonSerializer.Serialize(type)},\"challenge\":{JsonSerializer.Serialize(ToBase64Url(challenge))},"
        + $"\"origin\":{JsonSerializer.Serialize(origin)},"
        + (topOrigin is null ? "\"crossOrigin\":false}" : $"\"crossOrigin\":true,\"topOrigin\":{JsonSerializer.Serialize(topOrigin)}}}"));

    /// <summary>
    /// The serialized top-level origin when the document is not same-origin with all its ancestors (#1426), null when it is: a
    /// remote frame's page (a cross-site iframe in a renderer of its own) always is, with the top-level origin the process
    /// manager named (<see cref="Page.EmbedderTopOrigin"/>); in the page's own process every ancestor's document is compared.
    /// </summary>
    private string? TopOriginIfCrossOrigin(BrowsingContext context)
    {
        if (context.Page.EmbedderTopOrigin is { } embedder)
        {
            return embedder;
        }

        for (var ancestor = context.Parent; ancestor is not null; ancestor = ancestor.Parent)
        {
            if (ancestor.Document is not { } document || !document.Origin.IsSameOrigin(_document.Origin))
            {
                return context.Page.Top.Document is { } top
                    ? top.Origin.Serialize()
                    : throw Failure("NotAllowedError", "The top-level document is gone.");
            }
        }

        return null;
    }

    private static TimeSpan WebAuthnTimeout(JsonElement options)
    {
        if (!options.TryGetProperty("timeout", out var value) || value.ValueKind != JsonValueKind.Number || !(value.GetDouble() > 0))
        {
            return DefaultWebAuthnTimeout;
        }

        var timeout = TimeSpan.FromMilliseconds(Math.Min(value.GetDouble(), MaxWebAuthnTimeout.TotalMilliseconds));
        return timeout;
    }

    private static string Verification(string? requested) => requested is "required" or "discouraged" ? requested : "preferred";

    private static string? String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static WebAuthnCredentialDescriptor[] Descriptors(JsonElement options, string name) =>
        [.. options.GetProperty(name).EnumerateArray()
            .Where(d => d.GetProperty("type").GetString() == "public-key")
            .Select(d => new WebAuthnCredentialDescriptor(FromBase64Url(d.GetProperty("id").GetString()!),
                d.GetProperty("transports").EnumerateArray().Aggregate(WebAuthnTransports.None, (all, t) => all | Transport(t.GetString()))))];

    private static WebAuthnTransports Transport(string? name) => name switch
    {
        "usb" => WebAuthnTransports.Usb,
        "nfc" => WebAuthnTransports.Nfc,
        "ble" => WebAuthnTransports.Ble,
        "smart-card" => WebAuthnTransports.SmartCard,
        "hybrid" => WebAuthnTransports.Hybrid,
        "internal" => WebAuthnTransports.Internal,
        _ => WebAuthnTransports.None,
    };

    // getTransports() is sorted (WebAuthn 5.2.1).
    private static string[] TransportNames(WebAuthnTransports transports) =>
        [.. new[] { "ble", "hybrid", "internal", "nfc", "smart-card", "usb" }.Where(name => (transports & Transport(name)) != 0)];

    /// <summary>The COSE key (RFC 9053) as SubjectPublicKeyInfo: EC2 P-256/384/521, RSA and Ed25519; null for others.</summary>
    internal static byte[]? SubjectPublicKeyInfo(CborMap key)
    {
        switch (key.Get(1))
        {
            case 2L when key.Get(-2) is byte[] x && key.Get(-3) is byte[] y:
                var curve = key.Get(-1) switch
                {
                    1L => ECCurve.NamedCurves.nistP256,
                    2L => ECCurve.NamedCurves.nistP384,
                    3L => ECCurve.NamedCurves.nistP521,
                    _ => (ECCurve?)null,
                };
                if (curve is null)
                {
                    return null;
                }

                using (var ec = ECDsa.Create(new ECParameters { Curve = curve.Value, Q = new ECPoint { X = x, Y = y } }))
                {
                    return ec.ExportSubjectPublicKeyInfo();
                }

            case 3L when key.Get(-1) is byte[] n && key.Get(-2) is byte[] e:
                using (var rsa = RSA.Create(new RSAParameters { Modulus = n, Exponent = e }))
                {
                    return rsa.ExportSubjectPublicKeyInfo();
                }

            case 1L when key.Get(-1) is 6L && key.Get(-2) is byte[] { Length: 32 } ed:
                return [0x30, 0x2a, 0x30, 0x05, 0x06, 0x03, 0x2b, 0x65, 0x70, 0x03, 0x21, 0x00, .. ed];
            default:
                return null;
        }
    }

    private static string ToBase64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
    }
}
