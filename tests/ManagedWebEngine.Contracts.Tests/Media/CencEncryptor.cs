using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace ManagedWebEngine.Contracts.Tests.Media;

/// <summary>
/// Encrypts a clear fragmented MP4 at test time (#1206), with own code and no fixture: Common Encryption scheme <c>cenc</c>
/// (AES-128 CTR, 8-byte IVs, one subsample per sample with its first bytes in clear). The video sample entries of the
/// initialization segment become <c>encv</c> with a <c>sinf</c> (frma, schm, schi/tenc), the moov gets a <c>pssh</c> of the
/// common system id, and every traf a <c>senc</c>; the trun data offsets (and absolute base data offsets) follow the growth.
/// </summary>
internal static class CencEncryptor
{
    private static readonly byte[] CommonSystemId = Convert.FromHexString("1077efecc0b24d02ace33c1e52e2fb4b");

    public static (byte[] Init, byte[][] Segments) Encrypt(byte[] init, byte[][] segments, byte[] keyId, byte[] key, int clearBytes = 8)
    {
        var encryptedInit = Rebuild(init, keyId, init.Length);
        var shift = (long)encryptedInit.Length - init.Length;
        var position = (long)init.Length;
        var sampleNumber = 0UL;
        using var aes = Aes.Create();
        aes.Key = key;
        var result = new byte[segments.Length][];
        for (var s = 0; s < segments.Length; s++)
        {
            using var output = new MemoryStream();
            var segment = segments[s];
            var offset = 0;
            while (offset + 8 <= segment.Length)
            {
                var size = (int)BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(offset));
                var type = Encoding.ASCII.GetString(segment, offset + 4, 4);
                if (type == "moof" && offset + size + 8 <= segment.Length && Encoding.ASCII.GetString(segment, offset + size + 4, 4) == "mdat")
                {
                    var mdatSize = (int)BinaryPrimitives.ReadUInt32BigEndian(segment.AsSpan(offset + size));
                    var fragment = segment.AsSpan(offset, size + mdatSize).ToArray();
                    var moof = EncryptFragment(fragment, size, position + offset, ref shift, ref sampleNumber, aes, clearBytes);
                    output.Write(moof);
                    output.Write(fragment, size, mdatSize);
                    offset += size + mdatSize;
                    continue;
                }

                output.Write(segment, offset, size);
                offset += size;
            }

            position += segment.Length;
            result[s] = output.ToArray();
        }

        return (encryptedInit, result);
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        var length = 8 + parts.Sum(p => p.Length);
        var box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        var at = 8;
        foreach (var part in parts)
        {
            part.CopyTo(box, at);
            at += part.Length;
        }

        return box;
    }

    private static List<(string Type, int Offset, int Size)> Children(byte[] data, int start, int end)
    {
        var children = new List<(string, int, int)>();
        for (var offset = start; offset + 8 <= end;)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            if (size < 8 || offset + size > end)
            {
                break;
            }

            children.Add((Encoding.ASCII.GetString(data, offset + 4, 4), offset, size));
            offset += size;
        }

        return children;
    }

    // The initialization segment with encv sample entries and a pssh in the moov.
    private static byte[] Rebuild(byte[] init, byte[] keyId, int length)
    {
        using var output = new MemoryStream();
        foreach (var (type, offset, size) in Children(init, 0, length))
        {
            output.Write(type == "moov" ? Container(init, offset, size, keyId, top: true) : init.AsSpan(offset, size));
        }

        return output.ToArray();
    }

    private static byte[] Container(byte[] data, int offset, int size, byte[] keyId, bool top = false)
    {
        var type = Encoding.ASCII.GetString(data, offset + 4, 4);
        if (type == "stsd")
        {
            var parts = new List<byte[]> { data.AsSpan(offset + 8, 8).ToArray() };
            foreach (var entry in Children(data, offset + 16, offset + size))
            {
                parts.Add(entry.Type is "avc1" or "jpeg" or "mp4v" or "hvc1" or "vp09" or "mjpa" ? EncryptedEntry(data, entry.Offset, entry.Size, keyId)
                    : data.AsSpan(entry.Offset, entry.Size).ToArray());
            }

            return Box("stsd", [.. parts]);
        }

        var children = new List<byte[]>();
        foreach (var child in Children(data, offset + 8, offset + size))
        {
            children.Add(child.Type is "trak" or "mdia" or "minf" or "stbl" or "stsd"
                ? Container(data, child.Offset, child.Size, keyId)
                : data.AsSpan(child.Offset, child.Size).ToArray());
        }

        if (top)
        {
            byte[] count = [0, 0, 0, 1];
            children.Add(Box("pssh", [1, 0, 0, 0], CommonSystemId, count, keyId, [0, 0, 0, 0]));
        }

        return Box(type, [.. children]);
    }

    private static byte[] EncryptedEntry(byte[] data, int offset, int size, byte[] keyId)
    {
        var format = data.AsSpan(offset + 4, 4).ToArray();
        byte[] tenc = [0, 0, 0, 0, 0, 0, 1, 8, .. keyId];
        var sinf = Box("sinf", Box("frma", format), Box("schm", [0, 0, 0, 0], "cenc"u8.ToArray(), [0, 1, 0, 0]), Box("schi", Box("tenc", tenc)));
        var entry = Box("encv", data.AsSpan(offset + 8, size - 8).ToArray(), sinf);
        return entry;
    }

    // Encrypts the samples of the fragment in place and returns its moof with a senc per traf.
    private static byte[] EncryptFragment(byte[] fragment, int moofSize, long fragmentPosition, ref long shift, ref ulong sampleNumber, Aes aes, int clearBytes)
    {
        var trafs = Children(fragment, 8, moofSize);
        var sencs = new Dictionary<int, byte[]>();
        foreach (var traf in trafs.Where(t => t.Type == "traf"))
        {
            var children = Children(fragment, traf.Offset + 8, traf.Offset + traf.Size);
            var tfhd = children.Single(c => c.Type == "tfhd");
            var flags = BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(tfhd.Offset + 8)) & 0xFFFFFF;
            var field = tfhd.Offset + 16;
            long baseOffset = 0;
            if ((flags & 1) != 0)
            {
                baseOffset = (long)BinaryPrimitives.ReadUInt64BigEndian(fragment.AsSpan(field)) - fragmentPosition;
                field += 8;
            }

            field += ((flags & 2) != 0 ? 4 : 0) + ((flags & 8) != 0 ? 4 : 0);
            var defaultSize = (flags & 0x10) != 0 ? BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(field)) : 0;
            using var senc = new MemoryStream();
            var count = 0;
            foreach (var trun in children.Where(c => c.Type == "trun"))
            {
                var trunFlags = BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(trun.Offset + 8)) & 0xFFFFFF;
                Assert.True((trunFlags & 1) != 0, "The trun has no data offset.");
                var samples = BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(trun.Offset + 12));
                var p = trun.Offset + 16;
                var position = baseOffset + BinaryPrimitives.ReadInt32BigEndian(fragment.AsSpan(p));
                p += 4 + ((trunFlags & 4) != 0 ? 4 : 0);
                for (var i = 0; i < samples; i++)
                {
                    p += (trunFlags & 0x100) != 0 ? 4 : 0;
                    var sampleSize = (int)defaultSize;
                    if ((trunFlags & 0x200) != 0)
                    {
                        sampleSize = (int)BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(p));
                        p += 4;
                    }

                    p += ((trunFlags & 0x400) != 0 ? 4 : 0) + ((trunFlags & 0x800) != 0 ? 4 : 0);
                    var iv = new byte[8];
                    BinaryPrimitives.WriteUInt64BigEndian(iv, ++sampleNumber);
                    var clear = Math.Min(clearBytes, sampleSize);
                    Ctr(aes, iv, fragment.AsSpan((int)position + clear, sampleSize - clear));
                    senc.Write(iv);
                    var entry = new byte[8];
                    BinaryPrimitives.WriteUInt16BigEndian(entry, 1);
                    BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(2), (ushort)clear);
                    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(4), (uint)(sampleSize - clear));
                    senc.Write(entry);
                    position += sampleSize;
                    count++;
                }
            }

            var header = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(header, 2);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)count);
            sencs[traf.Offset] = Box("senc", header, senc.ToArray());
        }

        var growth = sencs.Values.Sum(s => s.Length);
        shift += growth;
        var moofChildren = new List<byte[]>();
        foreach (var child in trafs)
        {
            if (child.Type != "traf")
            {
                moofChildren.Add(fragment.AsSpan(child.Offset, child.Size).ToArray());
                continue;
            }

            var trafChildren = new List<byte[]>();
            foreach (var part in Children(fragment, child.Offset + 8, child.Offset + child.Size))
            {
                var bytes = fragment.AsSpan(part.Offset, part.Size).ToArray();
                var flags = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8)) & 0xFFFFFF;
                if (part.Type == "trun")
                {
                    BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)) + growth);
                }
                else if (part.Type == "tfhd" && (flags & 1) != 0)
                {
                    BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(16), (ulong)((long)BinaryPrimitives.ReadUInt64BigEndian(bytes.AsSpan(16)) + shift));
                }

                trafChildren.Add(bytes);
            }

            trafChildren.Add(sencs[child.Offset]);
            moofChildren.Add(Box("traf", [.. trafChildren]));
        }

        return Box("moof", [.. moofChildren]);
    }

    private static void Ctr(Aes aes, byte[] iv, Span<byte> data)
    {
        var counter = new byte[16];
        iv.CopyTo(counter, 0);
        var stream = new byte[16];
        for (var i = 0; i < data.Length; i++)
        {
            if (i % 16 == 0)
            {
                aes.EncryptEcb(counter, stream, PaddingMode.None);
                for (var j = 15; j >= 0 && ++counter[j] == 0; j--)
                {
                }
            }

            data[i] ^= stream[i % 16];
        }
    }
}
