using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Auth.Windows;

/// <summary>
/// The functions of webauthn.dll the authenticator calls (webauthn.h), behind an interface so the marshalling and the error
/// mapping are tested against a faked native layer on any platform.
/// </summary>
internal unsafe interface IWebAuthnApi
{
    /// <summary>WebAuthNGetApiVersionNumber: 1 on Windows 10 1903, higher on later Windows.</summary>
    uint GetApiVersionNumber();

    int IsUserVerifyingPlatformAuthenticatorAvailable(out bool available);

    int MakeCredential(nint window, WEBAUTHN_RP_ENTITY_INFORMATION* rp, WEBAUTHN_USER_ENTITY_INFORMATION* user,
        WEBAUTHN_COSE_CREDENTIAL_PARAMETERS* parameters, WEBAUTHN_CLIENT_DATA* clientData,
        WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS* options, WEBAUTHN_CREDENTIAL_ATTESTATION** attestation);

    int GetAssertion(nint window, char* rpId, WEBAUTHN_CLIENT_DATA* clientData, WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS* options,
        WEBAUTHN_ASSERTION** assertion);

    void FreeCredentialAttestation(WEBAUTHN_CREDENTIAL_ATTESTATION* attestation);

    void FreeAssertion(WEBAUTHN_ASSERTION* assertion);

    /// <summary>WebAuthNGetPlatformCredentialList (API version 4): the platform's passkeys of an RP, without asking the person.</summary>
    int GetPlatformCredentialList(WEBAUTHN_GET_CREDENTIALS_OPTIONS* options, WEBAUTHN_CREDENTIAL_DETAILS_LIST** list);

    void FreePlatformCredentialList(WEBAUTHN_CREDENTIAL_DETAILS_LIST* list);

    int GetCancellationId(out Guid id);

    int CancelCurrentOperation(Guid id);

    /// <summary>WebAuthNGetErrorName: the name of a result, e.g. "NotAllowedError".</summary>
    string GetErrorName(int result);

    /// <summary>The thread's active window: the owner of the dialog when the host names none (as the print dialog).</summary>
    nint GetActiveWindow();
}

/// <summary>webauthn.dll itself (P/Invoke, no package).</summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WebAuthnDll : IWebAuthnApi
{
    public uint GetApiVersionNumber() => WebAuthNGetApiVersionNumber();

    public int IsUserVerifyingPlatformAuthenticatorAvailable(out bool available)
    {
        var result = WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(out var value);
        available = value != 0;
        return result;
    }

    public int MakeCredential(nint window, WEBAUTHN_RP_ENTITY_INFORMATION* rp, WEBAUTHN_USER_ENTITY_INFORMATION* user,
        WEBAUTHN_COSE_CREDENTIAL_PARAMETERS* parameters, WEBAUTHN_CLIENT_DATA* clientData,
        WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS* options, WEBAUTHN_CREDENTIAL_ATTESTATION** attestation) =>
        WebAuthNAuthenticatorMakeCredential(window, rp, user, parameters, clientData, options, attestation);

    public int GetAssertion(nint window, char* rpId, WEBAUTHN_CLIENT_DATA* clientData, WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS* options,
        WEBAUTHN_ASSERTION** assertion) => WebAuthNAuthenticatorGetAssertion(window, rpId, clientData, options, assertion);

    public void FreeCredentialAttestation(WEBAUTHN_CREDENTIAL_ATTESTATION* attestation) => WebAuthNFreeCredentialAttestation(attestation);

    public void FreeAssertion(WEBAUTHN_ASSERTION* assertion) => WebAuthNFreeAssertion(assertion);

    public int GetPlatformCredentialList(WEBAUTHN_GET_CREDENTIALS_OPTIONS* options, WEBAUTHN_CREDENTIAL_DETAILS_LIST** list) =>
        WebAuthNGetPlatformCredentialList(options, list);

    public void FreePlatformCredentialList(WEBAUTHN_CREDENTIAL_DETAILS_LIST* list) => WebAuthNFreePlatformCredentialList(list);

    public int GetCancellationId(out Guid id) => WebAuthNGetCancellationId(out id);

    public int CancelCurrentOperation(Guid id) => WebAuthNCancelCurrentOperation(in id);

    public string GetErrorName(int result) => Marshal.PtrToStringUni(WebAuthNGetErrorName(result)) ?? "";

    nint IWebAuthnApi.GetActiveWindow() => GetActiveWindow();

    [LibraryImport("webauthn.dll")]
    private static partial uint WebAuthNGetApiVersionNumber();

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNIsUserVerifyingPlatformAuthenticatorAvailable(out int available);

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNAuthenticatorMakeCredential(nint window, WEBAUTHN_RP_ENTITY_INFORMATION* rp,
        WEBAUTHN_USER_ENTITY_INFORMATION* user, WEBAUTHN_COSE_CREDENTIAL_PARAMETERS* parameters, WEBAUTHN_CLIENT_DATA* clientData,
        WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS* options, WEBAUTHN_CREDENTIAL_ATTESTATION** attestation);

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNAuthenticatorGetAssertion(nint window, char* rpId, WEBAUTHN_CLIENT_DATA* clientData,
        WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS* options, WEBAUTHN_ASSERTION** assertion);

    [LibraryImport("webauthn.dll")]
    private static partial void WebAuthNFreeCredentialAttestation(WEBAUTHN_CREDENTIAL_ATTESTATION* attestation);

    [LibraryImport("webauthn.dll")]
    private static partial void WebAuthNFreeAssertion(WEBAUTHN_ASSERTION* assertion);

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNGetPlatformCredentialList(WEBAUTHN_GET_CREDENTIALS_OPTIONS* options,
        WEBAUTHN_CREDENTIAL_DETAILS_LIST** list);

    [LibraryImport("webauthn.dll")]
    private static partial void WebAuthNFreePlatformCredentialList(WEBAUTHN_CREDENTIAL_DETAILS_LIST* list);

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNGetCancellationId(out Guid id);

    [LibraryImport("webauthn.dll")]
    private static partial int WebAuthNCancelCurrentOperation(in Guid id);

    [LibraryImport("webauthn.dll")]
    private static partial nint WebAuthNGetErrorName(int result);

    [LibraryImport("user32.dll")]
    private static partial nint GetActiveWindow();
}

// The structures of webauthn.h, each up to the version this authenticator fills or reads; dwVersion says which fields
// Windows reads or wrote (see WindowsAuthenticator for the versions per API version).

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_RP_ENTITY_INFORMATION
{
    public uint dwVersion;
    public char* pwszId;
    public char* pwszName;
    public char* pwszIcon;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_USER_ENTITY_INFORMATION
{
    public uint dwVersion;
    public uint cbId;
    public byte* pbId;
    public char* pwszName;
    public char* pwszIcon;
    public char* pwszDisplayName;
}

// WebAuthNGetPlatformCredentialList's options (version 1) and result (#1427).
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_GET_CREDENTIALS_OPTIONS
{
    public uint dwVersion;
    public char* pwszRpId;
    public int bBrowserInPrivateMode;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL_DETAILS
{
    public uint dwVersion;
    public uint cbCredentialID;
    public byte* pbCredentialID;
    public WEBAUTHN_RP_ENTITY_INFORMATION* pRpInformation;
    public WEBAUTHN_USER_ENTITY_INFORMATION* pUserInformation;
    public int bRemovable;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL_DETAILS_LIST
{
    public uint cCredentialDetails;
    public WEBAUTHN_CREDENTIAL_DETAILS** ppCredentialDetails;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CLIENT_DATA
{
    public uint dwVersion;
    public uint cbClientDataJSON;
    public byte* pbClientDataJSON;
    public char* pwszHashAlgId;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_COSE_CREDENTIAL_PARAMETER
{
    public uint dwVersion;
    public char* pwszCredentialType;
    public int lAlg;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_COSE_CREDENTIAL_PARAMETERS
{
    public uint cCredentialParameters;
    public WEBAUTHN_COSE_CREDENTIAL_PARAMETER* pCredentialParameters;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL
{
    public uint dwVersion;
    public uint cbId;
    public byte* pbId;
    public char* pwszCredentialType;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIALS
{
    public uint cCredentials;
    public WEBAUTHN_CREDENTIAL* pCredentials;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL_EX
{
    public uint dwVersion;
    public uint cbId;
    public byte* pbId;
    public char* pwszCredentialType;
    public uint dwTransports;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL_LIST
{
    public uint cCredentials;
    public WEBAUTHN_CREDENTIAL_EX** ppCredentials;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_EXTENSIONS
{
    public uint cExtensions;
    public void* pExtensions;
}

/// <summary>WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS up to version 4.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS
{
    public uint dwVersion;
    public uint dwTimeoutMilliseconds;
    public WEBAUTHN_CREDENTIALS CredentialList;
    public WEBAUTHN_EXTENSIONS Extensions;
    public uint dwAuthenticatorAttachment;
    public int bRequireResidentKey;
    public uint dwUserVerificationRequirement;
    public uint dwAttestationConveyancePreference;
    public uint dwFlags;

    // Version 2.
    public Guid* pCancellationId;

    // Version 3.
    public WEBAUTHN_CREDENTIAL_LIST* pExcludeCredentialList;

    // Version 4.
    public uint dwEnterpriseAttestation;
    public uint dwLargeBlobSupport;
    public int bPreferResidentKey;
}

/// <summary>WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS up to version 4.</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS
{
    public uint dwVersion;
    public uint dwTimeoutMilliseconds;
    public WEBAUTHN_CREDENTIALS CredentialList;
    public WEBAUTHN_EXTENSIONS Extensions;
    public uint dwAuthenticatorAttachment;
    public uint dwUserVerificationRequirement;
    public uint dwFlags;

    // Version 2.
    public char* pwszU2fAppId;
    public int* pbU2fAppId;

    // Version 3.
    public Guid* pCancellationId;

    // Version 4.
    public WEBAUTHN_CREDENTIAL_LIST* pAllowCredentialList;
}

/// <summary>WEBAUTHN_CREDENTIAL_ATTESTATION up to version 4 (bResidentKey).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_CREDENTIAL_ATTESTATION
{
    public uint dwVersion;
    public char* pwszFormatType;
    public uint cbAuthenticatorData;
    public byte* pbAuthenticatorData;
    public uint cbAttestation;
    public byte* pbAttestation;
    public uint dwAttestationDecodeType;
    public void* pvAttestationDecode;
    public uint cbAttestationObject;
    public byte* pbAttestationObject;
    public uint cbCredentialId;
    public byte* pbCredentialId;

    // Version 2.
    public WEBAUTHN_EXTENSIONS Extensions;

    // Version 3.
    public uint dwUsedTransport;

    // Version 4.
    public int bEpAtt;
    public int bLargeBlobSupported;
    public int bResidentKey;
}

/// <summary>WEBAUTHN_ASSERTION up to version 4 (dwUsedTransport).</summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WEBAUTHN_ASSERTION
{
    public uint dwVersion;
    public uint cbAuthenticatorData;
    public byte* pbAuthenticatorData;
    public uint cbSignature;
    public byte* pbSignature;
    public WEBAUTHN_CREDENTIAL Credential;
    public uint cbUserId;
    public byte* pbUserId;

    // Version 2.
    public WEBAUTHN_EXTENSIONS Extensions;
    public uint cbCredLargeBlob;
    public byte* pbCredLargeBlob;
    public uint dwCredLargeBlobStatus;

    // Version 3.
    public void* pHmacSecret;

    // Version 4.
    public uint dwUsedTransport;
}
