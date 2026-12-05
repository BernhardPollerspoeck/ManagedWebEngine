using System.Text;
using ManagedWebEngine.Drm;
using ManagedWebEngine.Drm.ClearKey;

namespace ManagedWebEngine.Contracts.Tests.Drm;

/// <summary>The key system contract against Clear Key (#1206): keyids initialization data and the JSON license it asks for.</summary>
public sealed class ClearKeySystemContractTests : KeySystemContract
{
    protected override IKeySystem CreateKeySystem() => new ClearKeySystem();

    protected override (string Type, byte[] Data) InitData() =>
        ("keyids", Encoding.UTF8.GetBytes($$"""{"kids":["{{ClearKeyLicense.Base64Url(KeyId)}}"]}"""));

    protected override byte[] KeyId { get; } = Convert.FromHexString("ad13f9ea2be698b875f504a8e3ccea64");

    protected override byte[] ContentKey { get; } = Convert.FromHexString("be7df8a3667a6a8fd564d0ed81339a95");

    protected override KeySessionType? UnsupportedSessionType => KeySessionType.PersistentLicense;

    // Clear Key's license server is the page: it answers the request's key ids with a JSON Web Key set.
    protected override byte[] License(KeyMessage request)
    {
        using var json = System.Text.Json.JsonDocument.Parse(request.Message);
        var kid = Assert.Single(json.RootElement.GetProperty("kids").EnumerateArray()).GetString();
        Assert.Equal(ClearKeyLicense.Base64Url(KeyId), kid);
        return Encoding.UTF8.GetBytes($$"""{"keys":[{"kty":"oct","kid":"{{kid}}","k":"{{ClearKeyLicense.Base64Url(ContentKey)}}"}],"type":"temporary"}""");
    }
}
