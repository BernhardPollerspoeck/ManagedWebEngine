using System.Buffers.Binary;
using System.IO.Compression;
using SkiaSharp;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>WOFF2 web fonts: transformed glyf, loca and hmtx rebuilt to the font they came from; broken files fail cleanly.</summary>
public sealed class Woff2Tests : IDisposable
{
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly IPageFontSystem _page;

    public Woff2Tests() => _page = _fonts.CreatePageFonts();

    private static byte[] Fixture(string file) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", file));

    private byte[] NotoSans => _fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright)).Data.ToArray();

    public static TheoryData<string> Fonts => ["LiberationMono-Regular", "NotoSans-Regular"];

    [Theory]
    [MemberData(nameof(Fonts))]
    public void A_woff2_with_transformed_glyf_and_loca_decodes_to_the_outlines_and_advances_of_its_ttf(string font)
    {
        // Liberation Mono: the committed fixture of the reference page; Noto Sans: encoded here.
        var (ttf, woff2) = font == "NotoSans-Regular"
            ? (NotoSans, Woff2Encoder.Encode(NotoSans))
            : (Fixture("LiberationMono-Regular.ttf"), Fixture("LiberationMono-Regular.woff2"));

        var sfnt = Woff2Decoder.Decode(woff2);

        Assert.Equal(0, TransformVersion(woff2, "glyf"));
        Assert.Equal(0, TransformVersion(woff2, "loca"));
        Assert.Equal(1, TransformVersion(woff2, "hmtx"));
        using var original = SKTypeface.FromData(SKData.CreateCopy(ttf));
        using var decoded = SKTypeface.FromData(SKData.CreateCopy(sfnt));
        Assert.NotNull(decoded);
        Assert.Equal(original.GlyphCount, decoded.GlyphCount);
        using var originalFont = new SKFont(original, 1000);
        using var decodedFont = new SKFont(decoded, 1000);
        var glyphs = Enumerable.Range(0, original.GlyphCount).Select(id => (ushort)id).ToArray();
        Assert.Equal(originalFont.GetGlyphWidths(glyphs), decodedFont.GetGlyphWidths(glyphs));
        foreach (var glyph in glyphs)
        {
            using var expected = originalFont.GetGlyphPath(glyph);
            using var actual = decodedFont.GetGlyphPath(glyph);
            Assert.Equal(expected.Points, actual.Points);
            Assert.Equal(expected.Bounds, actual.Bounds);
        }

        // Every other table comes back as it was, head up to its checkSumAdjustment; glyf, loca and hmtx keep their
        // lengths and hmtx its bytes, and the file's checksum is that of a valid font.
        var expectedTables = Woff2Encoder.Tables(ttf).ToDictionary(t => t.Tag, t => t.Data);
        var actualTables = Woff2Encoder.Tables(sfnt).ToDictionary(t => t.Tag, t => t.Data);
        Assert.Equal(expectedTables.Keys.Order(), actualTables.Keys.Order());
        foreach (var (tag, data) in expectedTables)
        {
            if (tag == Woff2Encoder.Tag("head"))
            {
                Assert.Equal(data[..8], actualTables[tag][..8]);
                Assert.Equal(data[12..], actualTables[tag][12..]);
            }
            else if (tag != Woff2Encoder.Tag("glyf") && tag != Woff2Encoder.Tag("loca"))
            {
                Assert.Equal(data, actualTables[tag]);
            }
        }

        Assert.Equal(expectedTables[Woff2Encoder.Tag("loca")].Length, actualTables[Woff2Encoder.Tag("loca")].Length);
        var longLoca = BinaryPrimitives.ReadInt16BigEndian(expectedTables[Woff2Encoder.Tag("head")].AsSpan(50)) == 1;
        foreach (var glyph in glyphs)
        {
            Assert.Equal(Glyph(expectedTables, glyph, longLoca), Glyph(actualTables, glyph, longLoca));
        }
        Assert.Equal(0xB1B0AFBAu, Checksum(sfnt));
    }

    [Fact]
    public void A_woff2_font_loads_as_a_web_font_and_shapes_like_its_ttf()
    {
        var ttf = _page.AddWebFont(Fixture("LiberationMono-Regular.ttf"), new WebFontDescriptor("Ttf"));
        var woff2 = _page.AddWebFont(Fixture("LiberationMono-Regular.woff2"), new WebFontDescriptor("Woff2"));
        using var shaper = new HarfBuzzTextShaper(_page);

        var expected = shaper.Shape("Hello web fonts", new ShapeOptions(new FontQuery(["Ttf"], 400, FontSlant.Upright), 16, TextDirection.Ltr));
        var actual = shaper.Shape("Hello web fonts", new ShapeOptions(new FontQuery(["Woff2"], 400, FontSlant.Upright), 16, TextDirection.Ltr));

        Assert.Equal(ttf.GetMetrics(16), woff2.GetMetrics(16));
        Assert.Equal(expected.Runs[0].GlyphIds, actual.Runs[0].GlyphIds);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal("Liberation Mono", _fonts.Load(Fixture("LiberationMono-Regular.woff2")).FamilyName);
    }

    [Fact]
    public void The_icon_font_maps_private_use_code_points_to_its_symbols()
    {
        var icons = _page.AddWebFont(Fixture("LiberationMono-Icons.woff2"), new WebFontDescriptor("Icons") { UnicodeRanges = [new CodePointRange(0xE000, 0xE0FF)] });

        Assert.Same(icons, _page.MatchForCodePoint(0xE000, new FontQuery(["Icons", "sans-serif"], 400, FontSlant.Upright), null));
        using var font = new SKFont(SKTypeface.FromData(SKData.CreateCopy(Woff2Decoder.Decode(Fixture("LiberationMono-Icons.woff2")))), 1000);
        using var source = new SKFont(SKTypeface.FromData(SKData.CreateCopy(Fixture("LiberationMono-Regular.ttf"))), 1000);
        using var heart = font.GetGlyphPath(font.GetGlyph(0xE000));
        using var expected = source.GetGlyphPath(source.GetGlyph(0x2665));
        Assert.NotEmpty(heart.Points);
        Assert.Equal(expected.Points, heart.Points);
    }

    [Fact]
    public void A_woff2_of_another_encoder_decodes()
    {
        // IcTestFullWidth.woff2 of the WPT suite: U+6C34 is one em wide.
        var face = _page.AddWebFont(Fixture("IcTestFullWidth.woff2"), new WebFontDescriptor("Ic"));
        using var typeface = SKTypeface.FromData(SKData.CreateCopy(Woff2Decoder.Decode(Fixture("IcTestFullWidth.woff2"))));
        using var font = new SKFont(typeface, face.UnitsPerEm);

        Assert.Equal(0, TransformVersion(Fixture("IcTestFullWidth.woff2"), "glyf"));
        Assert.NotEqual(0, font.GetGlyph(0x6C34));
        Assert.Equal(face.UnitsPerEm, font.GetGlyphWidths([font.GetGlyph(0x6C34)])[0]);
    }

    [Fact]
    public void Truncated_data_throws_a_font_load_exception_and_the_family_keeps_its_fallback()
    {
        var woff2 = Fixture("LiberationMono-Regular.woff2");

        foreach (var length in new[] { 4, 47, 48, 60, Woff2Encoder.CompressedDataOffset(woff2) + 100, woff2.Length / 2, woff2.Length - 8 })
        {
            Assert.Throws<FontLoadException>(() => _page.AddWebFont(woff2[..length], new WebFontDescriptor("Broken")));
        }

        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.Match(new FontQuery(["Broken", "sans-serif"], 400, FontSlant.Upright)).FamilyName);
    }

    [Fact]
    public void A_wrong_signature_throws_a_font_load_exception()
    {
        var woff2 = Fixture("LiberationMono-Regular.woff2");
        woff2[3] = (byte)'3';

        Assert.Throws<FontLoadException>(() => Woff2Decoder.Decode(woff2));
        Assert.Throws<FontLoadException>(() => _page.AddWebFont(woff2, new WebFontDescriptor("Broken")));
    }

    [Fact]
    public void A_wrong_brotli_stream_throws_a_font_load_exception()
    {
        var woff2 = Fixture("LiberationMono-Regular.woff2");
        var offset = Woff2Encoder.CompressedDataOffset(woff2);

        // Bytes that are no Brotli stream at all.
        var garbage = woff2.ToArray();
        garbage.AsSpan(offset, 64).Fill(0xFF);
        Assert.Throws<FontLoadException>(() => Woff2Decoder.Decode(garbage));

        // A valid Brotli stream of other data, shorter than the tables.
        var other = new byte[1024];
        Assert.True(BrotliEncoder.TryCompress(new byte[4096], other, out var length));
        var shorter = woff2[..offset].Concat(other[..length]).ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(shorter.AsSpan(20), (uint)length);
        Assert.Throws<FontLoadException>(() => Woff2Decoder.Decode(shorter));
        Assert.Throws<FontLoadException>(() => _page.AddWebFont(shorter, new WebFontDescriptor("Broken")));
    }

    [Fact]
    public void A_woff2_font_collection_is_rejected_with_a_clear_message()
    {
        var woff2 = Fixture("IcTestFullWidth.woff2");
        BinaryPrimitives.WriteUInt32BigEndian(woff2.AsSpan(4), 0x74746366); // "ttcf"

        Assert.Contains("collections", Assert.Throws<FontLoadException>(() => Woff2Decoder.Decode(woff2)).Message);
    }

    [Fact]
    public void Damaged_bytes_anywhere_decode_or_throw_a_font_load_exception_never_anything_else()
    {
        var original = Fixture("IcTestFullWidth.woff2");
        var random = new Random(1289);
        for (var i = 0; i < 2000; i++)
        {
            var damaged = original.ToArray();
            for (var flips = random.Next(1, 4); flips > 0; flips--)
            {
                damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                Woff2Decoder.Decode(damaged);
            }
            catch (FontLoadException)
            {
            }
        }
    }

    public void Dispose()
    {
        _page.Dispose();
        _fonts.Dispose();
    }

    /// <summary>The transform version of a table in the WOFF2 directory, or -1 without the table.</summary>
    private static int TransformVersion(byte[] woff2, string table)
    {
        var position = 48;
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(woff2.AsSpan(12)); i++)
        {
            var flags = woff2[position++];
            position += (flags & 0x3F) == 0x3F ? 4 : 0;
            var known = (flags & 0x3F) switch { 10 => "glyf", 11 => "loca", 3 => "hmtx", _ => null };
            if (known == table)
            {
                return flags >> 6;
            }

            var transformed = known is "glyf" or "loca" ? flags >> 6 != 3 : flags >> 6 != 0;
            for (var values = transformed ? 2 : 1; values > 0; values--)
            {
                while ((woff2[position++] & 0x80) != 0)
                {
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// One glyph of a glyf table as text: a composite glyph's bytes as they are (without padding); a simple glyph's
    /// contour count, bounding box, contour ends, instructions and points (on-curve and absolute coordinates), so two
    /// encodings of the same flags and coordinates compare equal.
    /// </summary>
    private static string Glyph(Dictionary<uint, byte[]> tables, int glyph, bool longLoca)
    {
        var loca = tables[Woff2Encoder.Tag("loca")];
        int Offset(int g) => longLoca ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.AsSpan(g * 4)) : BinaryPrimitives.ReadUInt16BigEndian(loca.AsSpan(g * 2)) * 2;
        var data = tables[Woff2Encoder.Tag("glyf")].AsSpan(Offset(glyph), Offset(glyph + 1) - Offset(glyph));
        if (data.IsEmpty)
        {
            return "empty";
        }

        var contours = BinaryPrimitives.ReadInt16BigEndian(data);
        if (contours < 0)
        {
            return Convert.ToHexString(data.TrimEnd((byte)0));
        }

        var points = contours == 0 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(data[(10 + contours * 2 - 2)..]) + 1;
        var instructionLength = BinaryPrimitives.ReadUInt16BigEndian(data[(10 + contours * 2)..]);
        var position = 12 + contours * 2 + instructionLength;
        var flags = new byte[points];
        for (var i = 0; i < points;)
        {
            var flag = data[position++];
            flags[i++] = flag;
            for (var repeat = (flag & 0x08) != 0 ? data[position++] : 0; repeat > 0; repeat--)
            {
                flags[i++] = flag;
            }
        }

        var coordinates = new int[2][];
        for (var axis = 0; axis < 2; axis++)
        {
            coordinates[axis] = new int[points];
            var (shortBit, sameBit) = axis == 0 ? (0x02, 0x10) : (0x04, 0x20);
            for (int i = 0, value = 0; i < points; i++)
            {
                if ((flags[i] & shortBit) != 0)
                {
                    value += (flags[i] & sameBit) != 0 ? data[position] : -data[position];
                    position++;
                }
                else if ((flags[i] & sameBit) == 0)
                {
                    value += BinaryPrimitives.ReadInt16BigEndian(data[position..]);
                    position += 2;
                }

                coordinates[axis][i] = value;
            }
        }

        var pointList = Enumerable.Range(0, points).Select(i => $"{flags[i] & 1}:{coordinates[0][i]},{coordinates[1][i]}");
        return $"{Convert.ToHexString(data[..(12 + contours * 2 + instructionLength)])} {string.Join(' ', pointList)}";
    }

    private static uint Checksum(byte[] data)
    {
        uint sum = 0;
        for (var i = 0; i + 4 <= data.Length; i += 4)
        {
            sum = unchecked(sum + BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(i)));
        }

        return sum;
    }
}
