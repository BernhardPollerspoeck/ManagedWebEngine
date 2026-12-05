using System.Security.Cryptography;
using ManagedWebEngine.Drm;
using ManagedWebEngine.Drm.ClearKey;

namespace ManagedWebEngine.Drm.ClearKey.Tests;

/// <summary>The CENC decryption against the AES test vectors of NIST SP 800-38A (F.5.1 CTR, F.2.1 CBC).</summary>
public sealed class DecryptionTests
{
    private static readonly byte[] Key = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");

    private static readonly byte[] Plain = Convert.FromHexString(
        "6bc1bee22e409f96e93d7e117393172a" + "ae2d8a571e03ac9c9eb76fac45af8e51" + "30c81c46a35ce411e5fbc1191a0a52ef" + "f69f2445df4f9b17ad2b417be66c3710");

    private static readonly byte[] CtrCipher = Convert.FromHexString(
        "874d6191b620e3261bef6864990db6ce" + "9806f66b7970fdff8617187bb9fffdff" + "5ae4df3edbd5d35e5b4f09020db03eab" + "1e031dda2fbe03d1792170a0f3009cee");

    private static readonly byte[] CbcCipher = Convert.FromHexString(
        "7649abac8119b246cee98e9b12e9197d" + "5086cb9b507219ee95db113a917678b2" + "73bed6b8e3c1743b7116e69e22229516" + "3ff1caa1681fac09120eca307586e1a7");

    private static readonly byte[] KeyId = Convert.FromHexString("00112233445566778899aabbccddeeff");

    [Fact]
    public void Cenc_decrypts_the_ctr_test_vector_with_the_counter_carrying_over_bytes()
    {
        // The initial counter f0..feff becomes f0..ff00 at the second block: a 128-bit increment.
        var data = CtrCipher.ToArray();
        CencDecryptor.Decrypt(Key, Sample(EncryptionScheme.Cenc, "f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff", []), data);
        Assert.Equal(Plain, data);
    }

    [Fact]
    public void Cenc_runs_one_key_stream_over_the_protected_parts_of_all_subsamples()
    {
        var clear1 = new byte[] { 1, 2, 3 };
        var clear2 = new byte[] { 4, 5, 6, 7, 8 };
        byte[] data = [.. clear1, .. CtrCipher[..20], .. clear2, .. CtrCipher[20..]];
        CencDecryptor.Decrypt(Key, Sample(EncryptionScheme.Cenc, "f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff", [new(3, 20), new(5, 44)]), data);
        Assert.Equal([.. clear1, .. Plain[..20], .. clear2, .. Plain[20..]], data);
    }

    [Fact]
    public void Cenc_with_an_8_byte_iv_starts_the_block_counter_at_zero()
    {
        var iv = Convert.FromHexString("0102030405060708");
        using var aes = Aes.Create();
        aes.Key = Key;
        var counter = new byte[16];
        iv.CopyTo(counter, 0);
        var stream = aes.EncryptEcb(counter, PaddingMode.None);
        var data = Plain[..10].ToArray();
        for (var i = 0; i < data.Length; i++)
        {
            data[i] ^= stream[i];
        }

        CencDecryptor.Decrypt(Key, new EncryptedSample(EncryptionScheme.Cenc, KeyId, iv, []), data);
        Assert.Equal(Plain[..10], data);
    }

    [Fact]
    public void Cbcs_without_a_pattern_decrypts_every_whole_block_of_the_cbc_test_vector_and_leaves_the_tail_clear()
    {
        byte[] tail = [9, 8, 7, 6, 5];
        byte[] data = [.. CbcCipher, .. tail];
        CencDecryptor.Decrypt(Key, Sample(EncryptionScheme.Cbcs, "000102030405060708090a0b0c0d0e0f", []), data);
        Assert.Equal([.. Plain, .. tail], data);
    }

    [Fact]
    public void Cbcs_with_a_1_to_1_pattern_chains_only_the_encrypted_blocks_and_restarts_the_iv_per_subsample()
    {
        var iv = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
        using var aes = Aes.Create();
        aes.Key = Key;
        // Blocks 0 and 2 encrypted (one CBC chain), 1 and 3 skipped; the second subsample the same with the IV again.
        var encrypted = aes.EncryptCbc((byte[])[.. Plain[..16], .. Plain[32..48]], iv, PaddingMode.None);
        byte[] protectedPart = [.. encrypted[..16], .. Plain[16..32], .. encrypted[16..], .. Plain[48..64]];
        byte[] data = [0xAA, .. protectedPart, 0xBB, 0xCC, .. protectedPart];
        CencDecryptor.Decrypt(Key, new EncryptedSample(EncryptionScheme.Cbcs, KeyId, iv, [new(1, 64), new(2, 64)], 1, 1), data);
        Assert.Equal([0xAA, .. Plain, 0xBB, 0xCC, .. Plain], data);
    }

    [Fact]
    public void A_session_decrypts_only_with_a_key_its_license_brought()
    {
        var session = new ClearKeySystem().CreateSession(KeySessionType.Temporary);
        var data = CtrCipher.ToArray();
        var sample = Sample(EncryptionScheme.Cenc, "f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff", []);
        Assert.False(session.TryDecrypt(sample, data));

        session.Update(System.Text.Encoding.UTF8.GetBytes(
            $$"""{"keys":[{"kty":"oct","k":"{{ClearKeyLicense.Base64Url(Key)}}","kid":"{{ClearKeyLicense.Base64Url(KeyId)}}"}],"type":"temporary"}"""));
        Assert.True(session.TryDecrypt(sample, data));
        Assert.Equal(Plain, data);
        Assert.Equal(KeyStatusKind.Usable, Assert.Single(session.KeyStatuses).Status);

        session.Close();
        Assert.False(session.TryDecrypt(sample, data));
        Assert.Empty(session.KeyStatuses);
    }

    private static EncryptedSample Sample(EncryptionScheme scheme, string iv, Subsample[] subsamples) =>
        new(scheme, KeyId, Convert.FromHexString(iv), subsamples);
}
