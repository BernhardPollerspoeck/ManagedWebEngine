using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Virtual;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp;

/// <summary>
/// The WebAuthn domain of one page target (#1428): virtual authenticators as in Chrome. While the domain is enabled and has
/// an authenticator, the page's WebAuthn requests go to them instead of failing with NotAllowedError: a registration to the
/// first authenticator (in the order they were added) whose transport fits the requested attachment ("platform": internal,
/// "cross-platform": the others), a sign-in to the first that holds a matching credential (else the first). An operation
/// waits without blocking the target's messages, and ends when the engine cancels it. WebAuthn.disable removes every
/// authenticator. State is guarded by the browser's lock.
/// </summary>
internal sealed class CdpWebAuthn(CdpBrowser browser, CdpTarget target)
{
    private const int InvalidParams = -32602;
    private readonly List<(string Id, VirtualAuthenticator Authenticator)> _authenticators = [];
    private readonly Dictionary<long, CancellationTokenSource> _operations = [];
    private bool _enabled;

    /// <summary>The domain's commands; a session's WebAuthnEnabled is set by the caller.</summary>
    public JsonObject Dispatch(string method, JsonObject parameters)
    {
        switch (method)
        {
            case "WebAuthn.enable":
                lock (browser.Gate)
                {
                    _enabled = true;
                }

                return [];

            case "WebAuthn.disable":
                lock (browser.Gate)
                {
                    _enabled = false;
                    _authenticators.Clear();
                }

                return [];

            case "WebAuthn.addVirtualAuthenticator":
                return new JsonObject { ["authenticatorId"] = Add(parameters["options"] as JsonObject
                    ?? throw new CdpException(InvalidParams, "Invalid parameters: 'options' is required.")) };

            case "WebAuthn.removeVirtualAuthenticator":
                var removeId = CdpClient.RequiredString(parameters, "authenticatorId");
                lock (browser.Gate)
                {
                    if (_authenticators.RemoveAll(a => a.Id == removeId) == 0)
                    {
                        throw NoAuthenticator();
                    }
                }

                return [];

            case "WebAuthn.addCredential":
                AddCredential(Find(parameters), parameters["credential"] as JsonObject
                    ?? throw new CdpException(InvalidParams, "Invalid parameters: 'credential' is required."));
                return [];

            case "WebAuthn.getCredentials":
                return new JsonObject { ["credentials"] = new JsonArray([.. Find(parameters).Credentials.Select(CredentialJson)]) };

            case "WebAuthn.getCredential":
                var credential = Find(parameters).GetCredential(CredentialId(parameters))
                    ?? throw new CdpException(InvalidParams, "Could not find a credential matching the ID");
                return new JsonObject { ["credential"] = CredentialJson(credential) };

            case "WebAuthn.removeCredential":
                if (!Find(parameters).RemoveCredential(CredentialId(parameters)))
                {
                    throw new CdpException(InvalidParams, "Could not find a credential matching the ID");
                }

                return [];

            case "WebAuthn.clearCredentials":
                Find(parameters).ClearCredentials();
                return [];

            case "WebAuthn.setUserVerified":
                Find(parameters).IsUserVerified = parameters["isUserVerified"]?.GetValue<bool>()
                    ?? throw new CdpException(InvalidParams, "Invalid parameters: 'isUserVerified' is required.");
                return [];

            case "WebAuthn.setAutomaticPresenceSimulation":
                Find(parameters).AutomaticPresenceSimulation = parameters["enabled"]?.GetValue<bool>()
                    ?? throw new CdpException(InvalidParams, "Invalid parameters: 'enabled' is required.");
                return [];

            default:
                throw new CdpException(-32601, $"'{method}' wasn't found");
        }
    }

    /// <summary>
    /// Answers a WebAuthn request of the page: with the virtual authenticators while the domain is enabled and has one,
    /// otherwise NotAllowedError (false for the availability). No answer goes out for a request the engine cancelled.
    /// </summary>
    public async Task AnswerAsync(WebAuthnRequested request)
    {
        using var cancel = new CancellationTokenSource();
        List<VirtualAuthenticator> authenticators;
        lock (browser.Gate)
        {
            authenticators = _enabled ? [.. _authenticators.Select(a => a.Authenticator)] : [];
            _operations[request.RequestId] = cancel;
        }

        WebAuthnAnswered answer;
        try
        {
            answer = await AnswerAsync(authenticators, request, cancel.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (browser.Gate)
            {
                _operations.Remove(request.RequestId);
            }
        }

        if (!cancel.IsCancellationRequested)
        {
            await browser.Engine.SendAsync(answer).ConfigureAwait(false);
        }
    }

    /// <summary>The engine no longer waits for the request (abort, timeout, navigation): its operation ends without an answer.</summary>
    public void Cancel(long requestId)
    {
        CancellationTokenSource? cancel;
        lock (browser.Gate)
        {
            _operations.Remove(requestId, out cancel);
        }

        cancel?.Cancel();
    }

    /// <summary>The target is gone: every operation ends.</summary>
    public void Close()
    {
        List<CancellationTokenSource> operations;
        lock (browser.Gate)
        {
            operations = [.. _operations.Values];
            _operations.Clear();
            _authenticators.Clear();
            _enabled = false;
        }

        operations.ForEach(operation => operation.Cancel());
    }

    private string Add(JsonObject options)
    {
        lock (browser.Gate)
        {
            if (!_enabled)
            {
                throw new CdpException(-32000, "The Virtual Authenticator Environment has not been enabled for this session");
            }
        }

        foreach (var unsupported in new[] { "hasLargeBlob", "hasCredBlob", "hasMinPinLength", "hasPrf" })
        {
            if (options[unsupported]?.GetValue<bool>() == true)
            {
                throw new CdpException(InvalidParams, $"The virtual authenticator does not support {unsupported}.");
            }
        }

        if (CdpClient.String(options, "ctap2Version") is { } version && version != "ctap2_0" && version != "ctap2_1")
        {
            throw new CdpException(InvalidParams, $"Unknown ctap2Version \"{version}\".");
        }

        VirtualAuthenticator authenticator;
        try
        {
            authenticator = new VirtualAuthenticator(new VirtualAuthenticatorOptions
            {
                Protocol = CdpClient.RequiredString(options, "protocol") switch
                {
                    "ctap2" => VirtualAuthenticatorProtocol.Ctap2,
                    "u2f" => VirtualAuthenticatorProtocol.U2f,
                    var other => throw new CdpException(InvalidParams, $"Unknown authenticator protocol \"{other}\"."),
                },
                Transport = CdpClient.RequiredString(options, "transport"),
                HasResidentKey = options["hasResidentKey"]?.GetValue<bool>() ?? false,
                HasUserVerification = options["hasUserVerification"]?.GetValue<bool>() ?? false,
                IsUserVerified = options["isUserVerified"]?.GetValue<bool>() ?? false,
                AutomaticPresenceSimulation = options["automaticPresenceSimulation"]?.GetValue<bool>() ?? true,
            });
        }
        catch (ArgumentException exception)
        {
            throw new CdpException(InvalidParams, exception.Message.Split(" (Parameter", 2)[0]);
        }

        var id = CdpBrowser.NewId();
        authenticator.CredentialAdded += credential => Emit("WebAuthn.credentialAdded", id, credential);
        authenticator.CredentialAsserted += credential => Emit("WebAuthn.credentialAsserted", id, credential);
        lock (browser.Gate)
        {
            _authenticators.Add((id, authenticator));
        }

        return id;
    }

    private void Emit(string method, string authenticatorId, VirtualCredential credential) =>
        browser.EmitPageEvent(target, method, new JsonObject { ["authenticatorId"] = authenticatorId, ["credential"] = CredentialJson(credential) });

    private VirtualAuthenticator Find(JsonObject parameters)
    {
        var id = CdpClient.RequiredString(parameters, "authenticatorId");
        lock (browser.Gate)
        {
            return _authenticators.FirstOrDefault(a => a.Id == id).Authenticator ?? throw NoAuthenticator();
        }
    }

    private static CdpException NoAuthenticator() => new(InvalidParams, "Could not find a virtual authenticator matching the ID");

    private static byte[] CredentialId(JsonObject parameters) => Binary(CdpClient.RequiredString(parameters, "credentialId"), "credentialId");

    // CDP's binary values are base64 (standard alphabet).
    private static byte[] Binary(string value, string name)
    {
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException)
        {
            throw new CdpException(InvalidParams, $"Invalid parameters: '{name}' is not base64.");
        }
    }

    private static JsonObject CredentialJson(VirtualCredential credential)
    {
        var json = new JsonObject
        {
            ["credentialId"] = Convert.ToBase64String(credential.Id),
            ["isResidentCredential"] = credential.IsResident,
            ["rpId"] = credential.RpId,
            ["privateKey"] = Convert.ToBase64String(credential.PrivateKey.ExportPkcs8PrivateKey()),
            ["signCount"] = credential.SignCount,
        };
        if (credential.UserHandle is { } userHandle)
        {
            json["userHandle"] = Convert.ToBase64String(userHandle);
        }

        if (credential.UserName.Length > 0)
        {
            json["userName"] = credential.UserName;
        }

        if (credential.UserDisplayName.Length > 0)
        {
            json["userDisplayName"] = credential.UserDisplayName;
        }

        return json;
    }

    private static async Task<WebAuthnAnswered> AnswerAsync(List<VirtualAuthenticator> authenticators, WebAuthnRequested request,
        CancellationToken cancellationToken)
    {
        var (page, id) = (request.Page, request.RequestId);
        if (request.Operation == WebAuthnOperation.IsUserVerifyingPlatformAuthenticatorAvailable)
        {
            var available = false;
            foreach (var authenticator in authenticators)
            {
                available |= await authenticator.IsUserVerifyingPlatformAuthenticatorAvailableAsync(cancellationToken).ConfigureAwait(false);
            }

            return new WebAuthnAnswered(page, id, Available: available);
        }

        var credentials = (request.Credentials ?? []).Select(c => new CredentialDescriptor(c.Id, TransportNames(c.Transports))).ToArray();
        var chosen = request.Operation == WebAuthnOperation.Create
            ? authenticators.FirstOrDefault(a => request.Attachment is null || (request.Attachment == "platform") == (a.Options.Transport == "internal"))
            : authenticators.FirstOrDefault(a => a.HoldsCredentialFor(request.RpId, credentials)) ?? authenticators.FirstOrDefault();
        if (chosen is null)
        {
            return new WebAuthnAnswered(page, id, "NotAllowedError", "No authenticator is available.");
        }

        try
        {
            var timeout = TimeSpan.FromMilliseconds(request.TimeoutMs);
            if (request.Operation == WebAuthnOperation.Create)
            {
                var made = await chosen.MakeCredentialAsync(new MakeCredentialRequest(
                    new RelyingParty(request.RpId, request.RpName), new UserEntity(request.UserId ?? [], request.UserName, request.UserDisplayName),
                    request.ClientDataHash, request.Algorithms ?? [], credentials,
                    new AuthenticatorSelection(Requirement<ResidentKeyRequirement>(request.ResidentKey),
                        Requirement<UserVerificationRequirement>(request.UserVerification), null),
                    Enum.TryParse<AttestationPreference>(request.Attestation, true, out var attestation) ? attestation : AttestationPreference.None,
                    timeout, request.CredProps, request.ClientDataJson), cancellationToken).ConfigureAwait(false);
                return new WebAuthnAnswered(page, id, CredentialId: made.CredentialId, AttestationObject: made.AttestationObject,
                    Transports: Transports(made.Transports), Attachment: AttachmentName(made.Attachment),
                    ResidentKey: request.CredProps ? made.ResidentKey : null);
            }

            var assertion = await chosen.GetAssertionAsync(new GetAssertionRequest(request.RpId, request.ClientDataHash, credentials,
                Requirement<UserVerificationRequirement>(request.UserVerification), timeout, request.ClientDataJson), cancellationToken)
                .ConfigureAwait(false);
            return new WebAuthnAnswered(page, id, CredentialId: assertion.CredentialId, AuthenticatorData: assertion.AuthenticatorData,
                Signature: assertion.Signature, UserHandle: assertion.UserHandle, Attachment: AttachmentName(assertion.Attachment));
        }
        catch (AuthenticatorException exception)
        {
            return new WebAuthnAnswered(page, id, exception.DomExceptionName, exception.Message);
        }
        catch (OperationCanceledException)
        {
            return new WebAuthnAnswered(page, id, "AbortError", "The operation was aborted.");
        }

        static T Requirement<T>(string value) where T : struct, Enum => Enum.TryParse<T>(value, true, out var parsed) ? parsed : default;

        static string? AttachmentName(AuthenticatorAttachment? value) => value switch
        {
            AuthenticatorAttachment.Platform => "platform",
            AuthenticatorAttachment.CrossPlatform => "cross-platform",
            _ => null,
        };
    }

    private static readonly (WebAuthnTransports Flag, string Name)[] TransportTable =
    [
        (WebAuthnTransports.Usb, "usb"), (WebAuthnTransports.Nfc, "nfc"), (WebAuthnTransports.Ble, "ble"),
        (WebAuthnTransports.SmartCard, "smart-card"), (WebAuthnTransports.Hybrid, "hybrid"), (WebAuthnTransports.Internal, "internal"),
    ];

    private static string[] TransportNames(WebAuthnTransports transports) =>
        [.. TransportTable.Where(t => (transports & t.Flag) != 0).Select(t => t.Name)];

    private static WebAuthnTransports Transports(IEnumerable<string> names) =>
        names.Aggregate(WebAuthnTransports.None, (all, name) => all | TransportTable.FirstOrDefault(t => t.Name == name).Flag);

    // WebAuthn.addCredential's credential: base64 ID, user handle and PKCS#8 private key (P-256 only).
    private static void AddCredential(VirtualAuthenticator authenticator, JsonObject credential)
    {
        var id = Convert.FromBase64String(CdpClient.RequiredString(credential, "credentialId"));
        var rpId = CdpClient.String(credential, "rpId") is { Length: > 0 } rp
            ? rp
            : throw new CdpException(-32602, "Invalid parameters: 'rpId' is required.");
        var key = ECDsa.Create();
        try
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(CdpClient.RequiredString(credential, "privateKey")), out _);
            if (key.KeySize != 256)
            {
                throw new CryptographicException("Only P-256 keys are supported.");
            }
        }
        catch (CryptographicException exception)
        {
            key.Dispose();
            throw new CdpException(-32602, $"The private key is not an ES256 key in PKCS#8: {exception.Message}");
        }

        try
        {
            authenticator.AddCredential(new VirtualCredential(id, rpId, key,
                CdpClient.String(credential, "userHandle") is { } handle ? Convert.FromBase64String(handle) : null,
                credential["isResidentCredential"]?.GetValue<bool>() ?? false,
                (uint)(CdpClient.Number(credential, "signCount") ?? 0),
                CdpClient.String(credential, "userName") ?? string.Empty, CdpClient.String(credential, "userDisplayName") ?? string.Empty));
        }
        catch (ArgumentException exception)
        {
            throw new CdpException(-32602, exception.Message.Split(" (Parameter", 2)[0]);
        }
    }
}
