using System.Text;

namespace ManagedWebEngine.Auth.Windows.Tests;

/// <summary>
/// The Windows authenticator (#1387) against a faked webauthn.dll: what it marshals into webauthn.h's structures, what it
/// reads back, that it frees the results, how it maps the results to the contract's error kinds, and that a cancelled
/// token cancels the open Windows dialog. Runs on any platform.
/// </summary>
public sealed class WindowsAuthenticatorTests
{
    private static readonly byte[] ClientDataJson = """{"type":"webauthn.create","challenge":"AQ","origin":"https://example.com","crossOrigin":false}"""u8.ToArray();

    [Fact]
    public async Task Make_credential_marshals_the_request_and_reads_back_the_attestation()
    {
        var api = new FakeWebAuthnApi { ApiVersion = 3, ResultVersion = 4, UsedTransport = 0x10, ResidentKey = true };
        var authenticator = new WindowsAuthenticator(api, () => 4711);

        var made = await authenticator.MakeCredentialAsync(Request(ResidentKeyRequirement.Preferred), CancellationToken.None);

        var seen = api.Last!;
        Assert.Equal(4711, seen.Window);
        Assert.Equal("example.com", seen.RpId);
        Assert.Equal("Example", seen.RpName);
        Assert.Equal([9, 8, 7], seen.UserId);
        Assert.Equal("anna", seen.UserName);
        Assert.Equal("Anna Example", seen.UserDisplayName);
        Assert.Equal([-7, -257], seen.Algorithms);
        Assert.Equal(Encoding.UTF8.GetString(ClientDataJson), seen.ClientData);
        Assert.Equal("SHA-256", seen.HashAlgorithm);
        Assert.Equal(4u, seen.OptionsVersion);
        Assert.Equal(60000u, seen.Timeout);
        Assert.Equal(2u, seen.Attachment);
        Assert.False(seen.RequireResidentKey);
        Assert.True(seen.PreferResidentKey);
        Assert.Equal(1u, seen.Verification);
        Assert.Equal(3u, seen.Conveyance);
        Assert.Equal(api.CancellationId, seen.CancellationId);
        var excluded = Assert.Single(seen.Credentials);
        Assert.Equal([4, 4], excluded.Id);
        Assert.Equal("public-key", excluded.Type);
        Assert.Equal(0x1u | 0x20u, excluded.Transports);

        Assert.Equal([1, 2, 3], made.CredentialId);
        Assert.Equal([0xA3, 1], made.AttestationObject);
        Assert.Equal(["internal"], made.Transports);
        Assert.Equal(AuthenticatorAttachment.Platform, made.Attachment);
        Assert.True(made.ResidentKey);
        Assert.Equal(["attestation"], api.Freed);
    }

    [Fact]
    public async Task Api_version_1_asks_with_options_version_3_and_a_preferred_resident_key_is_not_asked_for()
    {
        var api = new FakeWebAuthnApi { ApiVersion = 1, ResultVersion = 3, UsedTransport = 0x1 };
        var authenticator = new WindowsAuthenticator(api, () => 0);

        var made = await authenticator.MakeCredentialAsync(Request(ResidentKeyRequirement.Preferred), CancellationToken.None);

        Assert.Equal(3u, api.Last!.OptionsVersion);
        Assert.False(api.Last.PreferResidentKey);
        Assert.False(api.Last.RequireResidentKey);
        Assert.Equal(77, api.Last.Window);
        Assert.Equal(["usb"], made.Transports);
        Assert.Equal(AuthenticatorAttachment.CrossPlatform, made.Attachment);
        Assert.Null(made.ResidentKey);

        await authenticator.MakeCredentialAsync(Request(ResidentKeyRequirement.Required), CancellationToken.None);
        Assert.True(api.Last.RequireResidentKey);
    }

    [Fact]
    public async Task Get_assertion_marshals_the_allow_list_and_reads_back_the_signature_and_user_handle()
    {
        var api = new FakeWebAuthnApi { ResultVersion = 4, UsedTransport = 0x10, UserId = [1, 2, 3, 4] };
        var authenticator = new WindowsAuthenticator(api, () => 4711);

        var assertion = await authenticator.GetAssertionAsync(new GetAssertionRequest("example.com", [], [new CredentialDescriptor([1, 2, 3], ["internal"])],
            UserVerificationRequirement.Discouraged, TimeSpan.FromSeconds(30), ClientDataJson), CancellationToken.None);

        var seen = api.Last!;
        Assert.Equal(4711, seen.Window);
        Assert.Equal("example.com", seen.RpId);
        Assert.Equal(4u, seen.OptionsVersion);
        Assert.Equal(30000u, seen.Timeout);
        Assert.Equal(0u, seen.Attachment);
        Assert.Equal(3u, seen.Verification);
        Assert.Equal(api.CancellationId, seen.CancellationId);
        Assert.Equal(Encoding.UTF8.GetString(ClientDataJson), seen.ClientData);
        var allowed = Assert.Single(seen.Credentials);
        Assert.Equal([1, 2, 3], allowed.Id);
        Assert.Equal("public-key", allowed.Type);
        Assert.Equal(0x10u, allowed.Transports);

        Assert.Equal([1, 2, 3], assertion.CredentialId);
        Assert.Equal([5, 5], assertion.AuthenticatorData);
        Assert.Equal([6, 6, 6], assertion.Signature);
        Assert.Equal([1, 2, 3, 4], assertion.UserHandle);
        Assert.Equal(AuthenticatorAttachment.Platform, assertion.Attachment);
        Assert.Equal(["assertion"], api.Freed);
    }

    [Fact]
    public async Task A_discoverable_sign_in_passes_an_empty_allow_list_and_an_older_assertion_has_no_attachment()
    {
        var api = new FakeWebAuthnApi { ResultVersion = 1, UsedTransport = 0x10 };
        var authenticator = new WindowsAuthenticator(api, () => 1);

        var assertion = await authenticator.GetAssertionAsync(new GetAssertionRequest("example.com", [], [], UserVerificationRequirement.Preferred,
            TimeSpan.Zero, ClientDataJson), CancellationToken.None);

        Assert.Empty(api.Last!.Credentials);
        Assert.Equal(2u, api.Last.Verification);
        Assert.Equal(0u, api.Last.Timeout);
        Assert.Null(assertion.UserHandle);
        Assert.Null(assertion.Attachment);
    }

    [Theory]
    [InlineData(WindowsAuthenticator.NteExists, AuthenticatorErrorKind.InvalidState)]
    [InlineData(WindowsAuthenticator.NteNotSupported, AuthenticatorErrorKind.NotSupported)]
    [InlineData(WindowsAuthenticator.NteUserCancelled, AuthenticatorErrorKind.NotAllowed)]
    [InlineData(WindowsAuthenticator.ErrorCancelled, AuthenticatorErrorKind.NotAllowed)]
    [InlineData(WindowsAuthenticator.ErrorTimeout, AuthenticatorErrorKind.NotAllowed)]
    [InlineData(WindowsAuthenticator.NteNotFound, AuthenticatorErrorKind.NotAllowed)]
    [InlineData(WindowsAuthenticator.NteDeviceNotFound, AuthenticatorErrorKind.NotAllowed)]
    [InlineData(WindowsAuthenticator.NteInvalidParameter, AuthenticatorErrorKind.NotAllowed)]
    public async Task A_failed_call_maps_its_result_to_the_contracts_error_kind_and_frees_nothing(int result, AuthenticatorErrorKind kind)
    {
        var api = new FakeWebAuthnApi { Result = result };
        var authenticator = new WindowsAuthenticator(api, () => 1);

        var made = await Assert.ThrowsAsync<AuthenticatorException>(() => authenticator.MakeCredentialAsync(Request(ResidentKeyRequirement.Discouraged), CancellationToken.None));
        var got = await Assert.ThrowsAsync<AuthenticatorException>(() => authenticator.GetAssertionAsync(
            new GetAssertionRequest("example.com", [], [], UserVerificationRequirement.Preferred, TimeSpan.Zero, ClientDataJson), CancellationToken.None));

        Assert.Equal(kind, made.Kind);
        Assert.Equal(kind, got.Kind);
        Assert.Contains($"0x{result:X8}", made.Message, StringComparison.Ordinal);
        Assert.Empty(api.Freed);
    }

    [Fact]
    public async Task The_person_cancelling_the_windows_dialog_is_not_allowed_with_the_error_name()
    {
        var api = new FakeWebAuthnApi { Result = WindowsAuthenticator.NteUserCancelled };

        var failure = await Assert.ThrowsAsync<AuthenticatorException>(() =>
            new WindowsAuthenticator(api, () => 1).MakeCredentialAsync(Request(ResidentKeyRequirement.Discouraged), CancellationToken.None));

        Assert.Equal("NotAllowedError", failure.DomExceptionName);
        Assert.Equal("Windows WebAuthn failed: NotAllowedError (0x80090036).", failure.Message);
    }

    [Fact]
    public async Task A_cancelled_token_cancels_the_open_windows_dialog_and_ends_with_operation_cancelled()
    {
        var api = new FakeWebAuthnApi { WaitForCancel = true };
        var authenticator = new WindowsAuthenticator(api, () => 1);
        using var abort = new CancellationTokenSource();

        var operation = authenticator.GetAssertionAsync(new GetAssertionRequest("example.com", [], [], UserVerificationRequirement.Preferred,
            TimeSpan.Zero, ClientDataJson), abort.Token);
        Assert.True(api.Entered.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        await abort.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
        Assert.Equal([api.CancellationId], api.Cancelled);
    }

    [Fact]
    public async Task A_token_cancelled_before_webauthn_dll_starts_ends_the_operation_without_opening_the_dialog()
    {
        using var abort = new CancellationTokenSource();
        var api = new FakeWebAuthnApi { OnCancellationId = abort.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new WindowsAuthenticator(api, () => 1)
            .MakeCredentialAsync(Request(ResidentKeyRequirement.Discouraged), abort.Token));

        Assert.Null(api.Last);
        Assert.False(api.Entered.IsSet);
    }

    [Fact]
    public async Task Availability_follows_webauthn_dll_and_windows_hello()
    {
        var hello = new WindowsAuthenticator(new FakeWebAuthnApi { PlatformAvailable = true }, null);
        var noHello = new WindowsAuthenticator(new FakeWebAuthnApi { PlatformAvailable = false }, null);
        var missing = new WindowsAuthenticator(new FakeWebAuthnApi { Missing = true }, null);

        Assert.True(hello.IsAvailable);
        Assert.True(await hello.IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken.None));
        Assert.False(await noHello.IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken.None));
        Assert.False(missing.IsAvailable);
        Assert.Equal(0u, missing.ApiVersion);
        Assert.False(await missing.IsUserVerifyingPlatformAuthenticatorAvailableAsync(CancellationToken.None));
        var failure = await Assert.ThrowsAsync<AuthenticatorException>(() => missing.MakeCredentialAsync(Request(ResidentKeyRequirement.Discouraged), CancellationToken.None));
        Assert.Equal(AuthenticatorErrorKind.NotAllowed, failure.Kind);
    }

    [Fact]
    public async Task A_request_without_its_client_data_json_is_not_allowed_and_webauthn_dll_is_not_called()
    {
        var api = new FakeWebAuthnApi();

        var failure = await Assert.ThrowsAsync<AuthenticatorException>(() => new WindowsAuthenticator(api, () => 1)
            .MakeCredentialAsync(Request(ResidentKeyRequirement.Discouraged) with { ClientDataJson = null }, CancellationToken.None));

        Assert.Equal(AuthenticatorErrorKind.NotAllowed, failure.Kind);
        Assert.Null(api.Last);
    }

    [Fact]
    public async Task The_platform_passkeys_of_an_rp_are_listed_from_api_version_4_and_the_list_is_freed()
    {
        var api = new FakeWebAuthnApi { ApiVersion = 4 };
        api.PlatformCredentials.Add(([1, 2], [9, 8, 7], "anna", "Anna Example"));
        api.PlatformCredentials.Add(([3], [6], "ben", "Ben"));
        IAuthenticator authenticator = new WindowsAuthenticator(api, null);
        IAuthenticator older = new WindowsAuthenticator(new FakeWebAuthnApi { ApiVersion = 3 }, null);

        var listed = await authenticator.GetDiscoverableCredentialsAsync("example.com", CancellationToken.None);

        Assert.True(authenticator.CanListDiscoverableCredentials);
        Assert.Equal("example.com", api.ListedRpId);
        Assert.Equal(2, listed.Count);
        Assert.Equal([1, 2], listed[0].CredentialId);
        Assert.Equal(new byte[] { 9, 8, 7 }, listed[0].User.Id);
        Assert.Equal("anna", listed[0].User.Name);
        Assert.Equal("Anna Example", listed[0].User.DisplayName);
        Assert.Equal("ben", listed[1].User.Name);
        Assert.Equal(["credential list"], api.Freed);
        Assert.False(older.CanListDiscoverableCredentials);
        Assert.Empty(await older.GetDiscoverableCredentialsAsync("example.com", CancellationToken.None));

        api.PlatformCredentials.Clear();
        Assert.Empty(await authenticator.GetDiscoverableCredentialsAsync("example.com", CancellationToken.None));

        // Any other failure is an error, not an empty list.
        api.ListResult = unchecked((int)0x80090027);
        var failure = await Assert.ThrowsAsync<AuthenticatorException>(() => authenticator.GetDiscoverableCredentialsAsync("example.com", CancellationToken.None));
        Assert.Equal(AuthenticatorErrorKind.NotAllowed, failure.Kind);
    }

    private static MakeCredentialRequest Request(ResidentKeyRequirement residentKey) => new(
        new RelyingParty("example.com", "Example"), new UserEntity([9, 8, 7], "anna", "Anna Example"), new byte[32], [-7, -257],
        [new CredentialDescriptor([4, 4], ["usb", "hybrid"])],
        new AuthenticatorSelection(residentKey, UserVerificationRequirement.Required, AuthenticatorAttachment.CrossPlatform),
        AttestationPreference.Direct, TimeSpan.FromMinutes(1), ClientDataJson: ClientDataJson);
}
