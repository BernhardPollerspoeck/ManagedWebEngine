using System.Security.Cryptography;
using ManagedWebEngine.Auth;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Security;

/// <summary>
/// The contract of <see cref="IAuthenticator"/> (#1386): a made credential's attestation object holds authenticator data
/// with the RP ID hash, the attested credential data and a COSE key; an assertion signs authenticator data and client data
/// hash; an excluded credential is InvalidStateError, an unknown one NotAllowedError, and a cancelled operation ends. Every
/// request carries the clientDataJSON whose SHA-256 is its client data hash (#1387: webauthn.dll hashes the JSON itself).
/// The software authenticator of the tests runs the suite here; the Windows and Linux authenticators derive from it.
/// </summary>
public abstract class AuthenticatorContract
{
    /// <summary>An authenticator that is available, with no credentials yet.</summary>
    protected abstract IAuthenticator Create();

    /// <summary>Makes every operation of <paramref name="authenticator"/> wait until it is cancelled.</summary>
    protected abstract void HoldOperations(IAuthenticator authenticator);

    private static readonly byte[] CreateClientData = "{\"type\":\"webauthn.create\"}"u8.ToArray();
    private static readonly byte[] GetClientData = "{\"type\":\"webauthn.get\"}"u8.ToArray();

    private static MakeCredentialRequest Make(ResidentKeyRequirement residentKey, params CredentialDescriptor[] exclude) =>
        new(new RelyingParty("example.com", "Example"), new UserEntity([7, 7], "anna", "Anna"), SHA256.HashData(CreateClientData), [-7, -257],
            exclude, new AuthenticatorSelection(residentKey, UserVerificationRequirement.Preferred, null), AttestationPreference.None,
            TimeSpan.FromMinutes(1), ClientDataJson: CreateClientData);

    private static GetAssertionRequest Get(string rpId, params CredentialDescriptor[] allow) =>
        new(rpId, SHA256.HashData(GetClientData), allow, UserVerificationRequirement.Preferred, TimeSpan.FromMinutes(1), GetClientData);

    [Fact]
    public async Task A_made_credential_has_an_attestation_object_with_the_rp_id_hash_the_credential_id_and_its_cose_key()
    {
        var authenticator = Create();
        var made = await authenticator.MakeCredentialAsync(Make(ResidentKeyRequirement.Required), TestContext.Current.CancellationToken);

        var attestation = Assert.IsType<CborMap>(Cbor.Decode(made.AttestationObject));
        Assert.IsType<string>(attestation.Get("fmt"));
        Assert.IsType<CborMap>(attestation.Get("attStmt"));
        var data = AuthenticatorData.Parse(Assert.IsType<byte[]>(attestation.Get("authData")));
        Assert.Equal(SHA256.HashData("example.com"u8), data.RpIdHash);
        Assert.NotEqual(0, data.Flags & AuthenticatorData.UserPresent);
        Assert.NotEqual(0, data.Flags & AuthenticatorData.AttestedCredentialData);
        Assert.Equal(made.CredentialId, data.CredentialId);
        Assert.Contains(data.CredentialPublicKey!.Get(3), new object[] { -7L, -257L });
    }

    [Fact]
    public async Task An_assertion_signs_the_authenticator_data_and_the_client_data_hash()
    {
        var authenticator = Create();
        var token = TestContext.Current.CancellationToken;
        var made = await authenticator.MakeCredentialAsync(Make(ResidentKeyRequirement.Required), token);
        var key = AuthenticatorData.Parse((byte[])((CborMap)Cbor.Decode(made.AttestationObject)!).Get("authData")!).CredentialPublicKey!;
        var hash = SHA256.HashData(GetClientData);

        foreach (var allow in new[] { [new CredentialDescriptor(made.CredentialId, [])], Array.Empty<CredentialDescriptor>() })
        {
            var assertion = await authenticator.GetAssertionAsync(Get("example.com", allow), token);

            Assert.Equal(made.CredentialId, assertion.CredentialId);
            Assert.Equal(SHA256.HashData("example.com"u8), assertion.AuthenticatorData[..32]);
            Assert.Equal([7, 7], assertion.UserHandle);
            using var ec = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = (byte[])key.Get(-2)!, Y = (byte[])key.Get(-3)! },
            });
            Assert.True(ec.VerifyData((byte[])[.. assertion.AuthenticatorData, .. hash], assertion.Signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence));
        }
    }

    [Fact]
    public async Task An_excluded_credential_is_invalid_state_and_an_unknown_one_not_allowed()
    {
        var authenticator = Create();
        var token = TestContext.Current.CancellationToken;
        var made = await authenticator.MakeCredentialAsync(Make(ResidentKeyRequirement.Discouraged), token);

        var excluded = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Make(ResidentKeyRequirement.Discouraged, new CredentialDescriptor(made.CredentialId, [])), token));
        Assert.Equal(AuthenticatorErrorKind.InvalidState, excluded.Kind);
        Assert.Equal("InvalidStateError", excluded.DomExceptionName);

        var unknown = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.GetAssertionAsync(Get("other.example", new CredentialDescriptor([9, 9], ["usb"])), token));
        Assert.Equal("NotAllowedError", unknown.DomExceptionName);
    }

    [Fact]
    public async Task A_cancelled_operation_ends_with_operation_canceled()
    {
        var authenticator = Create();
        HoldOperations(authenticator);
        using var cancel = new CancellationTokenSource();

        var pending = authenticator.MakeCredentialAsync(Make(ResidentKeyRequirement.Discouraged), cancel.Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}

/// <summary>The software authenticator of the tests against <see cref="AuthenticatorContract"/>.</summary>
public sealed class SoftwareAuthenticatorContractTests : AuthenticatorContract
{
    protected override IAuthenticator Create() => new SoftwareAuthenticator();

    protected override void HoldOperations(IAuthenticator authenticator) =>
        ((SoftwareAuthenticator)authenticator).Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>The CBOR of the authenticator contract (RFC 8949 subset): its encodings and their round trips.</summary>
public sealed class CborTests
{
    [Fact]
    public void Encodes_the_rfc_8949_examples_and_reads_them_back()
    {
        (object? Value, string Hex)[] examples =
        [
            (0L, "00"), (23L, "17"), (24L, "1818"), (1000L, "1903e8"), (1000000L, "1a000f4240"), (1000000000000L, "1b000000e8d4a51000"),
            (-1L, "20"), (-1000L, "3903e7"), (false, "f4"), (true, "f5"), (null, "f6"), ("IETF", "6449455446"), ("ü", "62c3bc"),
            (new byte[] { 1, 2, 3, 4 }, "4401020304"),
        ];
        foreach (var (value, hex) in examples)
        {
            Assert.Equal(hex, Convert.ToHexStringLower(Cbor.Encode(value)));
            Assert.Equal(value, Cbor.Decode(Convert.FromHexString(hex)));
        }

        var list = Assert.IsType<List<object?>>(Cbor.Decode(Convert.FromHexString("8301820203820405")));
        Assert.Equal(3, list.Count);
        Assert.Equal("8301820203820405", Convert.ToHexStringLower(Cbor.Encode(list)));
        var map = Assert.IsType<CborMap>(Cbor.Decode(Convert.FromHexString("a201020304")));
        Assert.Equal(2L, map.Get(1));
        Assert.Equal(4L, map.Get(3));
        Assert.Null(map.Get(5));
    }

    [Fact]
    public void A_cose_key_keeps_its_order_and_malformed_data_is_a_format_error()
    {
        var key = new CborMap { { 1, 2 }, { 3, -7 }, { -1, 1 }, { -2, new byte[32] }, { -3, new byte[32] } };
        var bytes = Cbor.Encode(key);
        Assert.Equal("a50102032620012158200", Convert.ToHexStringLower(bytes)[..21]);
        var back = Assert.IsType<CborMap>(Cbor.Decode(bytes));
        Assert.Equal([1L, 3L, -1L, -2L, -3L], back.Select(e => e.Key));

        Assert.Throws<FormatException>(() => Cbor.Decode(Convert.FromHexString("5820")));      // a byte string that ends early
        Assert.Throws<FormatException>(() => Cbor.Decode(Convert.FromHexString("5f")));        // an indefinite length
        Assert.Throws<FormatException>(() => Cbor.Decode(Convert.FromHexString("c001")));      // a tag
        Assert.Throws<FormatException>(() => Cbor.Decode(Convert.FromHexString("0000")));      // data after the value
        Assert.Throws<FormatException>(() => AuthenticatorData.Parse(new byte[36]));
    }
}
