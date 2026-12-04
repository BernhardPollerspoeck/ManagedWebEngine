using System.Buffers.Binary;
using System.Text;
using ManagedWebEngine.Contracts.Tests.Media;
using ManagedWebEngine.Drm;
using ManagedWebEngine.Drm.ClearKey;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The CENC decryption of the SourceBuffer path (#1206) on a fragmented MP4 built here and encrypted with the test-time
/// encryptor: the clear sample entry, the pssh as initialization data, the samples, split appends and a missing key.
/// </summary>
public sealed class Mp4DecryptionTests
{
    private static readonly byte[] KeyId = Convert.FromHexString("2f05477fc24bb4faefd86517156daffc");
    private static readonly byte[] Key = Convert.FromHexString("b50d1b25559be9bd0a3cbe8ab59232fc");
    private static readonly byte[][] Samples = [Fill(40, 1), Fill(7, 2), Fill(100, 3)];

    [Fact]
    public void An_encrypted_fragment_decrypts_to_its_clear_samples_and_the_init_segment_to_the_clear_sample_entry()
    {
        var (init, segment) = Clear();
        var (encryptedInit, encrypted) = CencEncryptor.Encrypt(init, [segment], KeyId, Key);
        Assert.False(encrypted[0].AsSpan().IndexOf(Samples[2]) >= 0, "The sample is not encrypted.");
        var session = Session();
        var decryption = new Mp4Decryption();

        var first = decryption.Process(encryptedInit, session.TryDecrypt);
        var second = decryption.Process(encrypted[0], session.TryDecrypt);

        Assert.Equal(KeyId, Assert.Single(ClearKeyLicense.KeyIds("cenc", first.InitData)));
        Assert.True(first.Output.AsSpan().IndexOf("avc1"u8) >= 0);
        Assert.False(first.Output.AsSpan().IndexOf("encv"u8) >= 0);
        Assert.False(first.Output.AsSpan().IndexOf("sinf"u8) >= 0);
        Assert.False(second.WaitingForKey);
        Assert.Equal(encrypted[0].Length, second.Output.Length);
        Assert.Equal(Samples.SelectMany(s => s), Mdat(second.Output));
        Assert.False(second.Output.AsSpan().IndexOf("senc"u8) >= 0);
    }

    [Fact]
    public void Appends_split_anywhere_give_the_same_bytes_and_bytes_that_are_no_mp4_pass_unchanged()
    {
        var (init, segment) = Clear();
        var (encryptedInit, encrypted) = CencEncryptor.Encrypt(init, [segment], KeyId, Key);
        byte[] stream = [.. encryptedInit, .. encrypted[0]];
        var session = Session();
        var whole = new Mp4Decryption().Process(stream, session.TryDecrypt).Output;

        var split = new Mp4Decryption();
        var output = new List<byte>();
        for (var i = 0; i < stream.Length; i += 13)
        {
            output.AddRange(split.Process(stream.AsSpan(i, Math.Min(13, stream.Length - i)), session.TryDecrypt).Output);
        }

        Assert.Equal(whole, output);
        var text = "MWEINIT 64 36\nMWESEG 0 1\n"u8.ToArray();
        Assert.Equal(text, new Mp4Decryption().Process(text, session.TryDecrypt).Output);
    }

    [Fact]
    public void A_fragment_without_its_key_is_held_until_the_key_arrives()
    {
        var (init, segment) = Clear();
        var (encryptedInit, encrypted) = CencEncryptor.Encrypt(init, [segment], KeyId, Key);
        var session = new ClearKeySystem().CreateSession(KeySessionType.Temporary);
        var decryption = new Mp4Decryption();
        decryption.Process(encryptedInit, session.TryDecrypt);

        var waiting = decryption.Process(encrypted[0], session.TryDecrypt);
        Assert.True(waiting.WaitingForKey);
        Assert.Empty(waiting.Output);

        session.Update(License());
        var resumed = decryption.Process([], session.TryDecrypt);
        Assert.False(resumed.WaitingForKey);
        Assert.Equal(Samples.SelectMany(s => s), Mdat(resumed.Output));
    }

    private static IKeySession Session()
    {
        var session = new ClearKeySystem().CreateSession(KeySessionType.Temporary);
        session.Update(License());
        return session;
    }

    internal static byte[] License() => Encoding.UTF8.GetBytes(
        $$"""{"keys":[{"kty":"oct","k":"{{ClearKeyLicense.Base64Url(Key)}}","kid":"{{ClearKeyLicense.Base64Url(KeyId)}}"}],"type":"temporary"}""");

    private static byte[] Fill(int length, byte seed) => [.. Enumerable.Range(0, length).Select(i => (byte)(seed * 31 + i * 7))];

    private static byte[] Mdat(byte[] fragment)
    {
        var at = fragment.AsSpan().IndexOf("mdat"u8) - 4;
        return fragment[(at + 8)..(at + (int)BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(at)))];
    }

    /// <summary>A clear fragmented MP4 of one video track (avc1) and one fragment of three samples.</summary>
    internal static (byte[] Init, byte[] Segment) Clear()
    {
        var tkhd = new byte[84];
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), 1);
        var entry = Box("avc1", new byte[78], Box("avcC", [1, 0x64, 0, 0x1F]));
        var stsd = Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1], entry);
        var trex = new byte[24];
        BinaryPrimitives.WriteUInt32BigEndian(trex.AsSpan(4), 1);
        var init = (byte[])[.. Box("ftyp", "isom"u8.ToArray(), [0, 0, 2, 0]),
            .. Box("moov", Box("trak", Box("tkhd", tkhd), Box("mdia", Box("minf", Box("stbl", stsd)))), Box("mvex", Box("trex", trex)))];

        byte[] Moof(int dataOffset)
        {
            var trun = new byte[8 + 4 * Samples.Length];
            BinaryPrimitives.WriteUInt32BigEndian(trun, 0x201);
            BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(4), (uint)Samples.Length);
            var run = new byte[4 + 4 * Samples.Length];
            BinaryPrimitives.WriteInt32BigEndian(run, dataOffset);
            for (var i = 0; i < Samples.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(run.AsSpan(4 + 4 * i), (uint)Samples[i].Length);
            }

            byte[] tfhd = [0, 2, 0, 0, 0, 0, 0, 1];
            return Box("moof", Box("mfhd", [0, 0, 0, 0, 0, 0, 0, 1]), Box("traf", Box("tfhd", tfhd), Box("trun", trun[..8], run)));
        }

        var moof = Moof(Moof(0).Length + 8);
        return (init, [.. moof, .. Box("mdat", [.. Samples.SelectMany(s => s)])]);
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        byte[] box = [0, 0, 0, 0, .. Encoding.ASCII.GetBytes(type), .. parts.SelectMany(p => p)];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        return box;
    }
}
