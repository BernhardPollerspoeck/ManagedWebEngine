using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Fido2;

namespace ManagedWebEngine.Auth.Fido2.Tests;

/// <summary>The libfido2 authenticator (#1388) against a faked native layer: the prompts, the PIN, the errors and fido_dev_cancel.</summary>
public sealed class Fido2AuthenticatorTests
{
    private static readonly byte[] Hash = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    private static readonly byte[] AuthData = [1, 2, 3, 4, 5];

    [Fact]
    public async Task A_credential_without_pin_asks_for_a_touch_and_builds_the_attestation_object()
    {
        var device = new FakeDevice();
        var prompts = new Prompts();
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        var result = await authenticator.MakeCredentialAsync(Create(), TestContext.Current.CancellationToken);

        Assert.Equal(device.CredentialId, result.CredentialId);
        Assert.Equal(["usb"], result.Transports);
        Assert.Equal(AuthenticatorAttachment.CrossPlatform, result.Attachment);
        Assert.Null(device.LastPin);
        Assert.Equal(-7, device.LastCredential!.Algorithm);
        Assert.Equal([AuthenticatorPromptKind.TouchKey], prompts.Kinds);
        Assert.True(prompts.Closed[0].IsCancellationRequested);
        Assert.True(prompts.Seen[0].Registration);
        var attestation = (CborMap)Cbor.Decode(result.AttestationObject)!;
        Assert.Equal("packed", attestation.Get("fmt"));
        Assert.Equal(AuthData, attestation.Get("authData"));
        var statement = (CborMap)attestation.Get("attStmt")!;
        Assert.Equal(-7L, statement.Get("alg"));
        Assert.Equal(device.Signature, statement.Get("sig"));
        Assert.Equal(device.Certificate, Assert.Single((List<object?>)statement.Get("x5c")!));
        Assert.True(device.Disposed, "the key is closed after the operation");
    }

    [Fact]
    public async Task A_discoverable_credential_on_a_key_with_pin_asks_for_the_pin_and_hands_it_to_the_key()
    {
        var device = new FakeDevice { HasPin = true };
        var prompts = new Prompts { Pins = { "1234" } };
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        var result = await authenticator.MakeCredentialAsync(Create(ResidentKeyRequirement.Required), TestContext.Current.CancellationToken);

        Assert.Equal("1234", device.LastPin);
        Assert.True(device.LastCredential!.ResidentKey);
        Assert.True(result.ResidentKey);
        Assert.Equal([AuthenticatorPromptKind.PinNeeded, AuthenticatorPromptKind.TouchKey], prompts.Kinds);
        Assert.Equal(8, prompts.Seen[0].RetriesLeft);
    }

    [Fact]
    public async Task A_wrong_pin_asks_again_with_the_retries_left()
    {
        var device = new FakeDevice { HasPin = true };
        var prompts = new Prompts { Pins = { "0000", "1234" } };
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        await authenticator.MakeCredentialAsync(Create(ResidentKeyRequirement.Required), TestContext.Current.CancellationToken);

        Assert.Equal([8, 7], prompts.Seen.Where(p => p.Kind == AuthenticatorPromptKind.PinNeeded).Select(p => p.RetriesLeft));
        Assert.Equal("1234", device.LastPin);
    }

    [Fact]
    public async Task A_blocked_pin_shows_the_error_and_fails_with_not_allowed()
    {
        var device = new FakeDevice { HasPin = true, Retries = 1 };
        var prompts = new Prompts { Pins = { "0000" } };
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        var error = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(ResidentKeyRequirement.Required), TestContext.Current.CancellationToken));

        Assert.Equal(AuthenticatorErrorKind.NotAllowed, error.Kind);
        Assert.Equal(AuthenticatorPromptKind.Error, prompts.Kinds[^1]);
    }

    [Fact]
    public async Task A_credential_of_the_exclude_list_on_the_key_fails_with_invalid_state()
    {
        var device = new FakeDevice();
        var authenticator = Authenticator(new FakeLibrary(device), new Prompts());

        var error = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(exclude: device.CredentialId), TestContext.Current.CancellationToken));

        Assert.Equal(AuthenticatorErrorKind.InvalidState, error.Kind);
        Assert.Equal("InvalidStateError", error.DomExceptionName);
    }

    [Fact]
    public async Task A_discoverable_sign_in_with_several_accounts_asks_which_one()
    {
        var device = new FakeDevice
        {
            HasPin = true,
            Assertions =
            [
                new Fido2Assertion([1], AuthData, [9], [0xa1], "anna@example.com", "Anna"),
                new Fido2Assertion([2], AuthData, [8], [0xb2], "bert@example.com", "Bert"),
            ],
        };
        var prompts = new Prompts { Pins = { "1234" }, Account = 1 };
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        var result = await authenticator.GetAssertionAsync(new GetAssertionRequest("example.com", Hash, [], UserVerificationRequirement.Preferred,
            TimeSpan.FromMinutes(1)), TestContext.Current.CancellationToken);

        Assert.Equal([AuthenticatorPromptKind.PinNeeded, AuthenticatorPromptKind.TouchKey, AuthenticatorPromptKind.ChooseAccount], prompts.Kinds);
        Assert.All(prompts.Seen, p => Assert.False(p.Registration));
        var accounts = prompts.Seen[2].Accounts!;
        Assert.Equal(["anna@example.com", "bert@example.com"], accounts.Select(a => a.Name));
        Assert.Equal([2], result.CredentialId);
        Assert.Equal([0xb2], result.UserHandle);
        Assert.Equal([8], result.Signature);
        Assert.Equal("1234", device.LastPin);
    }

    [Fact]
    public async Task Abbrechen_in_the_touch_prompt_cancels_the_key_and_fails_with_not_allowed()
    {
        var device = new FakeDevice { WaitForTouch = true };
        var prompts = new Prompts { CancelTouch = true };
        var authenticator = Authenticator(new FakeLibrary(device), prompts);

        var error = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(), TestContext.Current.CancellationToken));

        Assert.Equal(AuthenticatorErrorKind.NotAllowed, error.Kind);
        Assert.True(device.Cancelled, "fido_dev_cancel was called");
    }

    [Fact]
    public async Task Without_a_key_the_insert_prompt_shows_and_closes_once_a_key_is_plugged_in()
    {
        var device = new FakeDevice();
        var library = new FakeLibrary(device) { Plugged = false };
        var prompts = new Prompts();
        prompts.OnInsert = () => library.Plugged = true;
        var authenticator = Authenticator(library, prompts);

        await authenticator.MakeCredentialAsync(Create(), TestContext.Current.CancellationToken);

        Assert.Equal([AuthenticatorPromptKind.InsertKey, AuthenticatorPromptKind.TouchKey], prompts.Kinds);
        Assert.True(prompts.Closed[0].IsCancellationRequested);
    }

    [Fact]
    public async Task Without_a_key_the_operation_times_out_with_not_allowed_and_closes_the_insert_prompt()
    {
        var library = new FakeLibrary(new FakeDevice()) { Plugged = false };
        var prompts = new Prompts();
        var authenticator = Authenticator(library, prompts);

        var error = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(timeout: TimeSpan.FromMilliseconds(200)), TestContext.Current.CancellationToken));

        Assert.Equal(AuthenticatorErrorKind.NotAllowed, error.Kind);
        Assert.Contains("timed out", error.Message, StringComparison.Ordinal);
        Assert.Equal([AuthenticatorPromptKind.InsertKey], prompts.Kinds);
        Assert.True(prompts.Closed[0].IsCancellationRequested);
    }

    [Fact]
    public async Task A_timeout_while_the_key_waits_for_a_touch_cancels_the_key()
    {
        var device = new FakeDevice { WaitForTouch = true };
        var authenticator = Authenticator(new FakeLibrary(device), new Prompts());

        var error = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(timeout: TimeSpan.FromMilliseconds(200)), TestContext.Current.CancellationToken));

        Assert.Equal(AuthenticatorErrorKind.NotAllowed, error.Kind);
        Assert.True(device.Cancelled);
    }

    [Fact]
    public async Task Without_a_prompt_handler_a_pin_prompt_is_cancelled_and_the_platform_authenticator_is_not_there()
    {
        var authenticator = new Fido2Authenticator(new FakeLibrary(new FakeDevice { HasPin = true }), prompt: null);

        await Assert.ThrowsAsync<AuthenticatorException>(() =>
            authenticator.MakeCredentialAsync(Create(ResidentKeyRequirement.Required), TestContext.Current.CancellationToken));
        Assert.False(await authenticator.IsUserVerifyingPlatformAuthenticatorAvailableAsync(TestContext.Current.CancellationToken));
    }

    private static Fido2Authenticator Authenticator(FakeLibrary library, Prompts prompts) =>
        new(library, prompts.Handle) { PollInterval = TimeSpan.FromMilliseconds(10) };

    private static MakeCredentialRequest Create(ResidentKeyRequirement residentKey = ResidentKeyRequirement.Discouraged, byte[]? exclude = null,
        TimeSpan? timeout = null) =>
        new(new RelyingParty("example.com", "Example"), new UserEntity([7, 7], "anna@example.com", "Anna"), Hash, [-7, -257],
            exclude is null ? [] : [new CredentialDescriptor(exclude, ["usb"])],
            new AuthenticatorSelection(residentKey, UserVerificationRequirement.Preferred, null), AttestationPreference.None,
            timeout ?? TimeSpan.FromMinutes(1));

    // The host's side: records the prompts and answers them as the person would.
    private sealed class Prompts
    {
        public List<AuthenticatorPrompt> Seen { get; } = [];
        public List<CancellationToken> Closed { get; } = [];
        public List<string> Pins { get; } = [];
        public int Account { get; init; } = -1;
        public bool CancelTouch { get; init; }
        public Action? OnInsert { get; set; }
        public List<AuthenticatorPromptKind> Kinds => [.. Seen.Select(p => p.Kind)];
        private int _pin;

        public Task<AuthenticatorPromptAnswer> Handle(AuthenticatorPrompt prompt, CancellationToken closed)
        {
            lock (Seen)
            {
                Seen.Add(prompt);
                Closed.Add(closed);
            }

            switch (prompt.Kind)
            {
                case AuthenticatorPromptKind.PinNeeded:
                    return Task.FromResult(new AuthenticatorPromptAnswer(false, Pins[_pin++]));
                case AuthenticatorPromptKind.ChooseAccount:
                    return Task.FromResult(new AuthenticatorPromptAnswer(false, Account: Account));
                case AuthenticatorPromptKind.TouchKey when CancelTouch:
                    return Task.FromResult(new AuthenticatorPromptAnswer(true));
                case AuthenticatorPromptKind.InsertKey:
                    OnInsert?.Invoke();
                    break;
            }

            // An open prompt: answered only when the authenticator closes it.
            var open = new TaskCompletionSource<AuthenticatorPromptAnswer>();
            closed.Register(() => open.TrySetCanceled());
            return open.Task;
        }
    }

    private sealed class FakeLibrary(FakeDevice device) : IFido2Library
    {
        public bool Plugged { get; set; } = true;

        public IReadOnlyList<string> DevicePaths() => Plugged ? ["/dev/hidraw3"] : [];

        public int Open(string path, out IFido2Device? opened)
        {
            opened = device;
            return Fido2Error.Ok;
        }
    }

    // A key with PIN "1234" and 8 tries that holds one credential; WaitForTouch: make and get block until cancelled.
    private sealed class FakeDevice : IFido2Device
    {
        private readonly ManualResetEventSlim _cancel = new();

        public bool HasPin { get; init; }
        public int Retries { get; set; } = 8;
        public bool WaitForTouch { get; init; }
        public bool Cancelled { get; private set; }
        public bool Disposed { get; private set; }
        public string? LastPin { get; private set; }
        public Fido2CredentialRequest? LastCredential { get; private set; }
        public byte[] CredentialId { get; } = [0xc1, 0xc2, 0xc3];
        public byte[] Signature { get; } = [0x30, 0x01];
        public byte[] Certificate { get; } = [0x30, 0x02];
        public IReadOnlyList<Fido2Assertion> Assertions { get; init; } = [];

        public int PinRetries() => Retries;

        public int MakeCredential(Fido2CredentialRequest request, string? pin, out Fido2Credential? credential)
        {
            credential = null;
            LastCredential = request;
            if (Check(pin) is var check and not Fido2Error.Ok)
            {
                return check;
            }

            if (request.Exclude.Any(id => id.SequenceEqual(CredentialId)))
            {
                return Fido2Error.CredentialExcluded;
            }

            credential = new Fido2Credential(CredentialId, "packed", AuthData, Signature, Certificate);
            return Fido2Error.Ok;
        }

        public int GetAssertion(Fido2AssertionRequest request, string? pin, out IReadOnlyList<Fido2Assertion> assertions)
        {
            assertions = [];
            if (Check(pin) is var check and not Fido2Error.Ok)
            {
                return check;
            }

            assertions = Assertions;
            return Fido2Error.Ok;
        }

        public void Cancel()
        {
            Cancelled = true;
            _cancel.Set();
        }

        public void Dispose() => Disposed = true;

        private int Check(string? pin)
        {
            LastPin = pin;
            if (HasPin && pin is not null && pin != "1234")
            {
                return --Retries == 0 ? Fido2Error.PinBlocked : Fido2Error.PinInvalid;
            }

            if (WaitForTouch)
            {
                _cancel.Wait(TimeSpan.FromSeconds(10));
                return Fido2Error.KeepaliveCancel;
            }

            return Fido2Error.Ok;
        }
    }
}
