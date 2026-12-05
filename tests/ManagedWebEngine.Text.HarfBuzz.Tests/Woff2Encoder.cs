using System.Buffers.Binary;
using System.IO.Compression;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>
/// A WOFF2 file of a TrueType file (W3C, "WOFF File Format 2.0"), for the decoder's tests and the WOFF2 fixtures of the
/// web fonts reference page: glyf and loca transformed (triplet-encoded points, composite glyphs, explicit bounding boxes
/// only where they differ from the points, instructions), hmtx transformed when its left side bearings equal the glyphs'
/// xMin, all tables in one Brotli stream of the runtime's encoder.
/// </summary>
internal static class Woff2Encoder
{
    private const uint Glyf = 0x676C7966;
    private const uint Loca = 0x6C6F6361;
    private const uint Hmtx = 0x686D7478;

    private static readonly string[] KnownTags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ",
        "VORG", "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS",
        "GSUB", "EBSC", "JSTF", "MATH", "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc",
        "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar", "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop",
        "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    /// <summary>The tables of an OpenType file by tag, in the file's order.</summary>
    public static List<(uint Tag, byte[] Data)> Tables(byte[] sfnt)
    {
        var tables = new List<(uint, byte[])>();
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4)); i++)
        {
            var record = sfnt.AsSpan(12 + i * 16);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            tables.Add((BinaryPrimitives.ReadUInt32BigEndian(record), sfnt.AsSpan(offset, length).ToArray()));
        }

        return tables;
    }

    public static uint Tag(string tag) => (uint)(tag[0] << 24 | tag[1] << 16 | tag[2] << 8 | tag[3]);

    public static byte[] Encode(byte[] sfnt)
    {
        var tables = Tables(sfnt);
        var byTag = tables.ToDictionary(t => t.Tag, t => t.Data);
        var head = byTag[Tag("head")];
        var numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(byTag[Tag("maxp")].AsSpan(4));
        var (glyf, xMins) = TransformGlyf(byTag[Glyf], byTag[Loca], numGlyphs, BinaryPrimitives.ReadInt16BigEndian(head.AsSpan(50)));
        var numberOfHMetrics = BinaryPrimitives.ReadUInt16BigEndian(byTag[Tag("hhea")].AsSpan(34));
        var hmtx = TransformHmtx(byTag[Hmtx], xMins, numberOfHMetrics);

        // loca right after glyf (5.1); the rest in the file's order.
        var ordered = tables.Where(t => t.Tag != Loca).ToList();
        ordered.Insert(ordered.FindIndex(t => t.Tag == Glyf) + 1, (Loca, byTag[Loca]));
        var directory = new List<byte>();
        var stream = new List<byte>();
        foreach (var (tag, data) in ordered)
        {
            var known = Array.FindIndex(KnownTags, known => Tag(known) == tag);
            var transformed = tag switch { Glyf => glyf, Loca => Array.Empty<byte>(), Hmtx => hmtx, _ => null };
            var version = tag is Glyf or Loca ? (transformed is null ? 3 : 0) : (transformed is null ? 0 : 1);
            directory.Add((byte)((version << 6) | (known < 0 ? 0x3F : known)));
            if (known < 0)
            {
                directory.AddRange(BigEndian(tag));
            }

            directory.AddRange(Base128((uint)data.Length));
            if (transformed is not null)
            {
                directory.AddRange(Base128((uint)transformed.Length));
            }

            stream.AddRange(transformed ?? data);
        }

        var compressed = new byte[BrotliEncoder.GetMaxCompressedLength(stream.Count)];
        if (!BrotliEncoder.TryCompress(stream.ToArray(), compressed, out var compressedLength, quality: 11, window: 22))
        {
            throw new InvalidOperationException("Brotli failed.");
        }

        var length = 48 + directory.Count + compressedLength;
        var woff2 = new byte[(length + 3) & ~3];
        BinaryPrimitives.WriteUInt32BigEndian(woff2, 0x774F4632);
        BinaryPrimitives.WriteUInt32BigEndian(woff2.AsSpan(4), BinaryPrimitives.ReadUInt32BigEndian(sfnt));
        BinaryPrimitives.WriteUInt32BigEndian(woff2.AsSpan(8), (uint)woff2.Length);
        BinaryPrimitives.WriteUInt16BigEndian(woff2.AsSpan(12), (ushort)tables.Count);
        BinaryPrimitives.WriteUInt32BigEndian(woff2.AsSpan(16), (uint)(12 + 16 * tables.Count + tables.Sum(t => (t.Data.Length + 3) & ~3)));
        BinaryPrimitives.WriteUInt32BigEndian(woff2.AsSpan(20), (uint)compressedLength);
        BinaryPrimitives.WriteUInt16BigEndian(woff2.AsSpan(24), 1);
        directory.ToArray().CopyTo(woff2, 48);
        compressed.AsSpan(0, compressedLength).CopyTo(woff2.AsSpan(48 + directory.Count));
        return woff2;
    }

    /// <summary>The offset of the Brotli stream in a WOFF2 file: right after its table directory.</summary>
    public static int CompressedDataOffset(byte[] woff2)
    {
        var position = 48;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(woff2.AsSpan(12)); i++)
        {
            var flags = woff2[position++];
            position += (flags & 0x3F) == 0x3F ? 4 : 0;
            var tag = (flags & 0x3F) == 0x3F ? BinaryPrimitives.ReadUInt32BigEndian(woff2.AsSpan(position - 4)) : Tag(KnownTags[flags & 0x3F]);
            var transformed = tag is Glyf or Loca ? flags >> 6 != 3 : flags >> 6 != 0;
            for (var values = transformed ? 2 : 1; values > 0; values--)
            {
                while ((woff2[position++] & 0x80) != 0)
                {
                }
            }
        }

        return position;
    }

    private static (byte[] Glyf, short[] XMins) TransformGlyf(byte[] glyf, byte[] loca, int numGlyphs, int indexFormat)
    {
        List<byte> nContours = [], nPoints = [], flags = [], glyphs = [], composites = [], bboxes = [], instructions = [];
        var bboxBitmap = new byte[4 * ((numGlyphs + 31) >> 5)];
        var overlapBitmap = new byte[(numGlyphs + 7) >> 3];
        var hasOverlap = false;
        var xMins = new short[numGlyphs];
        int Offset(int glyph) => indexFormat == 0 ? BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(glyph * 2)) * 2 : (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(glyph * 4));
        for (var glyph = 0; glyph < numGlyphs; glyph++)
        {
            var data = glyf.AsSpan(Offset(glyph), Offset(glyph + 1) - Offset(glyph));
            if (data.Length == 0)
            {
                nContours.AddRange(BigEndian((ushort)0));
                continue;
            }

            var contours = BinaryPrimitives.ReadInt16BigEndian(data);
            var bbox = data.Slice(2, 8);
            xMins[glyph] = BinaryPrimitives.ReadInt16BigEndian(bbox);
            nContours.AddRange(data[..2].ToArray());
            if (contours < 0)
            {
                var position = 10;
                ushort componentFlags;
                var hasInstructions = false;
                do
                {
                    componentFlags = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
                    hasInstructions |= (componentFlags & 0x0100) != 0;
                    position += 4 + ((componentFlags & 0x0001) != 0 ? 4 : 2)
                        + ((componentFlags & 0x0008) != 0 ? 2 : (componentFlags & 0x0040) != 0 ? 4 : (componentFlags & 0x0080) != 0 ? 8 : 0);
                }
                while ((componentFlags & 0x0020) != 0);

                composites.AddRange(data[10..position].ToArray());
                if (hasInstructions)
                {
                    var length = BinaryPrimitives.ReadUInt16BigEndian(data[position..]);
                    glyphs.AddRange(UInt255(length));
                    instructions.AddRange(data.Slice(position + 2, length).ToArray());
                }

                bboxBitmap[glyph >> 3] |= (byte)(0x80 >> (glyph & 7));
                bboxes.AddRange(bbox.ToArray());
                continue;
            }

            var endPoints = new int[contours];
            for (var c = 0; c < contours; c++)
            {
                endPoints[c] = BinaryPrimitives.ReadUInt16BigEndian(data[(10 + c * 2)..]);
                nPoints.AddRange(UInt255(endPoints[c] - (c == 0 ? -1 : endPoints[c - 1])));
            }

            var points = contours == 0 ? 0 : endPoints[^1] + 1;
            var instructionLength = BinaryPrimitives.ReadUInt16BigEndian(data[(10 + contours * 2)..]);
            var p = 12 + contours * 2;
            instructions.AddRange(data.Slice(p, instructionLength).ToArray());
            p += instructionLength;
            var pointFlags = new byte[points];
            for (var i = 0; i < points;)
            {
                var flag = data[p++];
                pointFlags[i++] = flag;
                if ((flag & 0x08) != 0)
                {
                    for (var repeat = data[p++]; repeat > 0; repeat--)
                    {
                        pointFlags[i++] = flag;
                    }
                }
            }

            if (points > 0 && (pointFlags[0] & 0x40) != 0)
            {
                overlapBitmap[glyph >> 3] |= (byte)(0x80 >> (glyph & 7));
                hasOverlap = true;
            }

            var dxs = Deltas(data, ref p, pointFlags, 0x02, 0x10);
            var dys = Deltas(data, ref p, pointFlags, 0x04, 0x20);
            int x = 0, y = 0, xMin = int.MaxValue, yMin = int.MaxValue, xMax = int.MinValue, yMax = int.MinValue;
            for (var i = 0; i < points; i++)
            {
                Triplet(flags, glyphs, dxs[i], dys[i], (pointFlags[i] & 0x01) != 0);
                (x, y) = (x + dxs[i], y + dys[i]);
                (xMin, yMin, xMax, yMax) = (Math.Min(xMin, x), Math.Min(yMin, y), Math.Max(xMax, x), Math.Max(yMax, y));
            }

            glyphs.AddRange(UInt255(instructionLength));
            var computed = points == 0 ? new short[4] : [(short)xMin, (short)yMin, (short)xMax, (short)yMax];
            var stored = new[] { BinaryPrimitives.ReadInt16BigEndian(bbox), BinaryPrimitives.ReadInt16BigEndian(bbox[2..]), BinaryPrimitives.ReadInt16BigEndian(bbox[4..]), BinaryPrimitives.ReadInt16BigEndian(bbox[6..]) };
            if (!stored.SequenceEqual(computed))
            {
                bboxBitmap[glyph >> 3] |= (byte)(0x80 >> (glyph & 7));
                bboxes.AddRange(bbox.ToArray());
            }
        }

        var result = new List<byte>();
        result.AddRange(BigEndian((ushort)0));
        result.AddRange(BigEndian((ushort)(hasOverlap ? 1 : 0)));
        result.AddRange(BigEndian((ushort)numGlyphs));
        result.AddRange(BigEndian((ushort)indexFormat));
        bboxes.InsertRange(0, bboxBitmap);
        List<byte>[] streams = [nContours, nPoints, flags, glyphs, composites, bboxes, instructions];
        foreach (var stream in streams)
        {
            result.AddRange(BigEndian((uint)stream.Count));
        }

        foreach (var stream in streams)
        {
            result.AddRange(stream);
        }

        if (hasOverlap)
        {
            result.AddRange(overlapBitmap);
        }

        return (result.ToArray(), xMins);
    }

    private static int[] Deltas(ReadOnlySpan<byte> data, ref int position, byte[] flags, int shortBit, int sameBit)
    {
        var deltas = new int[flags.Length];
        for (var i = 0; i < flags.Length; i++)
        {
            if ((flags[i] & shortBit) != 0)
            {
                deltas[i] = (flags[i] & sameBit) != 0 ? data[position] : -data[position];
                position++;
            }
            else if ((flags[i] & sameBit) == 0)
            {
                deltas[i] = BinaryPrimitives.ReadInt16BigEndian(data[position..]);
                position += 2;
            }
        }

        return deltas;
    }

    /// <summary>One point as a flag and its coordinate bytes (WOFF2 5.2, table 2).</summary>
    private static void Triplet(List<byte> flags, List<byte> glyphs, int x, int y, bool onCurve)
    {
        var absX = Math.Abs(x);
        var absY = Math.Abs(y);
        var onCurveBit = onCurve ? 0 : 128;
        var xSign = x < 0 ? 0 : 1;
        var ySign = y < 0 ? 0 : 1;
        var signs = xSign + 2 * ySign;
        if (x == 0 && absY < 1280)
        {
            flags.Add((byte)(onCurveBit + ((absY & 0xF00) >> 7) + ySign));
            glyphs.Add((byte)absY);
        }
        else if (y == 0 && absX < 1280)
        {
            flags.Add((byte)(onCurveBit + 10 + ((absX & 0xF00) >> 7) + xSign));
            glyphs.Add((byte)absX);
        }
        else if (absX < 65 && absY < 65)
        {
            flags.Add((byte)(onCurveBit + 20 + ((absX - 1) & 0x30) + (((absY - 1) & 0x30) >> 2) + signs));
            glyphs.Add((byte)((((absX - 1) & 0xF) << 4) | ((absY - 1) & 0xF)));
        }
        else if (absX < 769 && absY < 769)
        {
            flags.Add((byte)(onCurveBit + 84 + 12 * (((absX - 1) & 0x300) >> 8) + (((absY - 1) & 0x300) >> 6) + signs));
            glyphs.Add((byte)(absX - 1));
            glyphs.Add((byte)(absY - 1));
        }
        else if (absX < 4096 && absY < 4096)
        {
            flags.Add((byte)(onCurveBit + 120 + signs));
            glyphs.Add((byte)(absX >> 4));
            glyphs.Add((byte)(((absX & 0xF) << 4) | (absY >> 8)));
            glyphs.Add((byte)absY);
        }
        else
        {
            flags.Add((byte)(onCurveBit + 124 + signs));
            glyphs.AddRange(BigEndian((ushort)absX));
            glyphs.AddRange(BigEndian((ushort)absY));
        }
    }

    /// <summary>The transformed hmtx (5.4) when every left side bearing is its glyph's xMin, otherwise null.</summary>
    private static byte[]? TransformHmtx(byte[] hmtx, short[] xMins, int numberOfHMetrics)
    {
        short Lsb(int glyph) => BinaryPrimitives.ReadInt16BigEndian(hmtx.AsSpan(glyph < numberOfHMetrics ? glyph * 4 + 2 : numberOfHMetrics * 4 + (glyph - numberOfHMetrics) * 2));
        if (!Enumerable.Range(0, xMins.Length).All(glyph => Lsb(glyph) == xMins[glyph]))
        {
            return null;
        }

        var result = new List<byte> { 0x03 };
        for (var i = 0; i < numberOfHMetrics; i++)
        {
            result.AddRange(hmtx.AsSpan(i * 4, 2).ToArray());
        }

        return result.ToArray();
    }

    private static byte[] UInt255(int value) => value switch
    {
        < 253 => [(byte)value],
        < 506 => [255, (byte)(value - 253)],
        < 759 => [254, (byte)(value - 506)],
        _ => [253, (byte)(value >> 8), (byte)value],
    };

    private static byte[] Base128(uint value)
    {
        var bytes = new List<byte> { (byte)(value & 0x7F) };
        for (value >>= 7; value != 0; value >>= 7)
        {
            bytes.Insert(0, (byte)(0x80 | (value & 0x7F)));
        }

        return bytes.ToArray();
    }

    private static byte[] BigEndian(ushort value) => [(byte)(value >> 8), (byte)value];

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}
