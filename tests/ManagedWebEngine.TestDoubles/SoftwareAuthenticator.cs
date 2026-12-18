using System.Buffers.Binary;
using System.Security.Cryptography;
using ManagedWebEngine.Auth;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// A software WebAuthn authenticator for the tests (#1386): ES256 keys made with <see cref="ECDsa"/>, attestation "none",
/// its credentials (resident or not) in memory, user presence and verification always given. <see cref="Hold"/> keeps an
/// operation waiting until it is completed or the operation is cancelled (counted in <see cref="Cancelled"/>).
/// </summary>
public sealed class SoftwareAuthenticator : IAuthenticator
{
    private readonly List<Credential> _credentials = [];

    public bool IsAvailable { get; init; } = true;

    /// <summary>What <see cref="IsUserVerifyingPlatformAuthenticatorAvailableAsync"/> answers.</summary>
    public bool UserVerifyingPlatform { get; init; } = true;

    /// <summary>Whether it lists its passkeys without asking (#1427, as the Windows platform does); off, as a security key.</summary>
    public bool ListsCredentials { get; init; }

    /// <summary>Set: every operation waits for it (or its cancellation) before it answers.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>The number of operations that were cancelled while they waited.</summary>
    public int Cancelled { get; private set; }

    /// <summary>The operations that started (MakeCredential and GetAssertion requests).</summary>
    public List<object> Requests { get; } = [];

    /// <summary>The credentials made so far.</summary>
    public IReadOnlyList<Credential> Credentials => _credentials;

    public Task<bool> IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken cancellationToken) =>
        Task.FromResult(UserVerifyingPlatform);

    public async Task<MakeCredentialResult> MakeCredentialAsync(MakeCredentialRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        if (!request.Algorithms.Contains(-7))
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.NotSupported, "Only ES256 is supported.");
        }

        if (_credentials.Any(c => c.RpId == request.Rp.Id && request.ExcludeCredentials.Any(e => e.Id.AsSpan().SequenceEqual(c.Id))))
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.InvalidState, "The authenticator already holds an excluded credential.");
        }

        await Wait(cancellationToken);
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = RandomNumberGenerator.GetBytes(16);
        var resident = request.Selection.ResidentKey != ResidentKeyRequirement.Discouraged;
        var credential = new Credential(id, request.Rp.Id, request.User.Id, key, resident)
        {
            UserName = request.User.Name, UserDisplayName = request.User.DisplayName,
        };
        _credentials.Add(credential);
        var point = key.ExportParameters(false).Q;
        var cose = Cbor.Encode(new CborMap { { 1, 2 }, { 3, -7 }, { -1, 1 }, { -2, point.X! }, { -3, point.Y! } });
        byte[] authenticatorData =
        [
            .. SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(request.Rp.Id)),
            AuthenticatorData.UserPresent | AuthenticatorData.UserVerified | AuthenticatorData.AttestedCredentialData,
            0, 0, 0, 0,
            .. new byte[16],
            (byte)(id.Length >> 8), (byte)id.Length,
            .. id,
            .. cose,
        ];
        var attestation = Cbor.Encode(new CborMap { { "fmt", "none" }, { "attStmt", new CborMap() }, { "authData", authenticatorData } });
        return new MakeCredentialResult(id, attestation, ["internal"], AuthenticatorAttachment.Platform, resident);
    }

    public async Task<GetAssertionResult> GetAssertionAsync(GetAssertionRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var credential = _credentials.FirstOrDefault(c => c.RpId == request.RpId && (request.AllowCredentials.Count == 0
            ? c.Resident
            : request.AllowCredentials.Any(a => a.Id.AsSpan().SequenceEqual(c.Id))))
            ?? throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "No credential of this RP is on the authenticator.");
        await Wait(cancellationToken);
        credential.SignCount++;
        var counter = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counter, credential.SignCount);
        byte[] authenticatorData =
        [
            .. SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(request.RpId)),
            AuthenticatorData.UserPresent | AuthenticatorData.UserVerified,
            .. counter,
        ];
        var signature = credential.Key.SignData([.. authenticatorData, .. request.ClientDataHash], HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);
        return new GetAssertionResult(credential.Id, authenticatorData, signature, credential.Resident ? credential.UserId : null,
            AuthenticatorAttachment.Platform);
    }

    public bool CanListDiscoverableCredentials => ListsCredentials;

    public Task<IReadOnlyList<DiscoverableCredential>> GetDiscoverableCredentialsAsync(string rpId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DiscoverableCredential>>(ListsCredentials
            ? [.. _credentials.Where(c => c.Resident && c.RpId == rpId)
                .Select(c => new DiscoverableCredential(c.Id, new UserEntity(c.UserId, c.UserName, c.UserDisplayName)))]
            : []);

    private async Task Wait(CancellationToken cancellationToken)
    {
        if (Hold is not { } hold)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return;
        }

        try
        {
            await hold.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            Cancelled++;
            throw;
        }
    }

    /// <summary>A credential on the authenticator.</summary>
    public sealed class Credential(byte[] id, string rpId, byte[] userId, ECDsa key, bool resident)
    {
        public byte[] Id { get; } = id;

        public string RpId { get; } = rpId;

        public byte[] UserId { get; } = userId;

        public ECDsa Key { get; } = key;

        public bool Resident { get; } = resident;

        public uint SignCount { get; set; }

        public string UserName { get; init; } = "";

        public string UserDisplayName { get; init; } = "";
    }
}
