using ManagedWebEngine.Auth;
using ManagedWebEngine.Auth.Virtual;

namespace ManagedWebEngine.Contracts.Tests.Security;

/// <summary>
/// The virtual authenticator of the CDP WebAuthn domain (#1428) against <see cref="AuthenticatorContract"/>: a CTAP2
/// authenticator with resident keys and a verified user; without presence simulation its operations wait until cancelled.
/// </summary>
public sealed class VirtualAuthenticatorContractTests : AuthenticatorContract
{
    protected override IAuthenticator Create() =>
        new VirtualAuthenticator(new VirtualAuthenticatorOptions { HasResidentKey = true, HasUserVerification = true, IsUserVerified = true });

    protected override void HoldOperations(IAuthenticator authenticator) =>
        ((VirtualAuthenticator)authenticator).AutomaticPresenceSimulation = false;
}
