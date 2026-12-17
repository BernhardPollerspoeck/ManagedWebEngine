namespace ManagedWebEngine.Auth;

/// <summary>
/// A WebAuthn authenticator the host provides (#1386): the system's (Windows Hello, libfido2), a security key or a software
/// one. The engine has validated the request before it gets here: the RP ID belongs to the page's origin, and the client
/// data hash is the SHA-256 of the clientDataJSON the engine built. An operation that fails throws
/// <see cref="AuthenticatorException"/>; a cancelled token (the page aborted, timed out, navigated or closed) ends it with
/// <see cref="OperationCanceledException"/>.
/// </summary>
public interface IAuthenticator
{
    /// <summary>Whether the authenticator can be used at all; false: every operation fails with NotAllowedError.</summary>
    bool IsAvailable { get; }

    /// <summary><c>PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()</c>: a platform authenticator that verifies the user.</summary>
    Task<bool> IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken cancellationToken);

    /// <summary>authenticatorMakeCredential: a new credential for the RP and user (<c>navigator.credentials.create</c>).</summary>
    Task<MakeCredentialResult> MakeCredentialAsync(MakeCredentialRequest request, CancellationToken cancellationToken);

    /// <summary>authenticatorGetAssertion: a signature of an existing credential (<c>navigator.credentials.get</c>).</summary>
    Task<GetAssertionResult> GetAssertionAsync(GetAssertionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Whether <see cref="GetDiscoverableCredentialsAsync"/> can list the passkeys of an RP without asking the person (#1427):
    /// <c>PublicKeyCredential.isConditionalMediationAvailable()</c>. False by default (a security key needs its PIN for that).
    /// </summary>
    bool CanListDiscoverableCredentials => false;

    /// <summary>
    /// The discoverable credentials (passkeys) of the RP ID <paramref name="rpId"/>, listed without user verification (#1427), for
    /// the suggestions of a field with <c>autocomplete="... webauthn"</c> while a conditional <c>get</c> waits. The one the person
    /// chooses completes the get through <see cref="GetAssertionAsync"/> with only its ID in AllowCredentials. Empty when
    /// <see cref="CanListDiscoverableCredentials"/> is false.
    /// </summary>
    Task<IReadOnlyList<DiscoverableCredential>> GetDiscoverableCredentialsAsync(string rpId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoverableCredential>>([]);
}

/// <summary>A passkey of an RP (#1427): its credential ID and its user account (user handle, name, name to show).</summary>
public sealed record DiscoverableCredential(byte[] CredentialId, UserEntity User);

/// <summary>The relying party: its RP ID (a domain) and a name to show.</summary>
public sealed record RelyingParty(string Id, string Name);

/// <summary>The user account: its user handle (at most 64 bytes), its name and the name to show.</summary>
public sealed record UserEntity(byte[] Id, string Name, string DisplayName);

/// <summary>A credential's ID and the transports the RP knows for it ("usb", "nfc", "ble", "internal", "hybrid").</summary>
public sealed record CredentialDescriptor(byte[] Id, IReadOnlyList<string> Transports);

/// <summary>Whether a discoverable (resident) credential is wanted.</summary>
public enum ResidentKeyRequirement { Discouraged, Preferred, Required }

/// <summary>Whether the authenticator has to verify the user (PIN, biometrics).</summary>
public enum UserVerificationRequirement { Discouraged, Preferred, Required }

/// <summary>Where the authenticator sits: built into the device, or roaming (a security key, a phone).</summary>
public enum AuthenticatorAttachment { Platform, CrossPlatform }

/// <summary>The attestation the RP wants.</summary>
public enum AttestationPreference { None, Indirect, Direct, Enterprise }

/// <summary>The RP's choice of authenticator; Attachment null: any.</summary>
public sealed record AuthenticatorSelection(ResidentKeyRequirement ResidentKey, UserVerificationRequirement UserVerification,
    AuthenticatorAttachment? Attachment);

/// <summary>
/// A request to make a credential. Algorithms are the COSE algorithm identifiers of pubKeyCredParams in the RP's order
/// (-7 ES256, -8 EdDSA, -257 RS256); a credential of ExcludeCredentials on this authenticator fails with InvalidStateError.
/// CredProps: the RP asked for the credProps extension (whether the credential is discoverable). ClientDataJson: the
/// clientDataJSON whose SHA-256 is ClientDataHash, for a system authenticator that hashes it itself (webauthn.dll, #1387).
/// </summary>
public sealed record MakeCredentialRequest(RelyingParty Rp, UserEntity User, byte[] ClientDataHash, IReadOnlyList<int> Algorithms,
    IReadOnlyList<CredentialDescriptor> ExcludeCredentials, AuthenticatorSelection Selection, AttestationPreference Attestation,
    TimeSpan Timeout, bool CredProps = false, byte[]? ClientDataJson = null);

/// <summary>
/// A request for an assertion; AllowCredentials empty: any discoverable credential of the RP. ClientDataJson: as in
/// <see cref="MakeCredentialRequest"/>.
/// </summary>
public sealed record GetAssertionRequest(string RpId, byte[] ClientDataHash, IReadOnlyList<CredentialDescriptor> AllowCredentials,
    UserVerificationRequirement UserVerification, TimeSpan Timeout, byte[]? ClientDataJson = null);

/// <summary>
/// A made credential: its ID, the CBOR attestation object (fmt, attStmt, authData with the attested credential data), its
/// transports, its attachment, and for credProps whether it is discoverable (null: unknown).
/// </summary>
public sealed record MakeCredentialResult(byte[] CredentialId, byte[] AttestationObject, IReadOnlyList<string> Transports,
    AuthenticatorAttachment? Attachment, bool? ResidentKey = null);

/// <summary>
/// An assertion: the credential's ID, the authenticator data, the signature over authenticator data and client data hash,
/// and the user handle (set for a discoverable credential, else may be null).
/// </summary>
public sealed record GetAssertionResult(byte[] CredentialId, byte[] AuthenticatorData, byte[] Signature, byte[]? UserHandle,
    AuthenticatorAttachment? Attachment);

/// <summary>Why an operation failed; each kind is the DOMException the page's promise rejects with.</summary>
public enum AuthenticatorErrorKind
{
    /// <summary>NotAllowedError: the person cancelled, no matching credential, no authenticator, timed out.</summary>
    NotAllowed,

    /// <summary>InvalidStateError: a credential of excludeCredentials is on the authenticator.</summary>
    InvalidState,

    /// <summary>NotSupportedError: none of the requested algorithms is supported.</summary>
    NotSupported,

    /// <summary>ConstraintError: a required resident key or user verification cannot be given.</summary>
    Constraint,

    /// <summary>AbortError: the operation was aborted.</summary>
    Abort,
}

/// <summary>A failed authenticator operation.</summary>
public sealed class AuthenticatorException(AuthenticatorErrorKind kind, string message) : Exception(message)
{
    public AuthenticatorErrorKind Kind { get; } = kind;

    /// <summary>The name of the DOMException of <see cref="Kind"/>.</summary>
    public string DomExceptionName => NameOf(Kind);

    /// <summary>The name of the DOMException of <paramref name="kind"/>.</summary>
    public static string NameOf(AuthenticatorErrorKind kind) => kind switch
    {
        AuthenticatorErrorKind.InvalidState => "InvalidStateError",
        AuthenticatorErrorKind.NotSupported => "NotSupportedError",
        AuthenticatorErrorKind.Constraint => "ConstraintError",
        AuthenticatorErrorKind.Abort => "AbortError",
        _ => "NotAllowedError",
    };
}

/// <summary>What an authenticator asks the person through the host (#1388): the host shows it and answers or closes it.</summary>
public enum AuthenticatorPromptKind
{
    /// <summary>No security key is plugged in: insert one (closed by the authenticator once a key is there).</summary>
    InsertKey,

    /// <summary>The key waits for the person's touch (closed by the authenticator once touched).</summary>
    TouchKey,

    /// <summary>The key's PIN is needed; <see cref="AuthenticatorPrompt.RetriesLeft"/> tells the tries left. Answer with the PIN.</summary>
    PinNeeded,

    /// <summary>The key holds several accounts for the site: answer with the index into <see cref="AuthenticatorPrompt.Accounts"/>.</summary>
    ChooseAccount,

    /// <summary>The operation failed for a reason the person should know (<see cref="AuthenticatorPrompt.Message"/>, e.g. PIN blocked).</summary>
    Error,
}

/// <summary>
/// A prompt of an authenticator (#1388) for the RP <paramref name="RpId"/>. RetriesLeft: the PIN tries left (-1 unknown);
/// Accounts: the accounts to choose from; Message: the error to show; Registration: the operation registers a new credential
/// (<c>navigator.credentials.create</c>), false: it signs in (<c>get</c>).
/// </summary>
public sealed record AuthenticatorPrompt(AuthenticatorPromptKind Kind, string RpId, int RetriesLeft = -1,
    IReadOnlyList<UserEntity>? Accounts = null, string Message = "", bool Registration = false);

/// <summary>
/// The person's answer to an <see cref="AuthenticatorPrompt"/>: Cancelled ends the operation with NotAllowedError; else the PIN
/// (<see cref="AuthenticatorPromptKind.PinNeeded"/>) or the chosen account's index (<see cref="AuthenticatorPromptKind.ChooseAccount"/>).
/// An answer to InsertKey, TouchKey or Error counts only when it cancels.
/// </summary>
public sealed record AuthenticatorPromptAnswer(bool Cancelled, string? Pin = null, int Account = -1);

/// <summary>
/// Shows <paramref name="prompt"/> to the person and returns the answer. <paramref name="closed"/> is cancelled when the
/// authenticator no longer waits for the prompt (the key was inserted or touched, timeout, the page aborted): the host closes it.
/// </summary>
public delegate Task<AuthenticatorPromptAnswer> AuthenticatorPromptHandler(AuthenticatorPrompt prompt, CancellationToken closed);
