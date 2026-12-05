using System.Buffers.Binary;
using System.Text;
using ManagedWebEngine.Drm;

namespace ManagedWebEngine.Core;

/// <summary>
/// The decryption of a SourceBuffer's encrypted fragmented MP4 (EME, #1206) before it reaches the media backend: own
/// parsing of the Common Encryption boxes (ISO/IEC 23001-7) <c>tenc</c> (in <c>sinf/schi</c> of an <c>encv</c> or
/// <c>enca</c> sample entry), <c>senc</c>, <c>saiz</c>/<c>saio</c> and <c>pssh</c>. The initialization segment is
/// rewritten to the clear format (the sample entry gets its original format from <c>frma</c>, <c>sinf</c> and
/// <c>pssh</c> become <c>free</c>), each <c>moof</c> and its <c>mdat</c> are decrypted sample by sample with the keys of
/// the key system, and their encryption boxes become <c>free</c>; sizes never change. Appends may split boxes: a box is
/// held until it is complete, a <c>moof</c> until its <c>mdat</c> is. Bytes that are no MP4 boxes pass unchanged.
/// </summary>
internal sealed class Mp4Decryption
{
    // The top-level boxes of fragmented MP4 (ISO/IEC 14496-12, MSE's ISO BMFF byte stream format): anything else is no MP4.
    private static readonly HashSet<string> TopLevel = new(StringComparer.Ordinal)
    {
        "ftyp", "styp", "moov", "moof", "mdat", "sidx", "ssix", "emsg", "prft", "free", "skip", "uuid", "pssh", "meta", "mfra",
    };

    private readonly Dictionary<uint, Protection> _tracks = [];
    private readonly Dictionary<uint, uint> _defaultSampleSizes = [];
    private byte[] _pending = [];
    private bool _passThrough;

    /// <summary>The protection of a track from its tenc box and scheme.</summary>
    private sealed record Protection(EncryptionScheme Scheme, bool IsProtected, int IvSize, byte[] KeyId, byte[] ConstantIv, int Crypt, int Skip);

    /// <summary>The outcome of <see cref="Process"/>: the bytes for the backend, the pssh boxes of a new initialization segment, and whether a key is missing.</summary>
    public readonly record struct Step(byte[] Output, byte[]? InitData, bool WaitingForKey);

    /// <summary>An abort: the held bytes are dropped, and the next append is looked at afresh (MP4 or not).</summary>
    public void Reset()
    {
        _pending = [];
        _passThrough = false;
    }

    /// <summary>
    /// Takes appended bytes and returns what is ready for the backend. Where a fragment needs a key <paramref name="decrypt"/>
    /// does not have, it and everything after it stay held (<see cref="Step.WaitingForKey"/>); call again with no bytes once keys arrived.
    /// <see cref="InvalidDataException"/> for encryption boxes that do not parse, a sample outside its fragment, or a scheme other
    /// than cenc and cbcs; the held bytes are dropped then.
    /// </summary>
    public Step Process(ReadOnlySpan<byte> appended, Func<EncryptedSample, Span<byte>, bool> decrypt)
    {
        try
        {
            return ProcessBoxes(appended, decrypt);
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            _pending = [];
            throw e as InvalidDataException ?? new InvalidDataException("The encrypted MP4 does not parse.", e);
        }
    }

    private Step ProcessBoxes(ReadOnlySpan<byte> appended, Func<EncryptedSample, Span<byte>, bool> decrypt)
    {
        if (_passThrough)
        {
            return new Step(appended.ToArray(), null, false);
        }

        _pending = [.. _pending, .. appended];
        using var output = new MemoryStream();
        byte[]? initData = null;
        var waiting = false;
        var offset = 0;
        while (Box(_pending, offset, out var size, out var type))
        {
            if (size < 0)
            {
                // Not an MP4 box: from here on the bytes go to the backend as they are, which reports what it cannot parse.
                _passThrough = true;
                output.Write(_pending, offset, _pending.Length - offset);
                offset = _pending.Length;
                break;
            }

            if (type == "moof")
            {
                if (!Box(_pending, offset + size, out var next, out var nextType))
                {
                    break;
                }

                var length = size + (nextType == "mdat" && next > 0 ? next : 0);
                var fragment = _pending.AsSpan(offset, length).ToArray();
                if (!DecryptFragment(fragment, size, decrypt))
                {
                    waiting = true;
                    break;
                }

                output.Write(fragment);
                offset += length;
                continue;
            }

            var box = _pending.AsSpan(offset, size).ToArray();
            if (type == "moov" && RewriteInit(box) is { Length: > 0 } pssh)
            {
                initData = pssh;
            }

            output.Write(box);
            offset += size;
        }

        _pending = _pending[offset..];
        return new Step(output.ToArray(), initData, waiting);
    }

    // A complete box at offset: its size (-1: no MP4 box) and type; false if the header or the box is not all there yet.
    private static bool Box(byte[] data, int offset, out int size, out string type)
    {
        size = 0;
        type = string.Empty;
        if (data.Length - offset < 8)
        {
            return false;
        }

        long length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
        var name = data.AsSpan(offset + 4, 4);
        foreach (var c in name)
        {
            if (c is < 0x20 or > 0x7E)
            {
                size = -1;
                return true;
            }
        }

        type = Encoding.ASCII.GetString(name);
        if (!TopLevel.Contains(type))
        {
            size = -1;
            return true;
        }

        if (length == 1)
        {
            if (data.Length - offset < 16)
            {
                return false;
            }

            length = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset + 8));
        }

        if (length is < 8 or > int.MaxValue)
        {
            size = -1;
            return true;
        }

        size = (int)length;
        return data.Length - offset >= size;
    }

    // The children of the box at [start, end) after a header of the given length: (type, offset, size).
    private static List<(string Type, int Offset, int Size)> Children(byte[] data, int start, int end)
    {
        var children = new List<(string, int, int)>();
        var offset = start;
        while (end - offset >= 8)
        {
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            if (size < 8 || size > end - offset)
            {
                break;
            }

            children.Add((Encoding.ASCII.GetString(data, offset + 4, 4), offset, size));
            offset += size;
        }

        return children;
    }

    private static void Rename(byte[] data, int offset, string type) => Encoding.ASCII.GetBytes(type, data.AsSpan(offset + 4, 4));

    // Reads the tracks' protection, rewrites the sample entries to their clear format and returns the moov's pssh boxes.
    private byte[] RewriteInit(byte[] moov)
    {
        using var pssh = new MemoryStream();
        foreach (var (type, offset, size) in Children(moov, 8, moov.Length))
        {
            if (type == "pssh")
            {
                pssh.Write(moov, offset, size);
                Rename(moov, offset, "free");
            }
            else if (type == "trak")
            {
                RewriteTrack(moov, offset, size);
            }
            else if (type == "mvex")
            {
                foreach (var trex in Children(moov, offset + 8, offset + size).Where(c => c.Type == "trex" && c.Size >= 32))
                {
                    _defaultSampleSizes[U32(moov, trex.Offset + 12)] = U32(moov, trex.Offset + 24);
                }
            }
        }

        return pssh.ToArray();
    }

    private void RewriteTrack(byte[] data, int trak, int trakSize)
    {
        uint trackId = 0;
        var children = Children(data, trak + 8, trak + trakSize);
        if (children.Find(c => c.Type == "tkhd") is { Size: > 0 } tkhd)
        {
            trackId = U32(data, tkhd.Offset + (data[tkhd.Offset + 8] == 1 ? 28 : 20));
        }

        var stsd = Find(data, children, "mdia", "minf", "stbl", "stsd");
        if (stsd is not { } box)
        {
            return;
        }

        foreach (var (type, offset, size) in Children(data, box.Offset + 16, box.Offset + box.Size))
        {
            // The child boxes of a visual sample entry start after its 78 bytes of fields, of an audio entry after 28.
            var fields = type == "encv" ? 78 : type == "enca" ? 28 : -1;
            if (fields < 0)
            {
                continue;
            }

            foreach (var sinf in Children(data, offset + 8 + fields, offset + size).Where(c => c.Type == "sinf"))
            {
                var parts = Children(data, sinf.Offset + 8, sinf.Offset + sinf.Size);
                var scheme = parts.Find(c => c.Type == "schm") is { Size: >= 16 } schm ? Encoding.ASCII.GetString(data, schm.Offset + 12, 4) : "cenc";
                if (parts.Find(c => c.Type == "frma") is { Size: >= 12 } frma)
                {
                    Array.Copy(data, frma.Offset + 8, data, offset + 4, 4);
                }

                if (Find(data, parts, "schi", "tenc") is { } tenc && tenc.Size >= 32)
                {
                    var t = tenc.Offset;
                    var version = data[t + 8];
                    var pattern = version == 0 ? (byte)0 : data[t + 13];
                    var isProtected = data[t + 14] != 0;
                    var ivSize = data[t + 15];
                    var keyId = data.AsSpan(t + 16, 16).ToArray();
                    byte[] constantIv = [];
                    if (isProtected && ivSize == 0 && tenc.Size >= 33)
                    {
                        var constantSize = data[t + 32];
                        constantIv = data.AsSpan(t + 33, Math.Min(constantSize, tenc.Size - 33)).ToArray();
                    }

                    // Only cenc and cbcs: cens (CTR with a pattern) and cbc1 (CBC chained across subsamples) would decrypt wrongly.
                    var encryption = scheme switch
                    {
                        "cenc" => EncryptionScheme.Cenc,
                        "cbcs" => EncryptionScheme.Cbcs,
                        _ => throw new InvalidDataException($"The protection scheme '{scheme}' is not supported (only cenc and cbcs)."),
                    };
                    _tracks[trackId] = new Protection(encryption, isProtected,
                        ivSize, keyId, constantIv, pattern >> 4, pattern & 0xF);
                }

                Rename(data, sinf.Offset, "free");
            }
        }
    }

    private static (string Type, int Offset, int Size)? Find(byte[] data, List<(string Type, int Offset, int Size)> children, params string[] path)
    {
        (string Type, int Offset, int Size)? box = null;
        foreach (var type in path)
        {
            box = children.Find(c => c.Type == type) is { Size: > 0 } found ? found : null;
            if (box is not { } current)
            {
                return null;
            }

            // stsd is a full box with an entry count: its entries are read by the caller.
            children = type == "stsd" ? [] : Children(data, current.Offset + 8, current.Offset + current.Size);
        }

        return box;
    }

    private static uint U32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));

    // Decrypts the samples of every traf of the moof at the start of fragment (moof, then its mdat) in place, all or nothing.
    private bool DecryptFragment(byte[] fragment, int moofSize, Func<EncryptedSample, Span<byte>, bool> decrypt)
    {
        var copy = fragment.ToArray();
        foreach (var traf in Children(copy, 8, moofSize).Where(c => c.Type == "traf"))
        {
            if (!DecryptTrack(copy, traf.Offset, traf.Size, decrypt))
            {
                return false;
            }
        }

        copy.CopyTo(fragment, 0);
        return true;
    }

    private bool DecryptTrack(byte[] data, int traf, int trafSize, Func<EncryptedSample, Span<byte>, bool> decrypt)
    {
        var children = Children(data, traf + 8, traf + trafSize);
        if (children.Find(c => c.Type == "tfhd") is not { Size: >= 16 } tfhd)
        {
            return true;
        }

        var flags = U32(data, tfhd.Offset + 8) & 0xFFFFFF;
        var trackId = U32(data, tfhd.Offset + 12);
        if (!_tracks.TryGetValue(trackId, out var protection))
        {
            return true;
        }

        // MSE's byte stream format places the samples relative to the moof; an absolute base data offset cannot be resolved.
        if ((flags & 0x1) != 0 && protection.IsProtected)
        {
            throw new InvalidDataException("An encrypted track fragment with an absolute base data offset is not supported.");
        }

        var field = tfhd.Offset + 16 + ((flags & 0x1) != 0 ? 8 : 0);
        const long baseOffset = 0;

        if ((flags & 0x2) != 0)
        {
            field += 4;
        }

        if ((flags & 0x8) != 0)
        {
            field += 4;
        }

        var defaultSize = (flags & 0x10) != 0 ? U32(data, field) : _defaultSampleSizes.GetValueOrDefault(trackId);

        // The samples of every trun: where they start in the fragment and how long they are.
        var samples = new List<(int Offset, int Size)>();
        foreach (var trun in children.Where(c => c.Type == "trun"))
        {
            var t = trun.Offset;
            var trunFlags = U32(data, t + 8) & 0xFFFFFF;
            var count = U32(data, t + 12);
            var p = t + 16;
            // The count must fit the trun's per-sample fields and, without any, the fragment: never more samples than bytes.
            var perSample = 4 * (((trunFlags & 0x100) != 0 ? 1 : 0) + ((trunFlags & 0x200) != 0 ? 1 : 0) + ((trunFlags & 0x400) != 0 ? 1 : 0)
                + ((trunFlags & 0x800) != 0 ? 1 : 0));
            var header = 16 + ((trunFlags & 0x1) != 0 ? 4 : 0) + ((trunFlags & 0x4) != 0 ? 4 : 0);
            if (count > data.Length || (perSample > 0 && count > (ulong)Math.Max(0, trun.Size - header) / (ulong)perSample)
                || samples.Count + count > data.Length)
            {
                throw new InvalidDataException("The sample count of a trun does not fit the box.");
            }

            var dataOffset = 0;
            if ((trunFlags & 0x1) != 0)
            {
                dataOffset = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(p));
                p += 4;
            }

            if ((trunFlags & 0x4) != 0)
            {
                p += 4;
            }

            var position = baseOffset + dataOffset;
            for (var i = 0; i < count; i++)
            {
                if ((trunFlags & 0x100) != 0)
                {
                    p += 4;
                }

                var size = defaultSize;
                if ((trunFlags & 0x200) != 0)
                {
                    size = U32(data, p);
                    p += 4;
                }

                if ((trunFlags & 0x400) != 0)
                {
                    p += 4;
                }

                if ((trunFlags & 0x800) != 0)
                {
                    p += 4;
                }

                if (protection.IsProtected && (position < 0 || position + size > data.Length))
                {
                    throw new InvalidDataException("A sample of an encrypted track lies outside its fragment.");
                }

                samples.Add(((int)position, (int)size));
                position += size;
            }
        }

        var info = AuxiliaryInfo(data, children, protection, baseOffset, samples.Count);
        for (var i = 0; i < samples.Count; i++)
        {
            var (offset, size) = samples[i];
            if (!protection.IsProtected)
            {
                continue;
            }

            var (iv, subsamples) = i < info.Count ? info[i] : (protection.ConstantIv, []);
            var sample = new EncryptedSample(protection.Scheme, protection.KeyId, iv.Length > 0 ? iv : protection.ConstantIv, subsamples,
                protection.Crypt, protection.Skip);
            if (!decrypt(sample, data.AsSpan(offset, size)))
            {
                return false;
            }
        }

        foreach (var box in children.Where(c => c.Type is "senc" or "saiz" or "saio"))
        {
            Rename(data, box.Offset, "free");
        }

        return true;
    }

    // The IV and the subsamples of every sample: from senc, or from the auxiliary information saiz and saio point to.
    private static List<(byte[] Iv, Subsample[] Subsamples)> AuxiliaryInfo(byte[] data, List<(string Type, int Offset, int Size)> children,
        Protection protection, long baseOffset, int sampleCount)
    {
        var result = new List<(byte[], Subsample[])>();
        if (children.Find(c => c.Type == "senc") is { Size: >= 16 } senc)
        {
            var hasSubsamples = (U32(data, senc.Offset + 8) & 0x2) != 0;
            var count = U32(data, senc.Offset + 12);
            if (count > sampleCount)
            {
                throw new InvalidDataException("The senc box describes more samples than the track fragment has.");
            }

            var p = senc.Offset + 16;
            for (var i = 0; i < count && p <= senc.Offset + senc.Size; i++)
            {
                result.Add(Entry(data, ref p, protection.IvSize, hasSubsamples));
            }

            return result;
        }

        if (children.Find(c => c.Type == "saiz") is not { Size: >= 17 } saiz || children.Find(c => c.Type == "saio") is not { Size: >= 20 } saio)
        {
            return result;
        }

        var z = saiz.Offset + 12 + ((U32(data, saiz.Offset + 8) & 1) != 0 ? 8 : 0);
        var defaultInfoSize = data[z];
        var infoCount = U32(data, z + 1);
        var o = saio.Offset + 12 + ((U32(data, saio.Offset + 8) & 1) != 0 ? 8 : 0);
        if (U32(data, o) == 0)
        {
            return result;
        }

        var position = (int)(baseOffset + (data[saio.Offset + 8] == 0 ? U32(data, o + 4) : (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(o + 4))));
        for (var i = 0; i < Math.Min(infoCount, sampleCount); i++)
        {
            var size = defaultInfoSize != 0 ? defaultInfoSize : data[z + 5 + i];
            var p = position;
            result.Add(Entry(data, ref p, protection.IvSize, size > protection.IvSize));
            position += size;
        }

        return result;
    }

    private static (byte[] Iv, Subsample[] Subsamples) Entry(byte[] data, ref int p, int ivSize, bool hasSubsamples)
    {
        var iv = data.AsSpan(p, ivSize).ToArray();
        p += ivSize;
        if (!hasSubsamples)
        {
            return (iv, []);
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p));
        p += 2;
        var subsamples = new Subsample[count];
        for (var j = 0; j < count; j++)
        {
            subsamples[j] = new Subsample(BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(p)), (int)U32(data, p + 2));
            p += 6;
        }

        return (iv, subsamples);
    }
}
