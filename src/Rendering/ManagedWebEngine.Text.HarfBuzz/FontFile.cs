using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using HarfBuzzSharp;

namespace ManagedWebEngine.Text.HarfBuzz;

/// <summary>
/// A font file opened with HarfBuzz: the pinned bytes, the HarfBuzz face and a font scaled to design units.
/// Reads the family name, weight, slant and metrics from the OpenType tables. Not thread-safe.
/// </summary>
internal sealed class FontFile : IDisposable
{
    private readonly MemoryHandle _pin;
    private readonly Blob _blob;
    private readonly Face _face;
    private readonly Dictionary<string, bool> _features = new(StringComparer.Ordinal);

    public unsafe FontFile(ReadOnlyMemory<byte> data, int collectionIndex)
    {
        if (data.IsEmpty)
        {
            throw new FontLoadException("The font data is empty.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(collectionIndex);
        _pin = data.Pin();
        _blob = new Blob((IntPtr)_pin.Pointer, data.Length, MemoryMode.ReadOnly);
        _face = new Face(_blob, collectionIndex);
        if (_face.GlyphCount == 0)
        {
            Dispose();
            throw new FontLoadException($"The data holds no readable font at collection index {collectionIndex}.");
        }

        UnitsPerEm = _face.UnitsPerEm;
        Font = new Font(_face);
        Font.SetScale(UnitsPerEm, UnitsPerEm);
    }

    public int UnitsPerEm { get; }

    /// <summary>The HarfBuzz font, scaled so that positions come out in design units.</summary>
    public Font Font { get; }

    public bool HasGlyph(int codePoint) => Font.TryGetGlyph((uint)codePoint, out _);

    /// <summary>The typographic family name (name id 16), else the family name (name id 1).</summary>
    public string? ReadFamilyName()
    {
        using var blob = _face.ReferenceTable(Tag.Parse("name"));
        var table = blob.AsSpan();
        return ReadName(table, 16) ?? ReadName(table, 1);
    }

    /// <summary>
    /// usWeightClass, usWidthClass (as a percentage of normal width) and the italic/oblique bits of the OS/2 table;
    /// 400, 100 % and upright without one.
    /// </summary>
    public (int Weight, FontSlant Slant, int Stretch) ReadStyle()
    {
        using var blob = _face.ReferenceTable(Tag.Parse("OS/2"));
        var os2 = blob.AsSpan();
        if (os2.Length < 64)
        {
            return (400, FontSlant.Upright, 100);
        }

        var weight = BinaryPrimitives.ReadUInt16BigEndian(os2[4..]);
        var stretch = BinaryPrimitives.ReadUInt16BigEndian(os2[6..]) switch
        {
            1 => 50, 2 => 63, 3 => 75, 4 => 88, 6 => 113, 7 => 125, 8 => 150, 9 => 200, _ => 100,
        };
        var selection = BinaryPrimitives.ReadUInt16BigEndian(os2[62..]);
        var slant = (selection & 0x200) != 0 ? FontSlant.Oblique : (selection & 0x1) != 0 ? FontSlant.Italic : FontSlant.Upright;
        return (weight is >= 1 and <= 1000 ? weight : 400, slant, stretch);
    }

    /// <summary>True if the GSUB or GPOS feature list of the face has the feature tag (any script).</summary>
    public bool HasFeature(string tag)
    {
        if (!_features.TryGetValue(tag, out var has))
        {
            has = FeatureListHas("GSUB", tag) || FeatureListHas("GPOS", tag);
            _features[tag] = has;
        }

        return has;
    }

    private bool FeatureListHas(string table, string tag)
    {
        using var blob = _face.ReferenceTable(Tag.Parse(table));
        var data = blob.AsSpan();
        if (data.Length < 10)
        {
            return false;
        }

        var list = BinaryPrimitives.ReadUInt16BigEndian(data[6..]);
        if (list + 2 > data.Length)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(data[list..]);
        Span<byte> wanted = stackalloc byte[4];
        Encoding.ASCII.GetBytes(tag.AsSpan(0, Math.Min(4, tag.Length)), wanted);
        for (var i = 0; i < count; i++)
        {
            var record = list + 2 + i * 6;
            if (record + 6 > data.Length)
            {
                break;
            }

            if (data.Slice(record, 4).SequenceEqual(wanted))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The metrics in design units. Ascent and descent are positive distances from the baseline (hhea, or the OS/2 typo
    /// values when the font asks for them); the underline offset keeps the sign of the post table (negative is below).
    /// </summary>
    public FontMetrics ReadDesignMetrics()
    {
        using var hheaBlob = _face.ReferenceTable(Tag.Parse("hhea"));
        using var os2Blob = _face.ReferenceTable(Tag.Parse("OS/2"));
        using var postBlob = _face.ReferenceTable(Tag.Parse("post"));
        var hhea = hheaBlob.AsSpan();
        var os2 = os2Blob.AsSpan();
        var post = postBlob.AsSpan();

        float ascent = 0, descent = 0, lineGap = 0;
        if (hhea.Length >= 10)
        {
            ascent = BinaryPrimitives.ReadInt16BigEndian(hhea[4..]);
            descent = -BinaryPrimitives.ReadInt16BigEndian(hhea[6..]);
            lineGap = BinaryPrimitives.ReadInt16BigEndian(hhea[8..]);
        }

        float xHeight = 0, capHeight = 0;
        if (os2.Length >= 78)
        {
            const int useTypoMetrics = 0x80;
            if ((BinaryPrimitives.ReadUInt16BigEndian(os2[62..]) & useTypoMetrics) != 0 || hhea.Length < 10)
            {
                ascent = BinaryPrimitives.ReadInt16BigEndian(os2[68..]);
                descent = -BinaryPrimitives.ReadInt16BigEndian(os2[70..]);
                lineGap = BinaryPrimitives.ReadInt16BigEndian(os2[72..]);
            }

            // sxHeight and sCapHeight exist from OS/2 version 2 on.
            if (BinaryPrimitives.ReadUInt16BigEndian(os2) >= 2 && os2.Length >= 90)
            {
                xHeight = BinaryPrimitives.ReadInt16BigEndian(os2[86..]);
                capHeight = BinaryPrimitives.ReadInt16BigEndian(os2[88..]);
            }
        }

        float underlineOffset = -UnitsPerEm / 10f, underlineThickness = UnitsPerEm / 20f;
        if (post.Length >= 12)
        {
            underlineOffset = BinaryPrimitives.ReadInt16BigEndian(post[8..]);
            underlineThickness = BinaryPrimitives.ReadInt16BigEndian(post[10..]);
        }

        if (xHeight == 0)
        {
            xHeight = GlyphTop('x') ?? UnitsPerEm / 2f;
        }

        if (capHeight == 0)
        {
            capHeight = GlyphTop('H') ?? ascent;
        }

        return new FontMetrics(ascent, descent, lineGap, xHeight, capHeight, underlineOffset, underlineThickness);
    }

    public void Dispose()
    {
        Font?.Dispose();
        _face.Dispose();
        _blob.Dispose();
        _pin.Dispose();
    }

    private float? GlyphTop(char c) =>
        Font.TryGetGlyph(c, out var glyph) && Font.TryGetGlyphExtents(glyph, out var extents) ? extents.YBearing : null;

    private static string? ReadName(ReadOnlySpan<byte> table, int nameId)
    {
        if (table.Length < 6)
        {
            return null;
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(table[2..]);
        var storage = BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
        string? fallback = null;
        for (var i = 0; i < count; i++)
        {
            var record = 6 + i * 12;
            if (record + 12 > table.Length)
            {
                break;
            }

            var platform = BinaryPrimitives.ReadUInt16BigEndian(table[record..]);
            var encoding = BinaryPrimitives.ReadUInt16BigEndian(table[(record + 2)..]);
            var language = BinaryPrimitives.ReadUInt16BigEndian(table[(record + 4)..]);
            var id = BinaryPrimitives.ReadUInt16BigEndian(table[(record + 6)..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(table[(record + 8)..]);
            var offset = storage + BinaryPrimitives.ReadUInt16BigEndian(table[(record + 10)..]);
            if (id != nameId || offset + length > table.Length)
            {
                continue;
            }

            var bytes = table.Slice(offset, length);
            if (platform == 3 && encoding is 1 or 10)
            {
                var name = Encoding.BigEndianUnicode.GetString(bytes);
                const int englishUnitedStates = 0x409;
                if (language == englishUnitedStates)
                {
                    return name;
                }

                fallback ??= name;
            }
            else if (platform == 1 && encoding == 0)
            {
                fallback ??= Encoding.Latin1.GetString(bytes);
            }
        }

        return fallback;
    }
}
