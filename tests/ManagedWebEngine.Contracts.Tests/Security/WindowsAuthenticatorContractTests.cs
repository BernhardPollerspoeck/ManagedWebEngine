using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Windows;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Security;

/// <summary>
/// The Windows authenticator (#1387) against <see cref="AuthenticatorContract"/>, over a faked webauthn.dll that answers
/// through the software authenticator: like Windows it gets only the clientDataJSON and hashes it itself, so the suite's
/// signatures verify only when the JSON reaches it; its failures come back as webauthn.dll's HRESULTs.
/// </summary>
public sealed class WindowsAuthenticatorContractTests : AuthenticatorContract
{
    // The faked webauthn.dll of the authenticator Create made last (each test makes one).
    private SoftwareWebAuthnDll? _dll;

    protected override IAuthenticator Create() => new WindowsAuthenticator(_dll = new SoftwareWebAuthnDll(), () => 1);

    protected override void HoldOperations(IAuthenticator authenticator) =>
        _dll!.Software.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>webauthn.dll faked over the software authenticator: structures in, structures and HRESULTs out.</summary>
    private sealed unsafe class SoftwareWebAuthnDll : IWebAuthnApi
    {
        private readonly Guid _cancellationId = Guid.NewGuid();
        private CancellationTokenSource _operation = new();

        public SoftwareAuthenticator Software { get; } = new();

        public uint GetApiVersionNumber() => 4;

        public int IsUserVerifyingPlatformAuthenticatorAvailable(out bool available)
        {
            available = true;
            return 0;
        }

        public int MakeCredential(nint window, WEBAUTHN_RP_ENTITY_INFORMATION* rp, WEBAUTHN_USER_ENTITY_INFORMATION* user,
            WEBAUTHN_COSE_CREDENTIAL_PARAMETERS* parameters, WEBAUTHN_CLIENT_DATA* clientData,
            WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS* options, WEBAUTHN_CREDENTIAL_ATTESTATION** attestation)
        {
            var algorithms = new int[parameters->cCredentialParameters];
            for (var i = 0; i < algorithms.Length; i++)
            {
                algorithms[i] = parameters->pCredentialParameters[i].lAlg;
            }

            var residentKey = options->bRequireResidentKey != 0 ? ResidentKeyRequirement.Required
                : options->bPreferResidentKey != 0 ? ResidentKeyRequirement.Preferred : ResidentKeyRequirement.Discouraged;
            var request = new MakeCredentialRequest(new RelyingParty(Text(rp->pwszId), Text(rp->pwszName)),
                new UserEntity(Bytes(user->pbId, user->cbId), Text(user->pwszName), Text(user->pwszDisplayName)), Hash(clientData),
                algorithms, List(options->pExcludeCredentialList),
                new AuthenticatorSelection(residentKey, UserVerificationRequirement.Preferred, null), AttestationPreference.None,
                TimeSpan.FromMilliseconds(options->dwTimeoutMilliseconds));
            return Run(() => Software.MakeCredentialAsync(request, _operation.Token), made =>
            {
                var native = (WEBAUTHN_CREDENTIAL_ATTESTATION*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_CREDENTIAL_ATTESTATION));
                native->dwVersion = 4;
                native->cbCredentialId = (uint)made.CredentialId.Length;
                native->pbCredentialId = Native(made.CredentialId);
                native->cbAttestationObject = (uint)made.AttestationObject.Length;
                native->pbAttestationObject = Native(made.AttestationObject);
                native->dwUsedTransport = 0x10;
                native->bResidentKey = made.ResidentKey == true ? 1 : 0;
                *attestation = native;
            });
        }

        public int GetAssertion(nint window, char* rpId, WEBAUTHN_CLIENT_DATA* clientData, WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS* options,
            WEBAUTHN_ASSERTION** assertion)
        {
            var request = new GetAssertionRequest(Text(rpId), Hash(clientData), List(options->pAllowCredentialList),
                UserVerificationRequirement.Preferred, TimeSpan.FromMilliseconds(options->dwTimeoutMilliseconds));
            return Run(() => Software.GetAssertionAsync(request, _operation.Token), signed =>
            {
                var native = (WEBAUTHN_ASSERTION*)NativeMemory.AllocZeroed((nuint)sizeof(WEBAUTHN_ASSERTION));
                native->dwVersion = 4;
                native->Credential.cbId = (uint)signed.CredentialId.Length;
                native->Credential.pbId = Native(signed.CredentialId);
                native->cbAuthenticatorData = (uint)signed.AuthenticatorData.Length;
                native->pbAuthenticatorData = Native(signed.AuthenticatorData);
                native->cbSignature = (uint)signed.Signature.Length;
                native->pbSignature = Native(signed.Signature);
                native->cbUserId = (uint)(signed.UserHandle?.Length ?? 0);
                native->pbUserId = signed.UserHandle is { } handle ? Native(handle) : null;
                native->dwUsedTransport = 0x10;
                *assertion = native;
            });
        }

        public void FreeCredentialAttestation(WEBAUTHN_CREDENTIAL_ATTESTATION* attestation)
        {
            NativeMemory.Free(attestation->pbCredentialId);
            NativeMemory.Free(attestation->pbAttestationObject);
            NativeMemory.Free(attestation);
        }

        public void FreeAssertion(WEBAUTHN_ASSERTION* assertion)
        {
            NativeMemory.Free(assertion->Credential.pbId);
            NativeMemory.Free(assertion->pbAuthenticatorData);
            NativeMemory.Free(assertion->pbSignature);
            NativeMemory.Free(assertion->pbUserId);
            NativeMemory.Free(assertion);
        }

        // The contract does not list passkeys (#1427): the platform holds none here (NTE_NOT_FOUND).
        public int GetPlatformCredentialList(WEBAUTHN_GET_CREDENTIALS_OPTIONS* options, WEBAUTHN_CREDENTIAL_DETAILS_LIST** list)
        {
            *list = null;
            return unchecked((int)0x80090011);
        }

        public void FreePlatformCredentialList(WEBAUTHN_CREDENTIAL_DETAILS_LIST* list)
        {
        }

        public int GetCancellationId(out Guid id)
        {
            id = _cancellationId;
            return 0;
        }

        public int CancelCurrentOperation(Guid id)
        {
            if (id == _cancellationId)
            {
                _operation.Cancel();
            }

            return 0;
        }

        public string GetErrorName(int result) => result == WindowsAuthenticator.NteExists ? "InvalidStateError" : "NotAllowedError";

        public nint GetActiveWindow() => 0;

        // The software authenticator's answer, or webauthn.dll's HRESULT of its failure.
        private int Run<T>(Func<Task<T>> operation, Action<T> write)
        {
            try
            {
                write(operation().GetAwaiter().GetResult());
                return 0;
            }
            catch (OperationCanceledException)
            {
                _operation = new CancellationTokenSource();
                return WindowsAuthenticator.ErrorCancelled;
            }
            catch (AuthenticatorException failure)
            {
                return failure.Kind switch
                {
                    AuthenticatorErrorKind.InvalidState => WindowsAuthenticator.NteExists,
                    AuthenticatorErrorKind.NotSupported => WindowsAuthenticator.NteNotSupported,
                    _ => WindowsAuthenticator.NteNotFound,
                };
            }
        }

        // Windows gets the clientDataJSON and hashes it itself with the named algorithm.
        private static byte[] Hash(WEBAUTHN_CLIENT_DATA* clientData)
        {
            Assert.Equal("SHA-256", Text(clientData->pwszHashAlgId));
            return SHA256.HashData(Bytes(clientData->pbClientDataJSON, clientData->cbClientDataJSON));
        }

        private static CredentialDescriptor[] List(WEBAUTHN_CREDENTIAL_LIST* list)
        {
            var credentials = new CredentialDescriptor[list is null ? 0 : list->cCredentials];
            for (var i = 0; i < credentials.Length; i++)
            {
                credentials[i] = new CredentialDescriptor(Bytes(list->ppCredentials[i]->pbId, list->ppCredentials[i]->cbId), []);
            }

            return credentials;
        }

        private static string Text(char* text) => text is null ? "" : new string(text);

        private static byte[] Bytes(byte* data, uint length) => data is null ? [] : new ReadOnlySpan<byte>(data, (int)length).ToArray();

        private static byte* Native(byte[] bytes)
        {
            var block = (byte*)NativeMemory.Alloc((nuint)Math.Max(bytes.Length, 1));
            bytes.CopyTo(new Span<byte>(block, bytes.Length));
            return block;
        }
    }
}
