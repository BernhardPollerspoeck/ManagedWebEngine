using System.Runtime.InteropServices;
using System.Text;

namespace ManagedWebEngine.Auth.Windows.Tests;

/// <summary>
/// webauthn.dll faked: it reads back what the authenticator marshalled, answers with a configured result and native
/// structures of its own, and records what was freed and cancelled.
/// </summary>
internal sealed unsafe class FakeWebAuthnApi : IWebAuthnApi
{
    public uint ApiVersion { get; set; } = 1;
    public bool Missing { get; set; }
    public bool PlatformAvailable { get; set; }
    public int Result { get; set; }
    public nint ActiveWindow { get; set; } = 77;
    public Guid CancellationId { get; } = Guid.NewGuid();

    // Set: the operation waits until it is cancelled and returns ERROR_CANCELLED.
    public bool WaitForCancel { get; set; }
    public ManualResetEventSlim Entered { get; } = new();
    private readonly ManualResetEventSlim _cancelled = new();

    public Seen? Last { get; private set; }
    public List<string> Freed { get; } = [];
    public List<Guid> Cancelled { get; } = [];

    // The results the fake returns.
    public byte[] CredentialId { get; set; } = [1, 2, 3];
    public byte[] AttestationObject { get; set; } = [0xA3, 1];
    public byte[] AuthenticatorData { get; set; } = [5, 5];
    public byte[] Signature { get; set; } = [6, 6, 6];
    public byte[] UserId { get; set; } = [];
    public uint ResultVersion { get; set; } = 3;
    public uint UsedTransport { get; set; }
    public bool ResidentKey { get; set; }

    public sealed record Seen(nint Window, string RpId, string? RpName, byte[]? UserId, string? UserName, string? UserDisplayName,
        int[] Algorithms, string ClientData, string HashAlgorithm, uint OptionsVersion, uint Timeout, uint Attachment,
        bool RequireResidentKey, bool PreferResidentKey, uint Verification, uint Conveyance, Guid? CancellationId,
        (byte[] Id, string Type, uint Transports)[] Credentials);

    public uint GetApiVersionNumber() => Missing ? throw new DllNotFoundException("webauthn.dll") : ApiVersion;

    public int IsUserVerifyingPlatformAuthenticatorAvailable(out bool available)
    {
        available = PlatformAvailable;
        return 0;
    }

    public int MakeCredential(nint window, WEBAUTHN_RP_ENTITY_INFORMATION* rp, WEBAUTHN_USER_ENTITY_INFORMATION* user,
        WEBAUTHN_COSE_CREDENTIAL_PARAMETERS* parameters, WEBAUTHN_CLIENT_DATA* clientData,
        WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS* options, WEBAUTHN_CREDENTIAL_ATTESTATION** attestation)
    {
        Assert.Equal(1u, rp->dwVersion);
        Assert.Equal(1u, user->dwVersion);
        var algorithms = new int[parameters->cCredentialParameters];
        for (var i = 0; i < algorithms.Length; i++)
        {
            Assert.Equal("public-key", Text(parameters->pCredentialParameters[i].pwszCredentialType));
            algorithms[i] = parameters->pCredentialParameters[i].lAlg;
        }

        Last = new Seen(window, Text(rp->pwszId)!, Text(rp->pwszName), Bytes(user->pbId, user->cbId), Text(user->pwszName),
            Text(user->pwszDisplayName), algorithms, Encoding.UTF8.GetString(Bytes(clientData->pbClientDataJSON, clientData->cbClientDataJSON)),
            Text(clientData->pwszHashAlgId)!, options->dwVersion, options->dwTimeoutMilliseconds, options->dwAuthenticatorAttachment,
            options->bRequireResidentKey != 0, options->bPreferResidentKey != 0, options->dwUserVerificationRequirement,
            options->dwAttestationConveyancePreference, options->pCancellationId is null ? null : *options->pCancellationId,
            List(options->pExcludeCredentialList));
        Assert.Equal(0u, options->CredentialList.cCredentials);
        if (Wait() is var result && result != 0)
        {
            return result;
        }

        var made = (WEBAUTHN_CREDENTIAL_ATTESTATION*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_CREDENTIAL_ATTESTATION));
        made->dwVersion = ResultVersion;
        made->cbCredentialId = (uint)CredentialId.Length;
        made->pbCredentialId = Native(CredentialId);
        made->cbAttestationObject = (uint)AttestationObject.Length;
        made->pbAttestationObject = Native(AttestationObject);
        made->dwUsedTransport = UsedTransport;
        made->bResidentKey = ResidentKey ? 1 : 0;
        *attestation = made;
        return 0;
    }

    public int GetAssertion(nint window, char* rpId, WEBAUTHN_CLIENT_DATA* clientData, WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS* options,
        WEBAUTHN_ASSERTION** assertion)
    {
        Last = new Seen(window, Text(rpId)!, null, null, null, null, [],
            Encoding.UTF8.GetString(Bytes(clientData->pbClientDataJSON, clientData->cbClientDataJSON)), Text(clientData->pwszHashAlgId)!,
            options->dwVersion, options->dwTimeoutMilliseconds, options->dwAuthenticatorAttachment, false, false,
            options->dwUserVerificationRequirement, 0, options->pCancellationId is null ? null : *options->pCancellationId,
            List(options->pAllowCredentialList));
        if (Wait() is var result && result != 0)
        {
            return result;
        }

        var signed = (WEBAUTHN_ASSERTION*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_ASSERTION));
        signed->dwVersion = ResultVersion;
        signed->Credential.cbId = (uint)CredentialId.Length;
        signed->Credential.pbId = Native(CredentialId);
        signed->cbAuthenticatorData = (uint)AuthenticatorData.Length;
        signed->pbAuthenticatorData = Native(AuthenticatorData);
        signed->cbSignature = (uint)Signature.Length;
        signed->pbSignature = Native(Signature);
        signed->cbUserId = (uint)UserId.Length;
        signed->pbUserId = UserId.Length > 0 ? Native(UserId) : null;
        signed->dwUsedTransport = UsedTransport;
        *assertion = signed;
        return 0;
    }

    public void FreeCredentialAttestation(WEBAUTHN_CREDENTIAL_ATTESTATION* attestation)
    {
        Freed.Add("attestation");
        NativeMemory.Free(attestation->pbCredentialId);
        NativeMemory.Free(attestation->pbAttestationObject);
        NativeMemory.Free(attestation);
    }

    public void FreeAssertion(WEBAUTHN_ASSERTION* assertion)
    {
        Freed.Add("assertion");
        NativeMemory.Free(assertion->Credential.pbId);
        NativeMemory.Free(assertion->pbAuthenticatorData);
        NativeMemory.Free(assertion->pbSignature);
        NativeMemory.Free(assertion->pbUserId);
        NativeMemory.Free(assertion);
    }

    // The platform's passkeys WebAuthNGetPlatformCredentialList returns (#1427), and the RP ID it was asked for.
    public List<(byte[] Id, byte[] UserId, string Name, string DisplayName)> PlatformCredentials { get; } = [];
    public string? ListedRpId { get; private set; }

    // Set: WebAuthNGetPlatformCredentialList fails with this result and returns no list.
    public int ListResult { get; set; }

    public int GetPlatformCredentialList(WEBAUTHN_GET_CREDENTIALS_OPTIONS* options, WEBAUTHN_CREDENTIAL_DETAILS_LIST** list)
    {
        Assert.Equal(1u, options->dwVersion);
        ListedRpId = Text(options->pwszRpId);
        if (ListResult != 0)
        {
            return ListResult;
        }

        if (PlatformCredentials.Count == 0)
        {
            return unchecked((int)0x80090011);
        }

        var result = (WEBAUTHN_CREDENTIAL_DETAILS_LIST*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_CREDENTIAL_DETAILS_LIST));
        result->cCredentialDetails = (uint)PlatformCredentials.Count;
        result->ppCredentialDetails = (WEBAUTHN_CREDENTIAL_DETAILS**)NativeMemory.AllocZeroed((nuint)(sizeof(nint) * PlatformCredentials.Count));
        for (var i = 0; i < PlatformCredentials.Count; i++)
        {
            var (id, userId, name, displayName) = PlatformCredentials[i];
            var details = (WEBAUTHN_CREDENTIAL_DETAILS*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_CREDENTIAL_DETAILS));
            details->dwVersion = 1;
            details->cbCredentialID = (uint)id.Length;
            details->pbCredentialID = Native(id);
            var user = (WEBAUTHN_USER_ENTITY_INFORMATION*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_USER_ENTITY_INFORMATION));
            user->dwVersion = 1;
            user->cbId = (uint)userId.Length;
            user->pbId = Native(userId);
            user->pwszName = (char*)Marshal.StringToHGlobalUni(name);
            user->pwszDisplayName = (char*)Marshal.StringToHGlobalUni(displayName);
            details->pUserInformation = user;
            result->ppCredentialDetails[i] = details;
        }

        *list = result;
        return 0;
    }

    public void FreePlatformCredentialList(WEBAUTHN_CREDENTIAL_DETAILS_LIST* list)
    {
        Freed.Add("credential list");
        for (var i = 0; i < list->cCredentialDetails; i++)
        {
            var details = list->ppCredentialDetails[i];
            NativeMemory.Free(details->pbCredentialID);
            NativeMemory.Free(details->pUserInformation->pbId);
            Marshal.FreeHGlobal((nint)details->pUserInformation->pwszName);
            Marshal.FreeHGlobal((nint)details->pUserInformation->pwszDisplayName);
            NativeMemory.Free(details->pUserInformation);
            NativeMemory.Free(details);
        }

        NativeMemory.Free(list->ppCredentialDetails);
        NativeMemory.Free(list);
    }

    // Called when the authenticator fetches the cancellation ID, before its thread calls webauthn.dll.
    public Action? OnCancellationId { get; set; }

    public int GetCancellationId(out Guid id)
    {
        OnCancellationId?.Invoke();
        id = CancellationId;
        return 0;
    }

    public int CancelCurrentOperation(Guid id)
    {
        Cancelled.Add(id);
        _cancelled.Set();
        return 0;
    }

    public string GetErrorName(int result) => result == WindowsAuthenticator.NteUserCancelled ? "NotAllowedError" : "UnknownError";

    public nint GetActiveWindow() => ActiveWindow;

    private int Wait()
    {
        Entered.Set();
        if (WaitForCancel)
        {
            Assert.True(_cancelled.Wait(TimeSpan.FromSeconds(10)));
            return WindowsAuthenticator.ErrorCancelled;
        }

        return Result;
    }

    private static (byte[] Id, string Type, uint Transports)[] List(WEBAUTHN_CREDENTIAL_LIST* list)
    {
        if (list is null)
        {
            return [];
        }

        var credentials = new (byte[], string, uint)[list->cCredentials];
        for (var i = 0; i < credentials.Length; i++)
        {
            var credential = list->ppCredentials[i];
            Assert.Equal(1u, credential->dwVersion);
            credentials[i] = (Bytes(credential->pbId, credential->cbId), Text(credential->pwszCredentialType)!, credential->dwTransports);
        }

        return credentials;
    }

    private static string? Text(char* text) => text is null ? null : new string(text);

    private static byte[] Bytes(byte* data, uint length) => new ReadOnlySpan<byte>(data, (int)length).ToArray();

    private static byte* Native(byte[] bytes)
    {
        var block = (byte*)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>(block, bytes.Length));
        return block;
    }
}
