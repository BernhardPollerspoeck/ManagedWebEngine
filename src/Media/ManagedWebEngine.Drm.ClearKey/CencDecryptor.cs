using System.Security.Cryptography;

namespace ManagedWebEngine.Drm.ClearKey;

/// <summary>
/// Decryption of Common Encryption samples (ISO/IEC 23001-7): scheme <c>cenc</c> (AES-128 in CTR mode, the protected
/// parts of all subsamples one key stream) and <c>cbcs</c> (AES-128 in CBC mode with a pattern of encrypted and skipped
/// blocks, the IV again at every subsample, a partial last block in clear).
/// </summary>
internal static class CencDecryptor
{
    private const int Block = 16;

    public static void Decrypt(ReadOnlySpan<byte> key, EncryptedSample sample, Span<byte> data)
    {
        using var aes = Aes.Create();
        aes.Key = key.ToArray();
        var subsamples = sample.Subsamples.Count == 0 ? [new Subsample(0, data.Length)] : sample.Subsamples;
        if (sample.Scheme == EncryptionScheme.Cenc)
        {
            DecryptCtr(aes, sample.Iv, subsamples, data);
        }
        else
        {
            DecryptCbcs(aes, sample.Iv, sample.CryptByteBlock, sample.SkipByteBlock, subsamples, data);
        }
    }

    private static void DecryptCtr(Aes aes, byte[] iv, IReadOnlyList<Subsample> subsamples, Span<byte> data)
    {
        // An 8-byte IV is the upper half of the counter block; the counter block counts on as one 128-bit number.
        Span<byte> counter = stackalloc byte[Block];
        counter.Clear();
        iv.AsSpan(0, Math.Min(iv.Length, Block)).CopyTo(counter);
        Span<byte> stream = stackalloc byte[Block];
        var used = Block;
        var position = 0;
        foreach (var subsample in subsamples)
        {
            position += subsample.ClearBytes;
            var end = Math.Min(data.Length, position + subsample.ProtectedBytes);
            for (; position < end; position++)
            {
                if (used == Block)
                {
                    aes.EncryptEcb(counter, stream, PaddingMode.None);
                    Increment(counter);
                    used = 0;
                }

                data[position] ^= stream[used++];
            }
        }
    }

    private static void DecryptCbcs(Aes aes, byte[] iv, int crypt, int skip, IReadOnlyList<Subsample> subsamples, Span<byte> data)
    {
        var position = 0;
        foreach (var subsample in subsamples)
        {
            position += subsample.ClearBytes;
            var end = Math.Min(data.Length, position + subsample.ProtectedBytes);
            var chain = iv.AsSpan(0, Block).ToArray();
            var next = new byte[Block];
            var offset = position;
            while (end - offset >= Block)
            {
                // The pattern: crypt blocks encrypted, then skip blocks in clear; 0:0 means every whole block is encrypted.
                var encrypted = crypt == 0 && skip == 0 ? (end - offset) / Block : Math.Min(crypt, (end - offset) / Block);
                for (var i = 0; i < encrypted; i++, offset += Block)
                {
                    var block = data.Slice(offset, Block);
                    block.CopyTo(next);
                    aes.DecryptCbc(block, chain, block, PaddingMode.None);
                    (chain, next) = (next, chain);
                }

                offset += skip * Block;
            }

            position = end;
        }
    }

    private static void Increment(Span<byte> counter)
    {
        for (var i = counter.Length - 1; i >= 0 && ++counter[i] == 0; i--)
        {
        }
    }
}
