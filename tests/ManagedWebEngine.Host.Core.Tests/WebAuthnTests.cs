using System.Security.Cryptography;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Windows;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Host.Core.Tests;

/// <summary>
/// WebAuthn in the web view core (#1386): its Authenticator answers the engine's requests; without one every request fails
/// with NotAllowedError; a cancelled request cancels the authenticator's operation and gets no answer.
/// </summary>
public sealed class WebAuthnTests
{
    private static readonly PageId Page = CoreHarness.Page;

    [Fact]
    public async Task Without_an_authenticator_requests_fail_with_not_allowed_and_no_platform_authenticator_is_available()
    {
        await using var harness = CoreHarness.Start();
        // The host took the default away (on Windows the Windows authenticator, #1387; libfido2 on Linux, #1388).
        harness.Core.Authenticator = null;

        harness.Deliver(Create(3));
        harness.Deliver(new WebAuthnRequested(Page, 4, WebAuthnOperation.IsUserVerifyingPlatformAuthenticatorAvailable, "https://login.example.com", "login.example.com", []));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Count() == 2);

        var answers = harness.Engine.Sent.OfType<WebAuthnAnswered>().OrderBy(a => a.RequestId).ToList();
        Assert.Equal("NotAllowedError", answers[0].Error);
        Assert.Equal("No authenticator is available.", answers[0].ErrorMessage);
        Assert.Equal(new WebAuthnAnswered(Page, 4), answers[1]);
    }

    [Fact]
    public async Task Without_libfido2_on_linux_requests_fail_with_not_allowed_naming_the_library()
    {
        // #1388: the default authenticator on Linux is the libfido2 one; where the library does not load it stays null.
        Assert.SkipUnless(OperatingSystem.IsLinux() && !System.Runtime.InteropServices.NativeLibrary.TryLoad("libfido2.so.1", out _),
            "Only on Linux without libfido2.");
        await using var harness = CoreHarness.Start();
        Assert.Null(harness.Core.Authenticator);

        harness.Deliver(Create(3));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any());

        var answer = harness.Engine.Sent.OfType<WebAuthnAnswered>().Single();
        Assert.Equal("NotAllowedError", answer.Error);
        Assert.Contains("libfido2.so.1", answer.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_authenticator_prompt_raises_the_event_and_is_answered_with_the_pin_or_closed_by_the_authenticator()
    {
        // #1388: the PIN prompt is answered later through the deferral; the touch prompt closes when the authenticator says so.
        await using var harness = CoreHarness.Start();
        var raised = new List<WebViewAuthenticatorPromptEventArgs>();
        harness.Core.AuthenticatorPromptRequested += (_, e) =>
        {
            e.GetDeferral();
            raised.Add(e);
        };

        var pin = harness.Core.PromptAsync(new AuthenticatorPrompt(AuthenticatorPromptKind.PinNeeded, "example.com", 5), CancellationToken.None);
        using var closed = new CancellationTokenSource();
        var touch = harness.Core.PromptAsync(new AuthenticatorPrompt(AuthenticatorPromptKind.TouchKey, "example.com"), closed.Token);
        harness.Pump(() => raised.Count == 2);
        Assert.Equal(AuthenticatorPromptKind.PinNeeded, raised[0].Kind);
        Assert.Equal(5, raised[0].RetriesLeft);
        raised[0].Pin = "1234";
        raised[0].Complete();
        Assert.Equal(new AuthenticatorPromptAnswer(false, "1234"), await pin);

        var closedRaised = false;
        raised[1].Closed += (_, _) => closedRaised = true;
        await closed.CancelAsync();
        harness.Pump(() => closedRaised);
        Assert.True(raised[1].IsClosed);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => touch);
    }

    [Fact]
    public async Task Without_a_handler_a_pin_prompt_is_cancelled()
    {
        await using var harness = CoreHarness.Start();

        var answer = harness.Core.PromptAsync(new AuthenticatorPrompt(AuthenticatorPromptKind.PinNeeded, "example.com"), CancellationToken.None);
        harness.Pump(() => answer.IsCompleted);

        Assert.True((await answer).Cancelled);
    }

    [Fact]
    public async Task The_authenticator_registers_and_signs_in_and_the_signature_verifies_with_the_attested_key()
    {
        await using var harness = CoreHarness.Start();
        var authenticator = new SoftwareAuthenticator();
        harness.Core.Authenticator = authenticator;

        harness.Deliver(Create(5));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any());
        var made = harness.Engine.Sent.OfType<WebAuthnAnswered>().Single();
        Assert.Null(made.Error);
        Assert.Equal(WebAuthnTransports.Internal, made.Transports);
        Assert.Equal("platform", made.Attachment);
        Assert.True(made.ResidentKey);
        var request = Assert.IsType<MakeCredentialRequest>(authenticator.Requests[0]);
        Assert.Equal(new RelyingParty("example.com", "Example"), request.Rp);
        Assert.Equal(ResidentKeyRequirement.Required, request.Selection.ResidentKey);
        Assert.Equal(UserVerificationRequirement.Preferred, request.Selection.UserVerification);

        var attestation = Assert.IsType<CborMap>(Cbor.Decode(made.AttestationObject!));
        var data = AuthenticatorData.Parse(Assert.IsType<byte[]>(attestation.Get("authData")));
        Assert.Equal(made.CredentialId, data.CredentialId);
        var key = data.CredentialPublicKey!;
        using var ec = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = (byte[])key.Get(-2)!, Y = (byte[])key.Get(-3)! },
        });

        var hash = SHA256.HashData("{\"type\":\"webauthn.get\"}"u8);
        harness.Deliver(new WebAuthnRequested(Page, 6, WebAuthnOperation.Get, "https://login.example.com", "example.com", hash));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Count() == 2);
        var signed = harness.Engine.Sent.OfType<WebAuthnAnswered>().Last();
        Assert.Null(signed.Error);
        Assert.Equal(made.CredentialId, signed.CredentialId);
        Assert.Equal([1, 2, 3], signed.UserHandle);
        Assert.True(ec.VerifyData((byte[])[.. signed.AuthenticatorData!, .. hash], signed.Signature!, HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task An_excluded_credential_is_invalid_state_and_a_cancelled_request_cancels_the_operation_without_an_answer()
    {
        await using var harness = CoreHarness.Start();
        var authenticator = new SoftwareAuthenticator();
        harness.Core.Authenticator = authenticator;
        harness.Deliver(Create(7));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any());
        var id = harness.Engine.Sent.OfType<WebAuthnAnswered>().Single().CredentialId!;

        harness.Deliver(Create(8) with { Credentials = [new WebAuthnCredentialDescriptor(id, WebAuthnTransports.Internal)] });
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Count() == 2);
        Assert.Equal("InvalidStateError", harness.Engine.Sent.OfType<WebAuthnAnswered>().Last().Error);

        authenticator.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Deliver(Create(9));
        harness.Deliver(new WebAuthnCancelled(Page, 9));
        harness.Pump(() => authenticator.Cancelled == 1);
        harness.Context.RunPending();
        Assert.DoesNotContain(harness.Engine.Sent, m => m is WebAuthnAnswered { RequestId: 9 });
    }

    [Fact]
    public async Task On_windows_the_windows_authenticator_is_the_default_and_the_client_data_json_reaches_the_authenticator()
    {
        await using var harness = CoreHarness.Start();
        if (OperatingSystem.IsWindows())
        {
            Assert.IsType<WindowsAuthenticator>(harness.Core.Authenticator);
        }
        else
        {
            Assert.Null(harness.Core.Authenticator);
        }

        var authenticator = new SoftwareAuthenticator();
        harness.Core.Authenticator = authenticator;
        harness.Deliver(Create(8) with { ClientDataJson = "{}"u8.ToArray() });
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any());

        Assert.Equal("{}"u8.ToArray(), Assert.IsType<MakeCredentialRequest>(authenticator.Requests.Single()).ClientDataJson);
    }

    [Fact]
    public async Task A_conditional_get_offers_the_passkeys_at_the_focused_webauthn_field_and_the_chosen_one_answers_it()
    {
        // #1427: the request waits without asking the authenticator; the field's focus lists the passkeys, the choice signs.
        await using var harness = CoreHarness.Start();
        var authenticator = new SoftwareAuthenticator { ListsCredentials = true };
        harness.Core.Authenticator = authenticator;
        var offered = new List<WebViewPasskeysOfferedEventArgs>();
        harness.Core.PasskeysOffered += (_, e) => offered.Add(e);
        harness.Deliver(Create(1));
        harness.Deliver(new WebAuthnRequested(Page, 2, WebAuthnOperation.IsConditionalMediationAvailable, "https://login.example.com", "login.example.com", []));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Count() == 2);
        var made = harness.Engine.Sent.OfType<WebAuthnAnswered>().First(a => a.RequestId == 1);
        Assert.True(harness.Engine.Sent.OfType<WebAuthnAnswered>().Single(a => a.RequestId == 2).Available);

        var hash = SHA256.HashData("{\"type\":\"webauthn.get\"}"u8);
        harness.Deliver(new WebAuthnRequested(Page, 3, WebAuthnOperation.Get, "https://login.example.com", "example.com", hash, Conditional: true));
        harness.Deliver(new WebAuthnFieldFocused(Page, 3, "example.com", new LoginField("7", LoginFieldKind.Username, "username webauthn",
            new BoxRect(10, 20, 200, 30))));
        harness.Pump(() => offered.Count == 1);
        Assert.Single(authenticator.Requests);
        Assert.Equal("example.com", offered[0].RpId);
        Assert.Equal(20, offered[0].FieldBounds.Y);
        var passkey = Assert.Single(offered[0].Passkeys);
        Assert.Equal(made.CredentialId, passkey.CredentialId);
        Assert.Equal("anna", passkey.UserName);
        Assert.Equal("Anna", passkey.DisplayName);

        Assert.True(await harness.Core.ChoosePasskeyAsync(passkey));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any(a => a.RequestId == 3));
        var signed = harness.Engine.Sent.OfType<WebAuthnAnswered>().Single(a => a.RequestId == 3);
        Assert.Null(signed.Error);
        Assert.Equal(made.CredentialId, signed.CredentialId);
        var get = Assert.IsType<GetAssertionRequest>(authenticator.Requests[1]);
        Assert.Equal(made.CredentialId, Assert.Single(get.AllowCredentials).Id);
        Assert.False(await harness.Core.ChoosePasskeyAsync(passkey));

        // A cancelled conditional request offers nothing and cannot be chosen any more.
        harness.Deliver(new WebAuthnRequested(Page, 4, WebAuthnOperation.Get, "https://login.example.com", "example.com", hash, Conditional: true));
        harness.Deliver(new WebAuthnCancelled(Page, 4));
        harness.Deliver(new WebAuthnFieldFocused(Page, 4, "example.com", default));
        harness.Pump(() => harness.Engine.Sent.Count > 0);
        Assert.False(await harness.Core.ChoosePasskeyAsync(new WebViewPasskey(4, made.CredentialId!, "anna", "Anna")));
        Assert.Single(offered);
        Assert.Equal(2, authenticator.Requests.Count);
    }

    [Fact]
    public async Task On_linux_conditional_mediation_is_not_available()
    {
        // #1427: libfido2 cannot list a key's passkeys without its PIN; without libfido2 there is no authenticator at all.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only on Linux.");
        await using var harness = CoreHarness.Start();

        harness.Deliver(new WebAuthnRequested(Page, 1, WebAuthnOperation.IsConditionalMediationAvailable, "https://login.example.com", "login.example.com", []));
        harness.Pump(() => harness.Engine.Sent.OfType<WebAuthnAnswered>().Any());

        Assert.Equal(new WebAuthnAnswered(Page, 1), harness.Engine.Sent.OfType<WebAuthnAnswered>().Single());
        Assert.False(harness.Core.Authenticator?.CanListDiscoverableCredentials ?? false);
    }

    private static WebAuthnRequested Create(long id) => new(Page, id, WebAuthnOperation.Create, "https://login.example.com", "example.com",
        SHA256.HashData("{}"u8), "Example", [1, 2, 3], "anna", "Anna", [-7], [], "required", CredProps: true);
}
