using System.Text;
using System.Text.Json;
using ManagedWebEngine.Drm;
using ManagedWebEngine.Drm.ClearKey;

namespace ManagedWebEngine.Drm.ClearKey.Tests;

/// <summary>The Clear Key JSON formats of EME section 9.1: initialization data, license request and license response.</summary>
public sealed class LicenseTests
{
    [Fact]
    public void The_license_response_of_the_specification_example_parses_to_its_key()
    {
        var keys = ClearKeyLicense.ParseResponse(Encoding.UTF8.GetBytes(
            """{"keys":[{"kty":"oct","k":"tQ0bJVWb6b0KPL6KtZIy_A","kid":"LwVHf8JLtPrv2GUXFW2v_A"}],"type":"temporary"}"""));
        var (keyId, key) = Assert.Single(keys);
        Assert.Equal("2f05477fc24bb4faefd86517156daffc", Convert.ToHexStringLower(keyId));
        Assert.Equal("b50d1b25559be9bd0a3cbe8ab59232fc", Convert.ToHexStringLower(key));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"kids":[]}""")]
    [InlineData("""{"keys":[]}""")]
    [InlineData("""{"keys":[{"kty":"RSA","k":"tQ0bJVWb6b0KPL6KtZIy_A","kid":"LwVHf8JLtPrv2GUXFW2v_A"}]}""")]
    [InlineData("""{"keys":[{"kty":"oct","k":"AAAA","kid":"LwVHf8JLtPrv2GUXFW2v_A"}]}""")]
    [InlineData("""{"keys":[{"kty":"oct","kid":"LwVHf8JLtPrv2GUXFW2v_A"}]}""")]
    public void A_response_that_is_no_set_of_128_bit_symmetric_keys_is_rejected(string response) =>
        Assert.Throws<ArgumentException>(() => ClearKeyLicense.ParseResponse(Encoding.UTF8.GetBytes(response)));

    [Fact]
    public void The_license_request_lists_the_key_ids_of_keyids_initialization_data_in_base64url()
    {
        var session = new ClearKeySystem().CreateSession(KeySessionType.Temporary);
        var message = session.GenerateRequest("keyids", Encoding.UTF8.GetBytes("""{"kids":["LwVHf8JLtPrv2GUXFW2v_A","AAECAwQFBgcICQoLDA0ODw"]}"""));
        Assert.Equal(KeyMessageType.LicenseRequest, message.Type);
        using var json = JsonDocument.Parse(message.Message);
        Assert.Equal(["LwVHf8JLtPrv2GUXFW2v_A", "AAECAwQFBgcICQoLDA0ODw"], json.RootElement.GetProperty("kids").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal("temporary", json.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void Cenc_initialization_data_gives_the_key_ids_of_common_pssh_boxes_and_skips_other_systems()
    {
        var kid = Convert.FromHexString("2f05477fc24bb4faefd86517156daffc");
        byte[] other = [0, 0, 0, 32, .. "pssh"u8, 0, 0, 0, 0, .. new byte[16], 0, 0, 0, 0];
        byte[] common = [0, 0, 0, 52, .. "pssh"u8, 1, 0, 0, 0, .. ClearKeyLicense.CommonSystemId, 0, 0, 0, 1, .. kid, 0, 0, 0, 0];
        var ids = ClearKeyLicense.KeyIds("cenc", [.. other, .. common]);
        Assert.Equal(kid, Assert.Single(ids));
    }

    [Theory]
    [InlineData("keyids", "{}")]
    [InlineData("keyids", """{"kids":[]}""")]
    [InlineData("cenc", "pssh")]
    public void Initialization_data_without_key_ids_is_rejected(string type, string data) =>
        Assert.Throws<ArgumentException>(() => ClearKeyLicense.KeyIds(type, Encoding.UTF8.GetBytes(data)));

    [Fact]
    public void Clear_key_has_only_temporary_sessions() =>
        Assert.Throws<NotSupportedException>(() => new ClearKeySystem().CreateSession(KeySessionType.PersistentLicense));
}
