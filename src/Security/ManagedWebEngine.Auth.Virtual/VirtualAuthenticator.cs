using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ManagedWebEngine.Auth.Virtual;

/// <summary>The protocol a virtual authenticator speaks: CTAP2 (resident keys and user verification possible) or U2F (neither).</summary>
public enum VirtualAuthenticatorProtocol { Ctap2, U2f }

/// <summary>
/// The options of a <see cref="VirtualAuthenticator"/>, as the CDP WebAuthn domain's VirtualAuthenticatorOptions: Transport is
/// "usb", "nfc", "ble", "cable" or "internal" (internal: a platform authenticator, else a roaming one); U2F allows only
/// usb, nfc and ble and neither resident keys nor user verification.
/// </summary>
public sealed record VirtualAuthenticatorOptions
{
    public VirtualAuthenticatorProtocol Protocol { get; init; } = VirtualAuthenticatorProtocol.Ctap2;

    public string Transport { get; init; } = "usb";

    /// <summary>The authenticator can hold discoverable (resident) credentials.</summary>
    public bool HasResidentKey { get; init; }

    /// <summary>The authenticator can verify the user (PIN, biometrics).</summary>
    public bool HasUserVerification { get; init; }

    /// <summary>The user verification succeeds (only with <see cref="HasUserVerification"/>); changeable later.</summary>
    public bool IsUserVerified { get; init; }

    /// <summary>The user's presence (the touch) is given at once; false: every operation waits until it is cancelled.</summary>
    public bool AutomaticPresenceSimulation { get; init; } = true;
}

/// <summary>
/// A credential of a <see cref="VirtualAuthenticator"/>: its ID, RP ID, ES256 private key (P-256), user handle (set for a
/// resident credential), whether it is resident, its signature counter and the user's names.
/// </summary>
public sealed class VirtualCredential(byte[] id, string rpId, ECDsa privateKey, byte[]? userHandle, bool isResident, uint signCount = 0,
    string userName = "", string userDisplayName = "")
{
    public byte[] Id { get; } = id;

    public string RpId { get; } = rpId;

    public ECDsa PrivateKey { get; } = privateKey;

    public byte[]? UserHandle { get; } = userHandle;

    public bool IsResident { get; } = isResident;

    public uint SignCount { get; internal set; } = signCount;

    public string UserName { get; } = userName;

    public string UserDisplayName { get; } = userDisplayName;
}

/// <summary>
/// A virtual WebAuthn authenticator for automated tests (#1428), behind the CDP WebAuthn domain: ES256 keys made with
/// <see cref="ECDsa"/>, attestation "none", credentials in memory. Making a credential needs ES256 among the algorithms
/// (NotSupportedError), fails for an excluded credential (InvalidStateError), for a required resident key or user
/// verification the authenticator lacks (ConstraintError) and for a required verification that does not succeed
/// (NotAllowedError). Getting an assertion needs a credential of the RP (allowed, or resident without an allow list) and,
/// when required, a successful user verification (NotAllowedError otherwise). The UV flag is set when verification was
/// asked for (not discouraged) and succeeds. Without <see cref="AutomaticPresenceSimulation"/> an operation waits until it
/// is cancelled. Thread-safe; the events are raised outside its lock.
/// </summary>
public sealed class VirtualAuthenticator : IAuthenticator
{
    private static readonly string[] Transports = ["usb", "nfc", "ble", "cable", "internal"];

    private readonly Lock _gate = new();
    private readonly List<VirtualCredential> _credentials = [];
    private bool _userVerified;
    private bool _automaticPresence;

    public VirtualAuthenticator(VirtualAuthenticatorOptions options)
    {
        if (!Transports.Contains(options.Transport))
        {
            throw new ArgumentException($"Unknown transport \"{options.Transport}\".", nameof(options));
        }

        if (options.Protocol == VirtualAuthenticatorProtocol.U2f)
        {
            if (options.Transport is not ("usb" or "nfc" or "ble"))
            {
                throw new ArgumentException("U2F only supports the \"usb\", \"ble\" and \"nfc\" transports.", nameof(options));
            }

            if (options.HasResidentKey || options.HasUserVerification)
            {
                throw new ArgumentException("U2F supports neither resident keys nor user verification.", nameof(options));
            }
        }

        Options = options;
        _userVerified = options.IsUserVerified;
        _automaticPresence = options.AutomaticPresenceSimulation;
    }

    /// <summary>Raised when an operation made a credential (navigator.credentials.create), not for <see cref="AddCredential"/>.</summary>
    public event Action<VirtualCredential>? CredentialAdded;

    /// <summary>Raised when a credential signed an assertion (navigator.credentials.get), with its new signature counter.</summary>
    public event Action<VirtualCredential>? CredentialAsserted;

    public VirtualAuthenticatorOptions Options { get; }

    public bool IsAvailable => true;

    /// <summary>Whether the user verification succeeds (CDP WebAuthn.setUserVerified).</summary>
    public bool IsUserVerified
    {
        get { lock (_gate) { return _userVerified; } }
        set { lock (_gate) { _userVerified = value; } }
    }

    /// <summary>Whether the user's presence is given at once (CDP WebAuthn.setAutomaticPresenceSimulation).</summary>
    public bool AutomaticPresenceSimulation
    {
        get { lock (_gate) { return _automaticPresence; } }
        set { lock (_gate) { _automaticPresence = value; } }
    }

    /// <summary>A snapshot of the credentials, in the order they came.</summary>
    public IReadOnlyList<VirtualCredential> Credentials
    {
        get { lock (_gate) { return [.. _credentials]; } }
    }

    private bool IsPlatform => Options.Transport == "internal";

    /// <summary>Adds a credential; a resident one needs <see cref="VirtualAuthenticatorOptions.HasResidentKey"/> and a user handle.</summary>
    public void AddCredential(VirtualCredential credential)
    {
        if (credential.IsResident && !Options.HasResidentKey)
        {
            throw new ArgumentException("The Authenticator does not support Resident Credentials.", nameof(credential));
        }

        if (credential.IsResident && credential.UserHandle is not { Length: > 0 })
        {
            throw new ArgumentException("Resident credentials must have a User Handle.", nameof(credential));
        }

        lock (_gate)
        {
            if (_credentials.Any(c => c.Id.AsSpan().SequenceEqual(credential.Id)))
            {
                throw new ArgumentException("A credential with this ID already exists.", nameof(credential));
            }

            _credentials.Add(credential);
        }
    }

    /// <summary>The credential with this ID, or null.</summary>
    public VirtualCredential? GetCredential(byte[] id)
    {
        lock (_gate)
        {
            return _credentials.FirstOrDefault(c => c.Id.AsSpan().SequenceEqual(id));
        }
    }

    /// <summary>Removes the credential with this ID; false when there is none.</summary>
    public bool RemoveCredential(byte[] id)
    {
        lock (_gate)
        {
            return _credentials.RemoveAll(c => c.Id.AsSpan().SequenceEqual(id)) > 0;
        }
    }

    public void ClearCredentials()
    {
        lock (_gate)
        {
            _credentials.Clear();
        }
    }

    /// <summary>Whether a <see cref="GetAssertionAsync"/> for <paramref name="rpId"/> would find a credential.</summary>
    public bool HoldsCredentialFor(string rpId, IReadOnlyList<CredentialDescriptor> allowCredentials) => Find(rpId, allowCredentials) is not null;

    public Task<bool> IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(IsPlatform && Options.HasUserVerification);

    public async Task<MakeCredentialResult> MakeCredentialAsync(MakeCredentialRequest request, CancellationToken cancellationToken)
    {
        if (!request.Algorithms.Contains(-7))
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.NotSupported, "Only ES256 is supported.");
        }

        lock (_gate)
        {
            if (_credentials.Any(c => c.RpId == request.Rp.Id && request.ExcludeCredentials.Any(e => e.Id.AsSpan().SequenceEqual(c.Id))))
            {
                throw new AuthenticatorException(AuthenticatorErrorKind.InvalidState, "The authenticator already holds an excluded credential.");
            }
        }

        if (request.Selection.ResidentKey == ResidentKeyRequirement.Required && !Options.HasResidentKey)
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.Constraint, "The authenticator does not support resident keys.");
        }

        var verified = Verify(request.Selection.UserVerification, AuthenticatorErrorKind.Constraint);
        await WaitForPresence(cancellationToken).ConfigureAwait(false);

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = RandomNumberGenerator.GetBytes(16);
        var resident = Options.HasResidentKey && request.Selection.ResidentKey != ResidentKeyRequirement.Discouraged;
        var credential = new VirtualCredential(id, request.Rp.Id, key, request.User.Id, resident, 0, request.User.Name, request.User.DisplayName);
        lock (_gate)
        {
            _credentials.Add(credential);
        }

        var point = key.ExportParameters(false).Q;
        var cose = Cbor.Encode(new CborMap { { 1, 2 }, { 3, -7 }, { -1, 1 }, { -2, point.X! }, { -3, point.Y! } });
        byte[] authenticatorData =
        [
            .. SHA256.HashData(Encoding.UTF8.GetBytes(request.Rp.Id)),
            (byte)(AuthenticatorData.UserPresent | AuthenticatorData.AttestedCredentialData | (verified ? AuthenticatorData.UserVerified : 0)),
            0, 0, 0, 0,
            .. new byte[16],
            (byte)(id.Length >> 8), (byte)id.Length,
            .. id,
            .. cose,
        ];
        var attestation = Cbor.Encode(new CborMap { { "fmt", "none" }, { "attStmt", new CborMap() }, { "authData", authenticatorData } });
        CredentialAdded?.Invoke(credential);
        return new MakeCredentialResult(id, attestation, [TransportName], Attachment, resident);
    }

    public async Task<GetAssertionResult> GetAssertionAsync(GetAssertionRequest request, CancellationToken cancellationToken)
    {
        var credential = Find(request.RpId, request.AllowCredentials)
            ?? throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "No credential of this RP is on the authenticator.");
        var verified = Verify(request.UserVerification, AuthenticatorErrorKind.NotAllowed);
        await WaitForPresence(cancellationToken).ConfigureAwait(false);

        uint signCount;
        lock (_gate)
        {
            signCount = ++credential.SignCount;
        }

        var counter = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counter, signCount);
        byte[] authenticatorData =
        [
            .. SHA256.HashData(Encoding.UTF8.GetBytes(request.RpId)),
            (byte)(AuthenticatorData.UserPresent | (verified ? AuthenticatorData.UserVerified : 0)),
            .. counter,
        ];
        var signature = credential.PrivateKey.SignData([.. authenticatorData, .. request.ClientDataHash], HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        CredentialAsserted?.Invoke(credential);
        return new GetAssertionResult(credential.Id, authenticatorData, signature, credential.IsResident ? credential.UserHandle : null, Attachment);
    }

    private string TransportName => Options.Transport == "cable" ? "hybrid" : Options.Transport;

    private AuthenticatorAttachment Attachment => IsPlatform ? AuthenticatorAttachment.Platform : AuthenticatorAttachment.CrossPlatform;

    private VirtualCredential? Find(string rpId, IReadOnlyList<CredentialDescriptor> allowCredentials)
    {
        lock (_gate)
        {
            return _credentials.FirstOrDefault(c => c.RpId == rpId && (allowCredentials.Count == 0
                ? c.IsResident
                : allowCredentials.Any(a => a.Id.AsSpan().SequenceEqual(c.Id))));
        }
    }

    // Whether the UV flag is set; a required verification the authenticator cannot give fails with unsupported, one that does not succeed with NotAllowedError.
    private bool Verify(UserVerificationRequirement requirement, AuthenticatorErrorKind unsupported)
    {
        if (requirement == UserVerificationRequirement.Discouraged)
        {
            return false;
        }

        if (!Options.HasUserVerification)
        {
            return requirement == UserVerificationRequirement.Required
                ? throw new AuthenticatorException(unsupported, "The authenticator does not support user verification.")
                : false;
        }

        if (IsUserVerified)
        {
            return true;
        }

        return requirement == UserVerificationRequirement.Required
            ? throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "The user was not verified.")
            : false;
    }

    private async Task WaitForPresence(CancellationToken cancellationToken)
    {
        if (AutomaticPresenceSimulation)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        // Nobody touches a virtual authenticator: the operation ends only by its cancellation (abort, timeout, navigation).
        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
    }
}
