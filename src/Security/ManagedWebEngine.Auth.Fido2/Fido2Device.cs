namespace ManagedWebEngine.Auth.Fido2;

/// <summary>The native layer of the authenticator: the system's libfido2 (<see cref="Fido2Library"/>) or the tests' fake.</summary>
internal interface IFido2Library
{
    /// <summary>The paths of the FIDO devices plugged in (fido_dev_info_manifest), in libfido2's order.</summary>
    IReadOnlyList<string> DevicePaths();

    /// <summary>Opens the device at <paramref name="path"/> (fido_dev_open); a libfido2 error code on failure.</summary>
    int Open(string path, out IFido2Device? device);
}

/// <summary>An open FIDO device. Make and get block until the key answers; <see cref="Cancel"/> may be called from any thread.</summary>
internal interface IFido2Device : IDisposable
{
    /// <summary>fido_dev_has_pin: the key has a PIN set.</summary>
    bool HasPin { get; }

    /// <summary>fido_dev_get_retry_count: the PIN tries left (-1 unknown).</summary>
    int PinRetries();

    /// <summary>fido_cred_* and fido_dev_make_cred; returns the libfido2 error code.</summary>
    int MakeCredential(Fido2CredentialRequest request, string? pin, out Fido2Credential? credential);

    /// <summary>fido_assert_* and fido_dev_get_assert; returns the libfido2 error code.</summary>
    int GetAssertion(Fido2AssertionRequest request, string? pin, out IReadOnlyList<Fido2Assertion> assertions);

    /// <summary>fido_dev_cancel: ends a pending make or get with FIDO_ERR_KEEPALIVE_CANCEL.</summary>
    void Cancel();
}

/// <summary>A make credential call: Algorithm is the COSE type; UserVerification asks the key's built-in verification (no PIN).</summary>
internal sealed record Fido2CredentialRequest(string RpId, string RpName, byte[] UserId, string UserName, string UserDisplayName,
    byte[] ClientDataHash, int Algorithm, bool ResidentKey, bool UserVerification, IReadOnlyList<byte[]> Exclude);

/// <summary>A made credential: the attestation format, the raw authenticator data, the attestation signature and certificate.</summary>
internal sealed record Fido2Credential(byte[] Id, string Format, byte[] AuthData, byte[] Signature, byte[]? Certificate);

/// <summary>A get assertion call; Allow empty: the key's discoverable credentials of the RP.</summary>
internal sealed record Fido2AssertionRequest(string RpId, byte[] ClientDataHash, IReadOnlyList<byte[]> Allow, bool UserVerification);

/// <summary>One assertion of the key, with the user of a discoverable credential.</summary>
internal sealed record Fido2Assertion(byte[] CredentialId, byte[] AuthData, byte[] Signature, byte[]? UserId, string? UserName,
    string? UserDisplayName);

/// <summary>The libfido2 error codes the authenticator tells apart (fido/err.h).</summary>
internal static class Fido2Error
{
    public const int Ok = 0;
    public const int CredentialExcluded = 0x19;
    public const int UnsupportedAlgorithm = 0x26;
    public const int OperationDenied = 0x27;
    public const int UnsupportedOption = 0x2b;
    public const int KeepaliveCancel = 0x2d;
    public const int NoCredentials = 0x2e;
    public const int UserActionTimeout = 0x2f;
    public const int NotAllowed = 0x30;
    public const int PinInvalid = 0x31;
    public const int PinBlocked = 0x32;
    public const int PinAuthInvalid = 0x33;
    public const int PinAuthBlocked = 0x34;
    public const int PinNotSet = 0x35;
    public const int PinRequired = 0x36;
    public const int PinPolicyViolation = 0x37;
    public const int UvBlocked = 0x3c;
    public const int UvInvalid = 0x3f;
}
