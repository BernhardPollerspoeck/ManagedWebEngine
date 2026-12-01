using System.Buffers.Binary;
using System.IO.Compression;

namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// WOFF 1.0 (W3C, "WOFF File Format 1.0") to an OpenType/TrueType file: the tables are inflated with zlib where they are
/// compressed and written behind a new table directory. Metadata and private data are dropped. WOFF2 is not supported.
/// </summary>
internal static class WoffDecoder
{
    private const uint WoffSignature = 0x774F4646; // "wOFF"
    private const uint Woff2Signature = 0x774F4632; // "wOF2"
    private const int HeaderSize = 44;
    private const int EntrySize = 20;

    /// <summary>The largest decoded font accepted, so a file that claims huge tables cannot exhaust memory.</summary>
    internal const int MaxSfntSize = 64 * 1024 * 1024;

    public static bool IsWoff(ReadOnlySpan<byte> data) => data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) == WoffSignature;

    public static bool IsWoff2(ReadOnlySpan<byte> data) => data.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(data) == Woff2Signature;

    /// <summary>
    /// The OpenType bytes of a WOFF 1.0 file. A malformed file (truncated, tables outside the file, lengths that do not
    /// add up to totalSfntSize, or a decoded size above <see cref="MaxSfntSize"/>) throws <see cref="FontLoadException"/>.
    /// </summary>
    public static byte[] Decode(ReadOnlySpan<byte> woff)
    {
        if (!IsWoff(woff) || woff.Length < HeaderSize)
        {
            throw new FontLoadException("The data is no WOFF 1.0 file.");
        }

        var flavor = BinaryPrimitives.ReadUInt32BigEndian(woff[4..]);
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(woff[12..]);
        if (numTables == 0 || HeaderSize + numTables * EntrySize > woff.Length)
        {
            throw new FontLoadException("The WOFF table directory is truncated.");
        }

        var totalSfntSize = BinaryPrimitives.ReadUInt32BigEndian(woff[16..]);
        if (totalSfntSize > MaxSfntSize)
        {
            throw new FontLoadException($"The WOFF file claims a decoded size of {totalSfntSize} bytes, more than the {MaxSfntSize} accepted.");
        }

        // The decoded file: the table directory and every table padded to four bytes, at most totalSfntSize (WOFF 1.0, 5).
        long decodedSize = 12 + numTables * 16;
        for (var i = 0; i < numTables; i++)
        {
            decodedSize += (BinaryPrimitives.ReadUInt32BigEndian(woff[(HeaderSize + i * EntrySize + 12)..]) + 3L) & ~3L;
        }

        if (decodedSize > totalSfntSize)
        {
            throw new FontLoadException("The WOFF table lengths do not fit totalSfntSize.");
        }

        var tables = new (uint Tag, uint Checksum, byte[] Data)[numTables];
        for (var i = 0; i < numTables; i++)
        {
            var entry = woff.Slice(HeaderSize + i * EntrySize, EntrySize);
            var tag = BinaryPrimitives.ReadUInt32BigEndian(entry);
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            var compLength = BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            var origLength = BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            var checksum = BinaryPrimitives.ReadUInt32BigEndian(entry[16..]);
            if (offset + (ulong)compLength > (ulong)woff.Length || compLength > origLength)
            {
                throw new FontLoadException("A WOFF table lies outside the file.");
            }

            var stored = woff.Slice((int)offset, (int)compLength);
            tables[i] = (tag, checksum, compLength == origLength ? stored.ToArray() : Inflate(stored, (int)origLength));
        }

        // The table directory of the OpenType file (OpenType spec, "Table directory"), tables sorted by tag.
        Array.Sort(tables, (a, b) => a.Tag.CompareTo(b.Tag));
        var entrySelector = (ushort)Math.Floor(Math.Log2(numTables));
        var searchRange = (ushort)((1 << entrySelector) * 16);
        var dataStart = 12 + numTables * 16;
        var total = dataStart + tables.Sum(t => Padded(t.Data.Length));
        var sfnt = new byte[total];
        BinaryPrimitives.WriteUInt32BigEndian(sfnt, flavor);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(4), numTables);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(6), searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(8), entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(sfnt.AsSpan(10), (ushort)(numTables * 16 - searchRange));
        var position = dataStart;
        for (var i = 0; i < numTables; i++)
        {
            var record = sfnt.AsSpan(12 + i * 16);
            BinaryPrimitives.WriteUInt32BigEndian(record, tables[i].Tag);
            BinaryPrimitives.WriteUInt32BigEndian(record[4..], tables[i].Checksum);
            BinaryPrimitives.WriteUInt32BigEndian(record[8..], (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(record[12..], (uint)tables[i].Data.Length);
            tables[i].Data.CopyTo(sfnt, position);
            position += Padded(tables[i].Data.Length);
        }

        return sfnt;
    }

    private static int Padded(int length) => (length + 3) & ~3;

    private static byte[] Inflate(ReadOnlySpan<byte> compressed, int length)
    {
        var result = new byte[length];
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(compressed.ToArray()), CompressionMode.Decompress);
            zlib.ReadExactly(result);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException)
        {
            throw new FontLoadException("A WOFF table cannot be inflated.", ex);
        }

        return result;
    }
}
