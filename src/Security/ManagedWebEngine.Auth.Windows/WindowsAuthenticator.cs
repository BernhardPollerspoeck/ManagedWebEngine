using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Auth.Windows;

/// <summary>
/// The Windows authenticator (#1387): WebAuthn through the system's webauthn.dll, so Windows shows its own dialog (Windows
/// Hello, security keys, phones and registered password managers), owned by the window <c>ownerWindow</c> names (the active
/// window of the calling thread when it names none). Needs Windows 10 1903 or later (webauthn.dll API version 1); a
/// "preferred" discoverable credential needs API version 3 (Windows 10 21H1), before it the request does not ask for one.
/// Without webauthn.dll <see cref="IsAvailable"/> is false. The operations block in webauthn.dll on a thread of their own;
/// a cancelled token cancels the open Windows dialog (WebAuthNCancelCurrentOperation).
/// </summary>
public sealed unsafe class WindowsAuthenticator : IAuthenticator
{
    private const uint RpEntityVersion = 1;
    private const uint UserEntityVersion = 1;
    private const uint ClientDataVersion = 1;
    private const uint CoseParameterVersion = 1;
    private const uint CredentialExVersion = 1;
    private const uint GetAssertionOptionsVersion = 4;

    private const uint AttachmentAny = 0;
    private const uint AttachmentPlatform = 1;
    private const uint AttachmentCrossPlatform = 2;
    private const uint VerificationRequired = 1;
    private const uint VerificationPreferred = 2;
    private const uint VerificationDiscouraged = 3;
    private const uint ConveyanceNone = 1;
    private const uint ConveyanceIndirect = 2;
    private const uint ConveyanceDirect = 3;

    private const uint TransportUsb = 0x1;
    private const uint TransportNfc = 0x2;
    private const uint TransportBle = 0x4;
    private const uint TransportInternal = 0x10;
    private const uint TransportHybrid = 0x20;
    private const uint TransportSmartCard = 0x40;

    internal const int NteExists = unchecked((int)0x8009000F);
    internal const int NteNotFound = unchecked((int)0x80090011);
    internal const int NteInvalidParameter = unchecked((int)0x80090027);
    internal const int NteNotSupported = unchecked((int)0x80090029);
    internal const int NteDeviceNotFound = unchecked((int)0x80090035);
    internal const int NteUserCancelled = unchecked((int)0x80090036);
    internal const int ErrorCancelled = unchecked((int)0x800704C7);
    internal const int ErrorTimeout = unchecked((int)0x800705B4);

    private readonly IWebAuthnApi _api;
    private readonly Func<nint> _ownerWindow;
    private uint? _apiVersion;

    /// <summary>The authenticator on webauthn.dll; <paramref name="ownerWindow"/> names the window that owns the dialog.</summary>
    [SupportedOSPlatform("windows")]
    public WindowsAuthenticator(Func<nint>? ownerWindow = null)
        : this(new WebAuthnDll(), ownerWindow)
    {
    }

    internal WindowsAuthenticator(IWebAuthnApi api, Func<nint>? ownerWindow)
    {
        _api = api;
        _ownerWindow = ownerWindow ?? (() => 0);
    }

    /// <summary>The API version of the installed webauthn.dll; 0 without one (before Windows 10 1903).</summary>
    public uint ApiVersion => _apiVersion ??= ReadApiVersion();

    public bool IsAvailable => ApiVersion >= 1;

    public Task<bool> IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken cancellationToken)
    {
        if (!IsAvailable)
        {
            return Task.FromResult(false);
        }

        return Task.Run(() => _api.IsUserVerifyingPlatformAuthenticatorAvailable(out var available) == 0 && available, cancellationToken);
    }

    public Task<MakeCredentialResult> MakeCredentialAsync(MakeCredentialRequest request, CancellationToken cancellationToken)
    {
        // The owner is read here, on the caller's (the UI) thread: GetActiveWindow answers only for the calling thread.
        var window = OwnerWindow();
        var clientData = ClientData(request.ClientDataJson);
        return RunAsync(cancellation => MakeCredential(window, request, clientData, cancellation), cancellationToken);
    }

    public Task<GetAssertionResult> GetAssertionAsync(GetAssertionRequest request, CancellationToken cancellationToken)
    {
        var window = OwnerWindow();
        var clientData = ClientData(request.ClientDataJson);
        return RunAsync(cancellation => GetAssertion(window, request, clientData, cancellation), cancellationToken);
    }

    /// <summary>WebAuthNGetPlatformCredentialList came with API version 4 (#1427).</summary>
    public bool CanListDiscoverableCredentials => ApiVersion >= 4;

    public Task<IReadOnlyList<DiscoverableCredential>> GetDiscoverableCredentialsAsync(string rpId, CancellationToken cancellationToken)
    {
        if (!CanListDiscoverableCredentials)
        {
            return Task.FromResult<IReadOnlyList<DiscoverableCredential>>([]);
        }

        return Task.Run(() => ListCredentials(rpId), cancellationToken);
    }

    // NTE_NOT_FOUND: the platform holds no passkey of the RP.
    private const int NotFound = unchecked((int)0x80090011);

    private unsafe IReadOnlyList<DiscoverableCredential> ListCredentials(string rpId)
    {
        WEBAUTHN_CREDENTIAL_DETAILS_LIST* list = null;
        fixed (char* id = rpId)
        {
            var options = new WEBAUTHN_GET_CREDENTIALS_OPTIONS { dwVersion = 1, pwszRpId = id };
            var result = _api.GetPlatformCredentialList(&options, &list);
            if (result == NotFound)
            {
                return [];
            }

            if (result != 0)
            {
                throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, _api.GetErrorName(result));
            }

            if (list is null)
            {
                return [];
            }
        }

        try
        {
            var credentials = new List<DiscoverableCredential>();
            for (var i = 0; i < list->cCredentialDetails; i++)
            {
                var details = list->ppCredentialDetails[i];
                var user = details->pUserInformation;
                credentials.Add(new DiscoverableCredential(new ReadOnlySpan<byte>(details->pbCredentialID, (int)details->cbCredentialID).ToArray(),
                    new UserEntity(user is null ? [] : new ReadOnlySpan<byte>(user->pbId, (int)user->cbId).ToArray(),
                        user is null ? "" : new string(user->pwszName), user is null ? "" : new string(user->pwszDisplayName))));
            }

            return credentials;
        }
        finally
        {
            _api.FreePlatformCredentialList(list);
        }
    }

    private uint ReadApiVersion()
    {
        try
        {
            return _api.GetApiVersionNumber();
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return 0;
        }
    }

    private nint OwnerWindow() => _ownerWindow() is var window && window != 0 ? window : _api.GetActiveWindow();

    private static byte[] ClientData(byte[]? json) =>
        json ?? throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed,
            "The Windows authenticator needs the clientDataJSON of the request.");

    // webauthn.dll blocks until the person closes its dialog: the call runs on a thread of its own, and a cancelled token
    // cancels the dialog through the operation's cancellation ID.
    private Task<T> RunAsync<T>(Func<Guid?, T> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsAvailable)
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "webauthn.dll is not available (Windows 10 1903 or later).");
        }

        Guid? cancellation = _api.GetCancellationId(out var id) == 0 ? id : null;
        return Task.Factory.StartNew(() =>
        {
            using var registration = cancellation is { } cancelId
                ? cancellationToken.Register(() => _api.CancelCurrentOperation(cancelId))
                : default;

            // Cancelled before webauthn.dll started: there is no operation it could cancel, so the dialog must not open.
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return operation(cancellation);
            }
            catch (AuthenticatorException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private MakeCredentialResult MakeCredential(nint window, MakeCredentialRequest request, byte[] clientDataJson, Guid? cancellation)
    {
        using var arena = new Arena();
        var rp = new WEBAUTHN_RP_ENTITY_INFORMATION
        {
            dwVersion = RpEntityVersion,
            pwszId = arena.String(request.Rp.Id),
            pwszName = arena.String(request.Rp.Name),
        };
        var user = new WEBAUTHN_USER_ENTITY_INFORMATION
        {
            dwVersion = UserEntityVersion,
            cbId = (uint)request.User.Id.Length,
            pbId = arena.Bytes(request.User.Id),
            pwszName = arena.String(request.User.Name),
            pwszDisplayName = arena.String(request.User.DisplayName),
        };
        var publicKey = arena.String("public-key");
        var parameterArray = arena.Alloc<WEBAUTHN_COSE_CREDENTIAL_PARAMETER>(request.Algorithms.Count);
        for (var i = 0; i < request.Algorithms.Count; i++)
        {
            parameterArray[i] = new WEBAUTHN_COSE_CREDENTIAL_PARAMETER
            {
                dwVersion = CoseParameterVersion,
                pwszCredentialType = publicKey,
                lAlg = request.Algorithms[i],
            };
        }

        var parameters = new WEBAUTHN_COSE_CREDENTIAL_PARAMETERS
        {
            cCredentialParameters = (uint)request.Algorithms.Count,
            pCredentialParameters = parameterArray,
        };
        var clientData = ClientDataOf(arena, clientDataJson);
        var cancelId = cancellation is { } id ? arena.Value(id) : null;
        var residentKey = request.Selection.ResidentKey;
        var preferResidentKey = ApiVersion >= 3;
        var options = new WEBAUTHN_AUTHENTICATOR_MAKE_CREDENTIAL_OPTIONS
        {
            // Version 4 (bPreferResidentKey) from API version 3, else version 3 (the exclude list and the cancellation ID).
            dwVersion = preferResidentKey ? 4u : 3u,
            dwTimeoutMilliseconds = Milliseconds(request.Timeout),
            dwAuthenticatorAttachment = request.Selection.Attachment switch
            {
                AuthenticatorAttachment.Platform => AttachmentPlatform,
                AuthenticatorAttachment.CrossPlatform => AttachmentCrossPlatform,
                _ => AttachmentAny,
            },
            bRequireResidentKey = residentKey == ResidentKeyRequirement.Required ? 1 : 0,
            bPreferResidentKey = preferResidentKey && residentKey == ResidentKeyRequirement.Preferred ? 1 : 0,
            dwUserVerificationRequirement = Verification(request.Selection.UserVerification),
            // Enterprise attestation is out of scope (#1387): it is asked for as direct.
            dwAttestationConveyancePreference = request.Attestation switch
            {
                AttestationPreference.Indirect => ConveyanceIndirect,
                AttestationPreference.Direct or AttestationPreference.Enterprise => ConveyanceDirect,
                _ => ConveyanceNone,
            },
            pCancellationId = cancelId,
            pExcludeCredentialList = CredentialList(arena, request.ExcludeCredentials, publicKey),
        };

        WEBAUTHN_CREDENTIAL_ATTESTATION* attestation = null;
        var result = _api.MakeCredential(window, &rp, &user, &parameters, &clientData, &options, &attestation);
        try
        {
            if (result != 0 || attestation is null)
            {
                throw Failure(result);
            }

            var transports = TransportNames(attestation->dwUsedTransport);
            return new MakeCredentialResult(
                Copy(attestation->pbCredentialId, attestation->cbCredentialId),
                Copy(attestation->pbAttestationObject, attestation->cbAttestationObject),
                transports,
                Attachment(attestation->dwUsedTransport),
                attestation->dwVersion >= 4 ? attestation->bResidentKey != 0 : null);
        }
        finally
        {
            if (attestation is not null)
            {
                _api.FreeCredentialAttestation(attestation);
            }
        }
    }

    private GetAssertionResult GetAssertion(nint window, GetAssertionRequest request, byte[] clientDataJson, Guid? cancellation)
    {
        using var arena = new Arena();
        var publicKey = arena.String("public-key");
        var clientData = ClientDataOf(arena, clientDataJson);
        var options = new WEBAUTHN_AUTHENTICATOR_GET_ASSERTION_OPTIONS
        {
            dwVersion = GetAssertionOptionsVersion,
            dwTimeoutMilliseconds = Milliseconds(request.Timeout),
            dwAuthenticatorAttachment = AttachmentAny,
            dwUserVerificationRequirement = Verification(request.UserVerification),
            pCancellationId = cancellation is { } id ? arena.Value(id) : null,
            pAllowCredentialList = CredentialList(arena, request.AllowCredentials, publicKey),
        };

        WEBAUTHN_ASSERTION* assertion = null;
        var result = _api.GetAssertion(window, arena.String(request.RpId), &clientData, &options, &assertion);
        try
        {
            if (result != 0 || assertion is null)
            {
                throw Failure(result);
            }

            var used = assertion->dwVersion >= 4 ? assertion->dwUsedTransport : 0;
            return new GetAssertionResult(
                Copy(assertion->Credential.pbId, assertion->Credential.cbId),
                Copy(assertion->pbAuthenticatorData, assertion->cbAuthenticatorData),
                Copy(assertion->pbSignature, assertion->cbSignature),
                assertion->cbUserId > 0 ? Copy(assertion->pbUserId, assertion->cbUserId) : null,
                Attachment(used));
        }
        finally
        {
            if (assertion is not null)
            {
                _api.FreeAssertion(assertion);
            }
        }
    }

    /// <summary>
    /// The contract's error kind of a webauthn.dll result: NTE_EXISTS (a credential of excludeCredentials is there) is
    /// InvalidState, NTE_NOT_SUPPORTED (no requested algorithm) NotSupported; the person cancelling (NTE_USER_CANCELLED,
    /// ERROR_CANCELLED), a timeout, no matching credential or device and every other failure are NotAllowed, as WebAuthn asks
    /// so a page learns nothing about the credentials there.
    /// </summary>
    internal static AuthenticatorErrorKind KindOf(int result) => result switch
    {
        NteExists => AuthenticatorErrorKind.InvalidState,
        NteNotSupported => AuthenticatorErrorKind.NotSupported,
        _ => AuthenticatorErrorKind.NotAllowed,
    };

    private AuthenticatorException Failure(int result)
    {
        string name;
        try
        {
            name = _api.GetErrorName(result);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            name = "";
        }

        return new AuthenticatorException(KindOf(result),
            $"Windows WebAuthn failed: {(name.Length > 0 ? name : "no result")} (0x{result:X8}).");
    }

    private static WEBAUTHN_CLIENT_DATA ClientDataOf(Arena arena, byte[] json) => new()
    {
        dwVersion = ClientDataVersion,
        cbClientDataJSON = (uint)json.Length,
        pbClientDataJSON = arena.Bytes(json),
        pwszHashAlgId = arena.String("SHA-256"),
    };

    private static WEBAUTHN_CREDENTIAL_LIST* CredentialList(Arena arena, IReadOnlyList<CredentialDescriptor> credentials, char* publicKey)
    {
        var list = arena.Alloc<WEBAUTHN_CREDENTIAL_LIST>(1);
        var pointers = arena.Alloc<nint>(credentials.Count);
        for (var i = 0; i < credentials.Count; i++)
        {
            var credential = arena.Alloc<WEBAUTHN_CREDENTIAL_EX>(1);
            *credential = new WEBAUTHN_CREDENTIAL_EX
            {
                dwVersion = CredentialExVersion,
                cbId = (uint)credentials[i].Id.Length,
                pbId = arena.Bytes(credentials[i].Id),
                pwszCredentialType = publicKey,
                dwTransports = TransportFlags(credentials[i].Transports),
            };
            pointers[i] = (nint)credential;
        }

        list->cCredentials = (uint)credentials.Count;
        list->ppCredentials = (WEBAUTHN_CREDENTIAL_EX**)pointers;
        return list;
    }

    private static uint Verification(UserVerificationRequirement requirement) => requirement switch
    {
        UserVerificationRequirement.Required => VerificationRequired,
        UserVerificationRequirement.Discouraged => VerificationDiscouraged,
        _ => VerificationPreferred,
    };

    private static uint Milliseconds(TimeSpan timeout) =>
        timeout <= TimeSpan.Zero ? 0 : (uint)Math.Min(timeout.TotalMilliseconds, uint.MaxValue);

    private static readonly (uint Flag, string Name)[] Transports =
    [
        (TransportUsb, "usb"), (TransportNfc, "nfc"), (TransportBle, "ble"), (TransportInternal, "internal"),
        (TransportHybrid, "hybrid"), (TransportSmartCard, "smart-card"),
    ];

    private static uint TransportFlags(IEnumerable<string> names) =>
        names.Aggregate(0u, (all, name) => all | Transports.FirstOrDefault(t => t.Name == name).Flag);

    private static string[] TransportNames(uint flags) => [.. Transports.Where(t => (flags & t.Flag) != 0).Select(t => t.Name)];

    // The transport Windows used tells where the authenticator sits: built in (Windows Hello), or roaming.
    private static AuthenticatorAttachment? Attachment(uint usedTransport) => usedTransport switch
    {
        0 => null,
        TransportInternal => AuthenticatorAttachment.Platform,
        _ => AuthenticatorAttachment.CrossPlatform,
    };

    private static byte[] Copy(byte* data, uint length) => data is null || length == 0 ? [] : new ReadOnlySpan<byte>(data, (int)length).ToArray();

    /// <summary>The native memory of one call's structures, zeroed, freed together after the call.</summary>
    private sealed class Arena : IDisposable
    {
        private readonly List<nint> _blocks = [];

        public T* Alloc<T>(int count) where T : unmanaged
        {
            var block = (T*)NativeMemory.AllocZeroed((nuint)Math.Max(count, 1), (nuint)sizeof(T));
            _blocks.Add((nint)block);
            return block;
        }

        public T* Value<T>(T value) where T : unmanaged
        {
            var block = Alloc<T>(1);
            *block = value;
            return block;
        }

        public byte* Bytes(byte[] bytes)
        {
            var block = Alloc<byte>(bytes.Length);
            bytes.CopyTo(new Span<byte>(block, bytes.Length));
            return block;
        }

        public char* String(string text)
        {
            var block = Alloc<char>(text.Length + 1);
            text.AsSpan().CopyTo(new Span<char>(block, text.Length));
            return block;
        }

        public void Dispose()
        {
            foreach (var block in _blocks)
            {
                NativeMemory.Free((void*)block);
            }
        }
    }
}
