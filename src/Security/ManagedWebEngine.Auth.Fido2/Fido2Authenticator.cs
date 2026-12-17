namespace ManagedWebEngine.Auth.Fido2;

/// <summary>
/// The WebAuthn authenticator of USB FIDO2 security keys on Linux (#1388) on the system's libfido2: registration and sign-in,
/// discoverable passkeys with PIN. The prompts (insert key, touch key, PIN with the tries left, choose an account, error) go to
/// the host's <see cref="AuthenticatorPromptHandler"/>; without one, prompts that need an answer are cancelled. One key at a
/// time: the first key libfido2 finds is used, other keys are not touched. No platform authenticator:
/// <c>isUserVerifyingPlatformAuthenticatorAvailable()</c> is false.
/// </summary>
public sealed class Fido2Authenticator : IAuthenticator
{
    /// <summary>The library the authenticator needs: the distribution's libfido2-1.</summary>
    public const string LibraryName = Fido2Library.Name;

    // The COSE algorithms libfido2 can make: ES256, EdDSA, ES384, RS256.
    private static readonly int[] SupportedAlgorithms = [-7, -8, -35, -257];

    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

    private readonly IFido2Library _library;
    private readonly AuthenticatorPromptHandler? _prompt;

    internal Fido2Authenticator(IFido2Library library, AuthenticatorPromptHandler? prompt)
    {
        _library = library;
        _prompt = prompt;
    }

    /// <summary>How often the authenticator looks for a key while the insert prompt is open.</summary>
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>The authenticator on the system's libfido2, or null when it does not load (not Linux, or libfido2-1 is not installed).</summary>
    public static Fido2Authenticator? TryCreate(AuthenticatorPromptHandler? prompt) =>
        Fido2Library.TryLoad() ? new Fido2Authenticator(new Fido2Library(), prompt) : null;

    public bool IsAvailable => true;

    public Task<bool> IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task<MakeCredentialResult> MakeCredentialAsync(MakeCredentialRequest request, CancellationToken cancellationToken)
    {
        var algorithms = request.Algorithms.Where(SupportedAlgorithms.Contains).ToList();
        if (algorithms.Count == 0)
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.NotSupported, "The security key supports none of the requested algorithms.");
        }

        var residentKey = request.Selection.ResidentKey != ResidentKeyRequirement.Discouraged;
        var verify = request.Selection.UserVerification != UserVerificationRequirement.Discouraged;
        return await RunAsync(new Site(request.Rp.Id, Registration: true), request.Timeout, cancellationToken, async (device, site, operation) =>
        {
            var pin = device.HasPin && (verify || residentKey) ? await AskPinAsync(device, site, operation) : null;
            var algorithm = 0;
            while (true)
            {
                var call = new Fido2CredentialRequest(request.Rp.Id, request.Rp.Name, request.User.Id, request.User.Name,
                    request.User.DisplayName, request.ClientDataHash, algorithms[algorithm], residentKey,
                    pin is null && request.Selection.UserVerification == UserVerificationRequirement.Required,
                    [.. request.ExcludeCredentials.Select(c => c.Id)]);
                Fido2Credential? credential = null;
                var result = await TouchAsync(device, site, operation, () => device.MakeCredential(call, pin, out credential));
                if (result == Fido2Error.Ok)
                {
                    return new MakeCredentialResult(credential!.Id, AttestationObject(credential, call.Algorithm), ["usb"],
                        AuthenticatorAttachment.CrossPlatform, residentKey);
                }

                if (result == Fido2Error.CredentialExcluded)
                {
                    throw new AuthenticatorException(AuthenticatorErrorKind.InvalidState, "The security key already holds a credential of this account.");
                }

                if (result == Fido2Error.UnsupportedAlgorithm && ++algorithm < algorithms.Count)
                {
                    continue;
                }

                if (result == Fido2Error.UnsupportedAlgorithm)
                {
                    throw new AuthenticatorException(AuthenticatorErrorKind.NotSupported, "The security key supports none of the requested algorithms.");
                }

                pin = await PinAgainAsync(device, site, operation, result, pin);
            }
        });
    }

    public async Task<GetAssertionResult> GetAssertionAsync(GetAssertionRequest request, CancellationToken cancellationToken)
    {
        var verify = request.UserVerification != UserVerificationRequirement.Discouraged;
        return await RunAsync(new Site(request.RpId, Registration: false), request.Timeout, cancellationToken, async (device, site, operation) =>
        {
            // A discoverable sign-in (no allow list) needs the PIN on a key that has one: the key lists its accounts only then.
            var pin = device.HasPin && (verify || request.AllowCredentials.Count == 0) ? await AskPinAsync(device, site, operation) : null;
            while (true)
            {
                var call = new Fido2AssertionRequest(request.RpId, request.ClientDataHash, [.. request.AllowCredentials.Select(c => c.Id)],
                    pin is null && request.UserVerification == UserVerificationRequirement.Required);
                IReadOnlyList<Fido2Assertion> assertions = [];
                var result = await TouchAsync(device, site, operation, () => device.GetAssertion(call, pin, out assertions));
                if (result == Fido2Error.Ok && assertions.Count > 0)
                {
                    var chosen = assertions.Count == 1 ? assertions[0] : await ChooseAccountAsync(site, assertions, operation);
                    return new GetAssertionResult(chosen.CredentialId, chosen.AuthData, chosen.Signature, chosen.UserId,
                        AuthenticatorAttachment.CrossPlatform);
                }

                if (result is Fido2Error.Ok or Fido2Error.NoCredentials)
                {
                    throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "The security key holds no credential for this site.");
                }

                pin = await PinAgainAsync(device, site, operation, result, pin);
            }
        });
    }

    // The operation on the first key: waits for one (insert prompt), ends with the timeout (NotAllowedError) or the page's token
    // (OperationCanceledException), and closes the key.
    private async Task<T> RunAsync<T>(Site site, TimeSpan timeout, CancellationToken cancellationToken,
        Func<IFido2Device, Site, Operation, Task<T>> work)
    {
        using var timer = new CancellationTokenSource(timeout > TimeSpan.Zero ? timeout : DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        var operation = new Operation(linked.Token);
        try
        {
            using var device = await WaitForKeyAsync(site, operation);
            return await work(device, site, operation);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timer.IsCancellationRequested)
        {
            throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "The operation timed out.");
        }
    }

    private async Task<IFido2Device> WaitForKeyAsync(Site site, Operation operation)
    {
        using var closed = new CancellationTokenSource();
        Task<AuthenticatorPromptAnswer>? prompt = null;
        try
        {
            while (true)
            {
                if (_library.DevicePaths() is [var path, ..])
                {
                    var result = _library.Open(path, out var device);
                    if (result == Fido2Error.Ok)
                    {
                        return device!;
                    }

                    throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, $"The security key could not be opened (libfido2 error {result}).");
                }

                prompt ??= Show(Prompt(site, AuthenticatorPromptKind.InsertKey), closed.Token);
                var delay = Task.Delay(PollInterval, operation.Token);
                await Task.WhenAny(delay, prompt);
                if (prompt.IsCompletedSuccessfully && prompt.Result.Cancelled)
                {
                    throw Cancelled();
                }

                operation.Token.ThrowIfCancellationRequested();
                if (!delay.IsCompleted)
                {
                    await delay;
                }
            }
        }
        finally
        {
            closed.Cancel();
        }
    }

    // A blocking call of the key with the touch prompt open: Abbrechen in the prompt, the timeout and the page's abort cancel the
    // key (fido_dev_cancel); the prompt closes when the call returns.
    private async Task<int> TouchAsync(IFido2Device device, Site site, Operation operation, Func<int> call)
    {
        using var closed = new CancellationTokenSource();
        var cancelledByPerson = false;
        var running = Task.Run(call, CancellationToken.None);
        var prompt = Show(Prompt(site, AuthenticatorPromptKind.TouchKey), closed.Token);
        await using (operation.Token.Register(device.Cancel))
        {
            var first = await Task.WhenAny(running, prompt);
            if (first == prompt && prompt.IsCompletedSuccessfully && prompt.Result.Cancelled)
            {
                cancelledByPerson = true;
                device.Cancel();
            }

            var result = await running;
            closed.Cancel();
            operation.Token.ThrowIfCancellationRequested();
            if (cancelledByPerson || result == Fido2Error.KeepaliveCancel)
            {
                throw Cancelled();
            }

            if (result is Fido2Error.UserActionTimeout)
            {
                throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "The security key was not touched in time.");
            }

            return result;
        }
    }

    private async Task<string> AskPinAsync(IFido2Device device, Site site, Operation operation)
    {
        var answer = await AskAsync(Prompt(site, AuthenticatorPromptKind.PinNeeded, device.PinRetries()), operation);
        return answer.Pin ?? throw Cancelled();
    }

    // After a failed call: a wrong or missing PIN asks again (with the tries left); everything else ends the operation.
    private async Task<string> PinAgainAsync(IFido2Device device, Site site, Operation operation, int result, string? pin)
    {
        switch (result)
        {
            case Fido2Error.PinInvalid or Fido2Error.PinRequired or Fido2Error.PinAuthInvalid when device.HasPin:
                return await AskPinAsync(device, site, operation);
            case Fido2Error.PinBlocked:
                throw Fail(site, AuthenticatorErrorKind.NotAllowed,
                    "The security key's PIN is blocked: too many wrong tries. Reset the key to use it again.");
            case Fido2Error.PinAuthBlocked:
                throw Fail(site, AuthenticatorErrorKind.NotAllowed,
                    "Too many wrong PINs: unplug the security key and plug it in again.");
            case Fido2Error.PinRequired or Fido2Error.PinNotSet or Fido2Error.UnsupportedOption:
                throw Fail(site, AuthenticatorErrorKind.Constraint,
                    pin is null ? "The security key cannot verify the user: set a PIN on it first." : "The security key does not support this request.");
            case Fido2Error.UvBlocked or Fido2Error.UvInvalid or Fido2Error.OperationDenied or Fido2Error.NotAllowed:
                throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, "The security key did not allow the operation.");
            default:
                throw new AuthenticatorException(AuthenticatorErrorKind.NotAllowed, $"The security key failed (libfido2 error {result}).");
        }
    }

    private async Task<Fido2Assertion> ChooseAccountAsync(Site site, IReadOnlyList<Fido2Assertion> assertions, Operation operation)
    {
        var accounts = assertions.Select(a => new UserEntity(a.UserId ?? [], a.UserName ?? string.Empty, a.UserDisplayName ?? string.Empty)).ToList();
        var answer = await AskAsync(Prompt(site, AuthenticatorPromptKind.ChooseAccount, accounts: accounts), operation);
        return answer.Account >= 0 && answer.Account < assertions.Count ? assertions[answer.Account] : throw Cancelled();
    }

    // A prompt that needs an answer: cancelled without a handler; closed when the operation ends first.
    private async Task<AuthenticatorPromptAnswer> AskAsync(AuthenticatorPrompt prompt, Operation operation)
    {
        using var closed = new CancellationTokenSource();
        try
        {
            var answer = await Show(prompt, closed.Token).WaitAsync(operation.Token);
            return answer.Cancelled ? throw Cancelled() : answer;
        }
        finally
        {
            closed.Cancel();
        }
    }

    // The error prompt: shown, not waited for; the person closes it.
    private AuthenticatorException Fail(Site site, AuthenticatorErrorKind kind, string message)
    {
        _ = Show(Prompt(site, AuthenticatorPromptKind.Error, message: message), CancellationToken.None);
        return new AuthenticatorException(kind, message);
    }

    private Task<AuthenticatorPromptAnswer> Show(AuthenticatorPrompt prompt, CancellationToken closed) =>
        _prompt?.Invoke(prompt, closed) ?? Task.FromResult(new AuthenticatorPromptAnswer(Cancelled: prompt.Kind is
            AuthenticatorPromptKind.PinNeeded or AuthenticatorPromptKind.ChooseAccount));

    private static AuthenticatorException Cancelled() => new(AuthenticatorErrorKind.NotAllowed, "The operation was cancelled.");

    // The attestation object (CTAP2 / WebAuthn 6.5): fmt, attStmt and authData of the key's answer.
    internal static byte[] AttestationObject(Fido2Credential credential, int algorithm)
    {
        var statement = new CborMap();
        switch (credential.Format)
        {
            case "packed":
                // libfido2 does not hand out the statement's alg: with a certificate it is the attestation key's, ES256 on
                // every FIDO2 key; without one (self attestation) the credential's own.
                statement.Add("alg", credential.Certificate is null ? algorithm : -7);
                statement.Add("sig", credential.Signature);
                if (credential.Certificate is { } packedCertificate)
                {
                    statement.Add("x5c", new[] { packedCertificate });
                }

                break;
            case "fido-u2f":
                statement.Add("sig", credential.Signature);
                statement.Add("x5c", new[] { credential.Certificate ?? [] });
                break;
        }

        return Cbor.Encode(new CborMap
        {
            { "fmt", credential.Format is "packed" or "fido-u2f" ? credential.Format : "none" },
            { "attStmt", statement },
            { "authData", credential.AuthData },
        });
    }

    private static AuthenticatorPrompt Prompt(Site site, AuthenticatorPromptKind kind, int retries = -1, IReadOnlyList<UserEntity>? accounts = null,
        string message = "") => new(kind, site.RpId, retries, accounts, message, site.Registration);

    // The RP of the operation and whether it registers (make credential) or signs in (get assertion).
    private sealed record Site(string RpId, bool Registration);

    // The token of the whole operation: the page's abort or the timeout.
    private sealed record Operation(CancellationToken Token);
}
