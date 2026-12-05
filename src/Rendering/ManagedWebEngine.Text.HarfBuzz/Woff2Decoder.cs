using System.Buffers.Binary;
using System.IO.Compression;

namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// WOFF2 (W3C, "WOFF File Format 2.0") to an OpenType/TrueType file: the table directory with its known-tag table and
/// UIntBase128 lengths, one Brotli stream for all tables (the runtime's <see cref="BrotliDecoder"/>), the transformed
/// <c>glyf</c>/<c>loca</c> (5.1: triplet-encoded points, composite glyphs, bounding boxes, instructions) and the
/// transformed <c>hmtx</c> (5.4) rebuilt, every table checksum and head's checkSumAdjustment recomputed. Metadata and
/// private data are dropped; font collections (<c>ttcf</c>) are rejected.
/// </summary>
internal static class Woff2Decoder
{
    private const uint Woff2Signature = 0x774F4632; // "wOF2"
    private const uint CollectionFlavor = 0x74746366; // "ttcf"
    private const int HeaderSize = 48;

    private const uint Glyf = 0x676C7966;
    private const uint Loca = 0x6C6F6361;
    private const uint Hmtx = 0x686D7478;
    private const uint Hhea = 0x68686561;
    private const uint Head = 0x68656164;

    /// <summary>The known table tags of the directory, by their index in the flags byte (5.2, table 1).</summary>
    private static readonly string[] KnownTags =
    [
        "cmap", "head", "hhea", "hmtx", "maxp", "name", "OS/2", "post", "cvt ", "fpgm", "glyf", "loca", "prep", "CFF ",
        "VORG", "EBDT", "EBLC", "gasp", "hdmx", "kern", "LTSH", "PCLT", "VDMX", "vhea", "vmtx", "BASE", "GDEF", "GPOS",
        "GSUB", "EBSC", "JSTF", "MATH", "CBDT", "CBLC", "COLR", "CPAL", "SVG ", "sbix", "acnt", "avar", "bdat", "bloc",
        "bsln", "cvar", "fdsc", "feat", "fmtx", "fvar", "gvar", "hsty", "just", "lcar", "mort", "morx", "opbd", "prop",
        "trak", "Zapf", "Silf", "Glat", "Gloc", "Feat", "Sill",
    ];

    public static bool IsWoff2(ReadOnlySpan<byte> data) => data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) == Woff2Signature;

    /// <summary>
    /// The OpenType bytes of a WOFF2 file. A malformed file (wrong signature, truncated directory or streams, a Brotli
    /// stream that does not decode to exactly the tables' lengths, glyph data that does not add up, or a decoded size above
    /// <see cref="WoffDecoder.MaxSfntSize"/>) and a font collection throw <see cref="FontLoadException"/>.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> woff2)
    {
        if (!IsWoff2(woff2) || woff2.Length < HeaderSize)
        {
            throw new FontLoadException("The data is no WOFF2 file.");
        }

        var header = new Reader(woff2);
        header.Skip(4);
        var flavor = header.U32();
        header.Skip(4); // length
        var numTables = header.U16();
        header.Skip(2); // reserved
        var totalSfntSize = header.U32();
        var totalCompressedSize = header.U32();
        if (flavor == CollectionFlavor)
        {
            throw new FontLoadException("WOFF2 font collections are not supported.");
        }

        if (numTables == 0)
        {
            throw new FontLoadException("The WOFF2 file has no tables.");
        }

        if (totalSfntSize > WoffDecoder.MaxSfntSize)
        {
            throw new FontLoadException($"The WOFF2 file claims a decoded size of {totalSfntSize} bytes, more than the {WoffDecoder.MaxSfntSize} accepted.");
        }

        // The table directory (5.2).
        var directory = new Reader(woff2) { Position = HeaderSize };
        var entries = new TableEntry[numTables];
        long streamLength = 0;
        for (var i = 0; i < numTables; i++)
        {
            var flags = directory.U8();
            var tag = (flags & 0x3F) == 0x3F ? directory.U32() : TagOf(KnownTags[flags & 0x3F]);
            var version = flags >> 6;
            var origLength = directory.UIntBase128();
            // glyf and loca are transformed with version 0 and stored as they are with 3; every other table the other way round.
            var transformed = tag is Glyf or Loca ? version != 3 : version != 0;
            var length = transformed ? directory.UIntBase128() : origLength;
            if (transformed && (tag is not (Glyf or Loca or Hmtx) || tag is Glyf or Loca && version != 0 || tag == Hmtx && version != 1))
            {
                throw new FontLoadException("The WOFF2 file uses an unknown table transform.");
            }

            if (origLength > WoffDecoder.MaxSfntSize || length > WoffDecoder.MaxSfntSize)
            {
                throw new FontLoadException("A WOFF2 table is larger than the decoded font may be.");
            }

            entries[i] = new TableEntry(tag, transformed, origLength, length, (int)streamLength);
            streamLength += length;
        }

        if (streamLength > WoffDecoder.MaxSfntSize)
        {
            throw new FontLoadException("The WOFF2 tables are larger than the decoded font may be.");
        }

        if (entries.Select(e => e.Tag).Distinct().Count() != entries.Length)
        {
            throw new FontLoadException("The WOFF2 table directory names a table twice.");
        }

        // One Brotli stream for all tables, right after the directory (5.5); it must decode to exactly their lengths.
        if (totalCompressedSize > woff2.Length - directory.Position)
        {
            throw new FontLoadException("The WOFF2 compressed data is truncated.");
        }

        var stream = new byte[streamLength];
        if (!BrotliDecoder.TryDecompress(woff2.Slice(directory.Position, (int)totalCompressedSize), stream, out var written) || written != streamLength)
        {
            throw new FontLoadException("The WOFF2 Brotli stream does not decode to the tables.");
        }

        var tables = new List<(uint Tag, byte[] Data)>(numTables);
        var glyf = Array.Find(entries, e => e.Tag == Glyf);
        var loca = Array.Find(entries, e => e.Tag == Loca);
        if (glyf.Transformed != loca.Transformed || loca.Transformed && loca.Length != 0)
        {
            throw new FontLoadException("The WOFF2 glyf and loca tables are transformed differently.");
        }

        short[]? xMins = null;
        if (glyf.Transformed)
        {
            var (glyfData, locaData, mins) = ReconstructGlyf(stream.AsSpan(glyf.Offset, (int)glyf.Length), loca.OrigLength);
            tables.Add((Glyf, glyfData));
            tables.Add((Loca, locaData));
            xMins = mins;
        }

        foreach (var entry in entries)
        {
            if (entry.Tag is Glyf or Loca && entry.Transformed)
            {
                continue;
            }

            var data = stream.AsSpan(entry.Offset, (int)entry.Length);
            tables.Add((entry.Tag, entry.Transformed ? ReconstructHmtx(data, xMins, entries, stream, entry.OrigLength) : data.ToArray()));
        }

        return Assemble(flavor, tables);
    }

    private static uint TagOf(string tag) => (uint)(tag[0] << 24 | tag[1] << 16 | tag[2] << 8 | tag[3]);

    /// <summary>The glyf and loca tables of the transformed glyf table (5.1), and the xMin of every glyph for hmtx.</summary>
    private static (byte[] Glyf, byte[] Loca, short[] XMins) ReconstructGlyf(ReadOnlySpan<byte> data, uint locaLength)
    {
        var header = new Reader(data);
        header.Skip(2); // reserved
        var optionFlags = header.U16();
        var numGlyphs = header.U16();
        var indexFormat = header.U16();
        var sizes = new uint[7];
        for (var i = 0; i < sizes.Length; i++)
        {
            sizes[i] = header.U32();
        }

        var position = (long)header.Position;
        if (position + sizes.Sum(size => (long)size) > data.Length)
        {
            throw new FontLoadException("A WOFF2 glyph stream is truncated.");
        }

        var nContours = new Reader(Next(data, ref position, sizes[0]));
        var nPoints = new Reader(Next(data, ref position, sizes[1]));
        var flagStream = new Reader(Next(data, ref position, sizes[2]));
        var glyphStream = new Reader(Next(data, ref position, sizes[3]));
        var compositeStream = new Reader(Next(data, ref position, sizes[4]));
        var bboxStream = new Reader(Next(data, ref position, sizes[5]));
        var instructions = new Reader(Next(data, ref position, sizes[6]));
        var bboxBitmap = bboxStream.Bytes(4 * ((numGlyphs + 31) >> 5));
        var overlapBitmap = ReadOnlySpan<byte>.Empty;
        if ((optionFlags & 1) != 0)
        {
            var overlapLength = (numGlyphs + 7) >> 3;
            if (position + overlapLength > data.Length)
            {
                throw new FontLoadException("The WOFF2 overlap bitmap is truncated.");
            }

            overlapBitmap = data.Slice((int)position, overlapLength);
        }

        var expectedLoca = (numGlyphs + 1) * (indexFormat == 0 ? 2 : 4);
        if (locaLength != expectedLoca)
        {
            throw new FontLoadException("The WOFF2 loca length does not fit the glyph count.");
        }

        var glyf = new GlyfWriter();
        var loca = new byte[expectedLoca];
        var xMins = new short[numGlyphs];
        var xs = new List<int>();
        var ys = new List<int>();
        var onCurve = new List<bool>();
        var endPoints = new List<int>();
        for (var glyph = 0; glyph < numGlyphs; glyph++)
        {
            WriteLoca(loca, indexFormat, glyph, glyf.Length);
            var contours = nContours.I16();
            var hasBbox = (bboxBitmap[glyph >> 3] & (0x80 >> (glyph & 7))) != 0;
            if (contours == 0)
            {
                if (hasBbox)
                {
                    throw new FontLoadException("An empty WOFF2 glyph has a bounding box.");
                }

                continue;
            }

            if (contours < 0)
            {
                // A composite glyph (5.1, "composite glyph"): the component records as they are, an explicit bbox.
                if (contours != -1 || !hasBbox)
                {
                    throw new FontLoadException("A WOFF2 composite glyph is malformed.");
                }

                var start = compositeStream.Position;
                var hasInstructions = false;
                ushort flags;
                do
                {
                    flags = compositeStream.U16();
                    hasInstructions |= (flags & 0x0100) != 0;
                    var argumentSize = (flags & 0x0001) != 0 ? 4 : 2;
                    var scaleSize = (flags & 0x0008) != 0 ? 2 : (flags & 0x0040) != 0 ? 4 : (flags & 0x0080) != 0 ? 8 : 0;
                    compositeStream.Skip(2 + argumentSize + scaleSize);
                }
                while ((flags & 0x0020) != 0);

                glyf.I16(-1);
                xMins[glyph] = WriteExplicitBbox(ref bboxStream, glyf);
                glyf.Bytes(compositeStream.Slice(start, compositeStream.Position - start));
                if (hasInstructions)
                {
                    var length = glyphStream.UInt255();
                    glyf.U16((ushort)length);
                    glyf.Bytes(instructions.Bytes(length));
                }

                glyf.Pad();
                continue;
            }

            // A simple glyph: the points of every contour, as triplets of a flag and its coordinate bytes (5.2, "triplet encoding").
            endPoints.Clear();
            var points = 0;
            for (var c = 0; c < contours; c++)
            {
                points += nPoints.UInt255();
                if (points > 0xFFFF)
                {
                    throw new FontLoadException("A WOFF2 glyph has too many points.");
                }

                endPoints.Add(points - 1);
            }

            xs.Clear();
            ys.Clear();
            onCurve.Clear();
            int x = 0, y = 0;
            for (var p = 0; p < points; p++)
            {
                var flag = flagStream.U8();
                onCurve.Add((flag & 0x80) == 0);
                var (dx, dy) = Triplet(flag & 0x7F, ref glyphStream);
                x += dx;
                y += dy;
                xs.Add(x);
                ys.Add(y);
            }

            var instructionLength = glyphStream.UInt255();
            glyf.I16(contours);
            if (hasBbox)
            {
                xMins[glyph] = WriteExplicitBbox(ref bboxStream, glyf);
            }
            else
            {
                var bbox = points == 0 ? (0, 0, 0, 0) : (xs.Min(), ys.Min(), xs.Max(), ys.Max());
                xMins[glyph] = (short)bbox.Item1;
                glyf.I16(bbox.Item1);
                glyf.I16(bbox.Item2);
                glyf.I16(bbox.Item3);
                glyf.I16(bbox.Item4);
            }

            foreach (var end in endPoints)
            {
                glyf.U16((ushort)end);
            }

            glyf.U16((ushort)instructionLength);
            glyf.Bytes(instructions.Bytes(instructionLength));
            var overlap = !overlapBitmap.IsEmpty && (overlapBitmap[glyph >> 3] & (0x80 >> (glyph & 7))) != 0;
            glyf.Points(xs, ys, onCurve, overlap);
            glyf.Pad();
            if (glyf.Length > WoffDecoder.MaxSfntSize)
            {
                throw new FontLoadException("The WOFF2 glyf table is larger than the decoded font may be.");
            }
        }

        WriteLoca(loca, indexFormat, numGlyphs, glyf.Length);
        return (glyf.ToArray(), loca, xMins);
    }

    private static ReadOnlySpan<byte> Next(ReadOnlySpan<byte> data, ref long position, uint size)
    {
        var stream = data.Slice((int)position, (int)size);
        position += size;
        return stream;
    }

    private static short WriteExplicitBbox(ref Reader bboxStream, GlyfWriter glyf)
    {
        var xMin = bboxStream.I16();
        glyf.I16(xMin);
        glyf.I16(bboxStream.I16());
        glyf.I16(bboxStream.I16());
        glyf.I16(bboxStream.I16());
        return xMin;
    }

    private static void WriteLoca(byte[] loca, int indexFormat, int glyph, int offset)
    {
        if (indexFormat == 0)
        {
            if (offset / 2 > 0xFFFF)
            {
                throw new FontLoadException("The WOFF2 glyf table is too large for a short loca.");
            }

            BinaryPrimitives.WriteUInt16BigEndian(loca.AsSpan(glyph * 2), (ushort)(offset / 2));
        }
        else
        {
            BinaryPrimitives.WriteUInt32BigEndian(loca.AsSpan(glyph * 4), (uint)offset);
        }
    }

    /// <summary>The coordinate deltas of one point (WOFF2 5.2, "triplet encoding", table 2).</summary>
    private static (int Dx, int Dy) Triplet(int flag, ref Reader glyphs)
    {
        static int WithSign(int flag, int value) => (flag & 1) != 0 ? value : -value;

        if (flag < 10)
        {
            return (0, WithSign(flag, ((flag & 14) << 7) + glyphs.U8()));
        }

        if (flag < 20)
        {
            return (WithSign(flag, (((flag - 10) & 14) << 7) + glyphs.U8()), 0);
        }

        if (flag < 84)
        {
            var b0 = flag - 20;
            var b1 = glyphs.U8();
            return (WithSign(flag, 1 + (b0 & 0x30) + (b1 >> 4)), WithSign(flag >> 1, 1 + ((b0 & 0x0C) << 2) + (b1 & 0x0F)));
        }

        if (flag < 120)
        {
            var b0 = flag - 84;
            var dx = WithSign(flag, 1 + ((b0 / 12) << 8) + glyphs.U8());
            return (dx, WithSign(flag >> 1, 1 + (((b0 % 12) >> 2) << 8) + glyphs.U8()));
        }

        if (flag < 124)
        {
            var b0 = glyphs.U8();
            var b1 = glyphs.U8();
            var b2 = glyphs.U8();
            return (WithSign(flag, (b0 << 4) + (b1 >> 4)), WithSign(flag >> 1, ((b1 & 0x0F) << 8) + b2));
        }

        var x = glyphs.U16();
        return (WithSign(flag, x), WithSign(flag >> 1, glyphs.U16()));
    }

    /// <summary>The hmtx table of the transformed hmtx (5.4): left side bearings left out are the glyphs' xMin.</summary>
    private static byte[] ReconstructHmtx(ReadOnlySpan<byte> data, short[]? xMins, TableEntry[] entries, byte[] stream, uint origLength)
    {
        var hhea = Array.Find(entries, e => e.Tag == Hhea);
        if (xMins is null || hhea.Tag != Hhea || hhea.Length < 36)
        {
            throw new FontLoadException("The WOFF2 hmtx table is transformed without a transformed glyf table.");
        }

        var numberOfHMetrics = BinaryPrimitives.ReadUInt16BigEndian(stream.AsSpan(hhea.Offset + 34));
        var numGlyphs = xMins.Length;
        if (numberOfHMetrics == 0 || numberOfHMetrics > numGlyphs || origLength != 2 * numGlyphs + 2 * numberOfHMetrics)
        {
            throw new FontLoadException("The WOFF2 hmtx table does not fit the glyph count.");
        }

        var reader = new Reader(data);
        var flags = reader.U8();
        if ((flags & 0xFC) != 0 || (flags & 0x03) == 0)
        {
            throw new FontLoadException("The WOFF2 hmtx transform flags are invalid.");
        }

        var advances = new ushort[numberOfHMetrics];
        for (var i = 0; i < numberOfHMetrics; i++)
        {
            advances[i] = reader.U16();
        }

        var hmtx = new byte[origLength];
        for (var i = 0; i < numberOfHMetrics; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(hmtx.AsSpan(i * 4), advances[i]);
        }

        for (var i = 0; i < numGlyphs; i++)
        {
            var proportional = i < numberOfHMetrics;
            var omitted = (flags & (proportional ? 1 : 2)) != 0;
            var lsb = omitted ? xMins[i] : reader.I16();
            BinaryPrimitives.WriteInt16BigEndian(hmtx.AsSpan(proportional ? i * 4 + 2 : numberOfHMetrics * 4 + (i - numberOfHMetrics) * 2), lsb);
        }

        return hmtx;
    }

    /// <summary>The OpenType file: the table directory sorted by tag, every table padded to four bytes, checksums recomputed.</summary>
    private static byte[] Assemble(uint flavor, List<(uint Tag, byte[] Data)> tables)
    {
        tables.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        var numTables = tables.Count;
        var entrySelector = (ushort)Math.Floor(Math.Log2(numTables));
        var searchRange = (ushort)((1 << entrySelector) * 16);
        var dataStart = 12 + numTables * 16;
        var total = dataStart + tables.Sum(t => (long)Padded(t.Data.Length));
        if (total > WoffDecoder.MaxSfntSize)
        {
            throw new FontLoadException("The decoded WOFF2 font is larger than accepted.");
        }

        var sfnt = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(sfnt, flavor);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(4), (ushort)numTables);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(6), searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(8), entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(10), (ushort)(numTables * 16 - searchRange));
        var position = dataStart;
        var headOffset = -1;
        for (var i = 0; i < numTables; i++)
        {
            var (tag, data) = tables[i];
            if (tag == Head && data.Length >= 12)
            {
                // checkSumAdjustment is 0 while the checksums are computed (OpenType, "head").
                BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 0);
                headOffset = position;
            }

            data.CopyTo(sfnt, position);
            var record = sfnt.AsSpan(12 + i * 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tag);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], Checksum(sfnt.AsSpan(position, Padded(data.Length))));
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)data.Length);
            position += Padded(data.Length);
        }

        if (headOffset >= 0)
        {
            BinaryPrimitives.WriteUInt32BigEndian(sfnt.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(sfnt)));
        }

        return sfnt;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (var i = 0; i + 4 <= data.Length; i += 4)
        {
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data[i..]));
        }

        return sum;
    }

    private static int Padded(int length) => (length + 3) & ~3;

    private readonly record struct TableEntry(uint Tag, bool Transformed, uint OrigLength, uint Length, int Offset);

    /// <summary>A big-endian reader whose every read past the end throws <see cref="FontLoadException"/>.</summary>
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;

        public int Position { get; set; }

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (count < 0 || count > _data.Length - Position)
            {
                throw new FontLoadException("The WOFF2 data is truncated.");
            }

            var bytes = _data.Slice(Position, count);
            Position += count;
            return bytes;
        }

        public readonly ReadOnlySpan<byte> Slice(int start, int length) => _data.Slice(start, length);

        public void Skip(int count) => Bytes(count);

        public byte U8() => Bytes(1)[0];

        public ushort U16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));

        public short I16() => BinaryPrimitives.ReadInt16BigEndian(Bytes(2));

        public uint U32() => BinaryPrimitives.ReadUInt32BigEndian(Bytes(4));

        /// <summary>UIntBase128 (5.3): at most five bytes, no leading zero byte, no overflow of 32 bits.</summary>
        public uint UIntBase128()
        {
            uint value = 0;
            for (var i = 0; i < 5; i++)
            {
                var b = U8();
                if (i == 0 && b == 0x80 || (value & 0xFE000000) != 0)
                {
                    throw new FontLoadException("A WOFF2 UIntBase128 value is malformed.");
                }

                value = (value << 7) | (uint)(b & 0x7F);
                if ((b & 0x80) == 0)
                {
                    return value;
                }
            }

            throw new FontLoadException("A WOFF2 UIntBase128 value is longer than five bytes.");
        }

        /// <summary>255UInt16 (5.6).</summary>
        public int UInt255()
        {
            var code = U8();
            return code switch
            {
                253 => U16(),
                255 => 253 + U8(),
                254 => 253 * 2 + U8(),
                _ => code,
            };
        }
    }

    /// <summary>The growing glyf table, in big-endian.</summary>
    private sealed class GlyfWriter
    {
        private byte[] _buffer = new byte[4096];

        public int Length { get; private set; }

        public void U16(ushort value) => BinaryPrimitives.WriteUInt16BigEndian(Grow(2), value);

        public void I16(int value) => BinaryPrimitives.WriteInt16BigEndian(Grow(2), (short)value);

        public void Bytes(ReadOnlySpan<byte> bytes) => bytes.CopyTo(Grow(bytes.Length));

        public void Pad() => Grow(Padded(Length) - Length).Clear();

        /// <summary>The flags and the x and y coordinates of a simple glyph, as deltas in their shortest form, flags with repeats.</summary>
        public void Points(List<int> xs, List<int> ys, List<bool> onCurve, bool overlap)
        {
            var flags = new byte[xs.Count];
            for (var i = 0; i < xs.Count; i++)
            {
                var dx = xs[i] - (i == 0 ? 0 : xs[i - 1]);
                var dy = ys[i] - (i == 0 ? 0 : ys[i - 1]);
                var flag = (onCurve[i] ? 0x01 : 0) | (i == 0 && overlap ? 0x40 : 0);
                flag |= dx == 0 ? 0x10 : Math.Abs(dx) <= 255 ? 0x02 | (dx > 0 ? 0x10 : 0) : 0;
                flag |= dy == 0 ? 0x20 : Math.Abs(dy) <= 255 ? 0x04 | (dy > 0 ? 0x20 : 0) : 0;
                flags[i] = (byte)flag;
            }

            for (var i = 0; i < flags.Length;)
            {
                var run = 1;
                while (i + run < flags.Length && flags[i + run] == flags[i] && run < 256)
                {
                    run++;
                }

                if (run > 1)
                {
                    Grow(2);
                    _buffer[Length - 2] = (byte)(flags[i] | 0x08);
                    _buffer[Length - 1] = (byte)(run - 1);
                }
                else
                {
                    Grow(1)[0] = flags[i];
                }

                i += run;
            }

            Coordinates(xs, flags, 0x02, 0x10);
            Coordinates(ys, flags, 0x04, 0x20);
        }

        private void Coordinates(List<int> values, byte[] flags, int shortBit, int sameBit)
        {
            for (var i = 0; i < values.Count; i++)
            {
                var delta = values[i] - (i == 0 ? 0 : values[i - 1]);
                if ((flags[i] & shortBit) != 0)
                {
                    Grow(1)[0] = (byte)Math.Abs(delta);
                }
                else if ((flags[i] & sameBit) == 0)
                {
                    I16(delta);
                }
            }
        }

        public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();

        private Span<byte> Grow(int count)
        {
            if (Length + count > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + count));
            }

            var span = _buffer.AsSpan(Length, count);
            Length += count;
            return span;
        }
    }
}
