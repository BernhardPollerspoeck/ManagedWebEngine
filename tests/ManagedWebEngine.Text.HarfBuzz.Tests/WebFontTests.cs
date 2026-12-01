using System.Buffers.Binary;
using System.IO.Compression;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>Page web fonts: precedence over embedded fonts, the CSS matching algorithm, unicode-range, WOFF 1.0, broken files.</summary>
public sealed class WebFontTests : IDisposable
{
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly IPageFontSystem _page;

    public WebFontTests() => _page = _fonts.CreatePageFonts();

    private ReadOnlyMemory<byte> Regular => _fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright)).Data;

    private ReadOnlyMemory<byte> Bold => _fonts.Match(new FontQuery(["sans-serif"], 700, FontSlant.Upright)).Data;

    private ReadOnlyMemory<byte> Mono => _fonts.Match(new FontQuery(["monospace"], 400, FontSlant.Upright)).Data;

    private static FontQuery Query(string family, int weight = 400, FontSlant slant = FontSlant.Upright) => new([family, "sans-serif"], weight, slant);

    [Fact]
    public void A_web_font_takes_precedence_over_the_embedded_font_of_the_same_family_on_its_page_only()
    {
        var web = _page.AddWebFont(Mono, new WebFontDescriptor(HarfBuzzFontSystem.DefaultFamily));
        var embedded = _fonts.Match(Query(HarfBuzzFontSystem.DefaultFamily));

        Assert.Same(web, _page.Match(Query(HarfBuzzFontSystem.DefaultFamily)));
        Assert.NotEqual(web.Id, embedded.Id);
        Assert.NotEqual(web.Id, _fonts.CreatePageFonts().Match(Query(HarfBuzzFontSystem.DefaultFamily)).Id);
        Assert.Same(web, _fonts.Get(web.Id));
    }

    [Fact]
    public void A_family_without_web_fonts_goes_to_the_shared_font_system()
    {
        _page.AddWebFont(Mono, new WebFontDescriptor("Web"));

        Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, _page.Match(new FontQuery(["monospace"], 400, FontSlant.Upright)).FamilyName);
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.Match(Query("No Such Font")).FamilyName);
    }

    [Fact]
    public void The_family_list_is_walked_in_order_and_a_web_font_after_an_available_family_is_not_used()
    {
        var web = _page.AddWebFont(Regular, new WebFontDescriptor("Web"));
        var listed = new FontQuery(["No Such Font", "monospace", "Web"], 400, FontSlant.Upright);

        Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, _page.Match(listed).FamilyName);
        Assert.Equal(HarfBuzzFontSystem.MonospaceFamily, _page.MatchForCodePoint('a', listed, null)!.FamilyName);
        Assert.Same(web, _page.Match(new FontQuery(["No Such Font", "Web", "monospace"], 400, FontSlant.Upright)));
    }

    [Theory]
    [InlineData(400, 300)]
    [InlineData(500, 300)]
    [InlineData(550, 600)]
    [InlineData(700, 600)]
    [InlineData(250, 300)]
    [InlineData(100, 300)]
    public void The_closest_weight_follows_the_css_font_matching_algorithm(int weight, int expected)
    {
        _page.AddWebFont(Regular, new WebFontDescriptor("W") { MinWeight = 300, MaxWeight = 300 });
        _page.AddWebFont(Bold, new WebFontDescriptor("W") { MinWeight = 600, MaxWeight = 600 });

        Assert.Equal(expected, _page.Match(Query("W", weight)).Weight);
    }

    [Fact]
    public void A_weight_inside_a_face_range_matches_that_face()
    {
        _page.AddWebFont(Bold, new WebFontDescriptor("W") { MinWeight = 600, MaxWeight = 600 });
        var variable = _page.AddWebFont(Regular, new WebFontDescriptor("W") { MinWeight = 100, MaxWeight = 900 });

        Assert.Same(variable, _page.Match(Query("W", 650)));
    }

    [Theory]
    [InlineData(FontSlant.Italic, FontSlant.Oblique)]
    [InlineData(FontSlant.Oblique, FontSlant.Oblique)]
    [InlineData(FontSlant.Upright, FontSlant.Upright)]
    public void Italic_falls_back_to_oblique_before_upright(FontSlant wanted, FontSlant expected)
    {
        _page.AddWebFont(Regular, new WebFontDescriptor("S"));
        _page.AddWebFont(Bold, new WebFontDescriptor("S") { Slant = FontSlant.Oblique });

        Assert.Equal(expected, _page.Match(Query("S", slant: wanted)).Slant);
    }

    [Fact]
    public void Oblique_falls_back_to_italic_and_style_wins_over_weight()
    {
        _page.AddWebFont(Regular, new WebFontDescriptor("S"));
        var italic = _page.AddWebFont(Bold, new WebFontDescriptor("S") { Slant = FontSlant.Italic, MinWeight = 700, MaxWeight = 700 });

        Assert.Same(italic, _page.Match(Query("S", 400, FontSlant.Oblique)));
    }

    [Fact]
    public void Unicode_range_splits_a_text_into_two_faces()
    {
        var digits = _page.AddWebFont(Mono, new WebFontDescriptor("Split") { UnicodeRanges = [new CodePointRange(0x30, 0x39)] });
        var letters = _page.AddWebFont(Regular, new WebFontDescriptor("Split") { UnicodeRanges = [new CodePointRange(0x41, 0x5A), new CodePointRange(0x61, 0x7A)] });
        using var shaper = new HarfBuzzTextShaper(_page);

        var shaped = shaper.Shape("123abc", new ShapeOptions(Query("Split"), 16, TextDirection.Ltr));

        Assert.Equal([(digits.Id, 0, 3), (letters.Id, 3, 3)], shaped.Runs.Select(run => (run.Font, run.TextStart, run.TextLength)));
    }

    [Fact]
    public void A_code_point_outside_every_unicode_range_goes_to_the_next_family()
    {
        var digits = _page.AddWebFont(Mono, new WebFontDescriptor("Digits") { UnicodeRanges = [new CodePointRange(0x30, 0x39)] });

        Assert.Same(digits, _page.MatchForCodePoint('7', Query("Digits"), null));
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.MatchForCodePoint('x', Query("Digits"), null)!.FamilyName);
    }

    [Fact]
    public void A_woff_file_is_decoded_to_the_same_font()
    {
        var ttf = _page.AddWebFont(Regular, new WebFontDescriptor("Ttf"));
        var woff = _page.AddWebFont(ToWoff(Regular.ToArray()), new WebFontDescriptor("Woff"));
        using var shaper = new HarfBuzzTextShaper(_page);

        Assert.Equal(ttf.UnitsPerEm, woff.UnitsPerEm);
        Assert.Equal(ttf.GetMetrics(16), woff.GetMetrics(16));
        Assert.Equal(
            shaper.Shape("Hello web fonts", new ShapeOptions(Query("Ttf"), 16, TextDirection.Ltr)).Runs[0].GlyphIds,
            shaper.Shape("Hello web fonts", new ShapeOptions(Query("Woff"), 16, TextDirection.Ltr)).Runs[0].GlyphIds);
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _fonts.Load(ToWoff(Regular.ToArray())).FamilyName);
    }

    [Fact]
    public void A_broken_font_file_throws_and_the_family_keeps_its_fallback()
    {
        var garbage = new byte[] { 0, 1, 0, 0, 9, 9, 9, 9, 9, 9, 9, 9 };
        var truncatedWoff = ToWoff(Regular.ToArray())[..60];

        Assert.Throws<FontLoadException>(() => _page.AddWebFont(garbage, new WebFontDescriptor("Broken")));
        Assert.Throws<FontLoadException>(() => _page.AddWebFont(truncatedWoff, new WebFontDescriptor("Broken")));
        Assert.Throws<FontLoadException>(() => _page.AddWebFont("wOF2...."u8.ToArray(), new WebFontDescriptor("Broken")));
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.Match(Query("Broken")).FamilyName);
    }

    [Theory]
    [InlineData(0x7FFFFFFFu)]
    [InlineData(0xFFFFFFF0u)]
    [InlineData(0x01000000u)]
    public void A_woff_that_claims_a_huge_table_throws_a_font_load_exception(uint origLength)
    {
        var woff = ToWoff(Regular.ToArray());
        var firstCompressed = Enumerable.Range(0, BinaryPrimitives.ReadUInt16BigEndian(woff.AsSpan(12)))
            .Select(i => HeaderLength + i * 20)
            .First(entry => BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(entry + 8)) < BinaryPrimitives.ReadUInt32BigEndian(woff.AsSpan(entry + 12)));
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(firstCompressed + 12), origLength);

        Assert.Throws<FontLoadException>(() => _page.AddWebFont(woff, new WebFontDescriptor("Huge")));

        // A totalSfntSize above the limit is refused before any table is read.
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(16), 0xFFFFFFFFu);
        Assert.Throws<FontLoadException>(() => _page.AddWebFont(woff, new WebFontDescriptor("Huge")));
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.Match(Query("Huge")).FamilyName);
    }

    [Fact]
    public void Clear_forgets_the_web_fonts_of_the_page()
    {
        var web = _page.AddWebFont(Mono, new WebFontDescriptor("Web"));

        _page.Clear();

        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _page.Match(Query("Web")).FamilyName);
        Assert.Throws<ArgumentOutOfRangeException>(() => _fonts.Get(web.Id));
    }

    public void Dispose()
    {
        _page.Dispose();
        _fonts.Dispose();
    }

    private const int HeaderLength = 44;

    /// <summary>A WOFF 1.0 file of an OpenType file: every table compressed with zlib where that makes it smaller.</summary>
    private static byte[] ToWoff(byte[] sfnt)
    {
        var numTables = BinaryPrimitives.ReadUInt16BigEndian(sfnt.AsSpan(4));
        var tables = new List<(uint Tag, uint Checksum, int Length, byte[] Stored)>();
        for (var i = 0; i < numTables; i++)
        {
            var record = sfnt.AsSpan(12 + i * 16);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]);
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(record[12..]);
            var table = sfnt.AsSpan(offset, length).ToArray();
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(table);
            }

            var stored = compressed.Length < length ? compressed.ToArray() : table;
            tables.Add((BinaryPrimitives.ReadUInt32BigEndian(record), BinaryPrimitives.ReadUInt32BigEndian(record[4..]), length, stored));
        }

        var position = HeaderLength + numTables * 20;
        var woff = new byte[position + tables.Sum(t => (t.Stored.Length + 3) & ~3)];
        BinaryPrimitives.WriteUInt32BigEndian(woff, 0x774F4646);
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(4), BinaryPrimitives.ReadUInt32BigEndian(sfnt));
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(8), (uint)woff.Length);
        BinaryPrimitives.WriteUInt16BigEndian(woff.AsSpan(12), numTables);
        BinaryPrimitives.WriteUInt32BigEndian(woff.AsSpan(16), (uint)sfnt.Length);
        BinaryPrimitives.WriteUInt16BigEndian(woff.AsSpan(20), 1);
        for (var i = 0; i < tables.Count; i++)
        {
            var entry = woff.AsSpan(HeaderLength + i * 20);
            BinaryPrimitives.WriteUInt32BigEndian(entry, tables[i].Tag);
            BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)tables[i].Stored.Length);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..], (uint)tables[i].Length);
            BinaryPrimitives.WriteUInt32BigEndian(entry[16..], tables[i].Checksum);
            tables[i].Stored.CopyTo(woff, position);
            position += (tables[i].Stored.Length + 3) & ~3;
        }

        return woff;
    }
}
