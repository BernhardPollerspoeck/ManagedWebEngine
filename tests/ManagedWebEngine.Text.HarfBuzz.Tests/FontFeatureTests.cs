using System.Buffers.Binary;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.HarfBuzz;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>OpenType features, synthetic small caps, synthesis flags and font-stretch matching, embedded fonts only.</summary>
public sealed class FontFeatureTests : IDisposable
{
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly HarfBuzzTextShaper _shaper;

    public FontFeatureTests()
    {
        _shaper = new HarfBuzzTextShaper(_fonts);
    }

    private static ShapeOptions Options(string family = "sans-serif", int weight = 400, FontSlant slant = FontSlant.Upright,
        params FontFeature[] features) =>
        new(new FontQuery([family], weight, slant), 16, TextDirection.Ltr) { Features = features };

    [Fact]
    public void Liga_off_keeps_one_glyph_per_character()
    {
        var on = Assert.Single(_shaper.Shape("fit", Options()).Runs);
        var off = Assert.Single(_shaper.Shape("fit", Options(features: new FontFeature("liga", 0))).Runs);

        Assert.Equal(2, on.GlyphIds.Length);
        Assert.Equal(3, off.GlyphIds.Length);
    }

    [Fact]
    public void Tnum_gives_equal_advances_and_pnum_does_not()
    {
        const string digits = "0123456789";
        var tabular = Assert.Single(_shaper.Shape(digits, Options(features: new FontFeature("tnum", 1))).Runs);
        var proportional = Assert.Single(_shaper.Shape(digits, Options(features: new FontFeature("pnum", 1))).Runs);

        Assert.All(tabular.Advances, advance => Assert.Equal(tabular.Advances[0], advance, 3));
        Assert.Contains(proportional.Advances, advance => MathF.Abs(advance - proportional.Advances[0]) > 0.01f);
    }

    [Fact]
    public void Kerning_off_changes_the_width_of_a_kerned_pair()
    {
        var kerned = _shaper.Shape("AVAV", Options()).Width;
        var unkerned = _shaper.Shape("AVAV", Options(features: new FontFeature("kern", 0))).Width;

        Assert.True(unkerned > kerned + 0.5f, $"kerned {kerned}, unkerned {unkerned}");
    }

    [Fact]
    public void Real_small_caps_come_from_the_smcp_feature_at_full_size()
    {
        using (var file = FileOf("sans-serif"))
        {
            Assert.True(file.HasFeature("smcp"));
        }

        var plain = Assert.Single(_shaper.Shape("ab", Options()).Runs);
        var capitals = Assert.Single(_shaper.Shape("AB", Options()).Runs);
        var small = Assert.Single(_shaper.Shape("ab", Options(features: new FontFeature("smcp", 1))).Runs);

        Assert.Equal(16, small.SizePx);
        Assert.NotEqual(plain.GlyphIds, small.GlyphIds);
        Assert.NotEqual(capitals.GlyphIds, small.GlyphIds);
    }

    [Fact]
    public void Synthetic_small_caps_shape_lowercase_as_smaller_capitals_where_the_face_has_no_smcp()
    {
        using var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
        var face = fonts.Load(WithoutSmallCaps(EmbeddedFont("NotoSansMono-Regular.ttf")));
        using var file = new FontFile(face.Data, face.CollectionIndex);
        Assert.False(file.HasFeature("smcp"));
        using var shaper = new HarfBuzzTextShaper(fonts);
        var family = face.FamilyName;
        var capitals = Assert.Single(shaper.Shape("B", Options(family)).Runs);

        var shaped = shaper.Shape("Ab c", Options(family, features: new FontFeature("smcp", 1)));

        Assert.Equal(2, shaped.Runs.Count);
        Assert.Equal((0, 1, 16f), (shaped.Runs[0].TextStart, shaped.Runs[0].TextLength, shaped.Runs[0].SizePx));
        var small = shaped.Runs[1];
        Assert.Equal((1, 3), (small.TextStart, small.TextLength));
        Assert.Equal(16 * 0.7f, small.SizePx, 3);
        Assert.Equal(capitals.GlyphIds[0], small.GlyphIds[0]);
        Assert.Equal([1, 2, 3], small.Clusters);
        Assert.Equal(shaped.Width, shaped.Runs.Sum(r => r.Width), 3);
    }

    [Fact]
    public void All_small_caps_also_shrink_the_capitals_where_the_face_has_no_c2sc()
    {
        using var fonts = new HarfBuzzFontSystem(useSystemFonts: false);
        var face = fonts.Load(WithoutSmallCaps(EmbeddedFont("NotoSansMono-Regular.ttf")));
        using var shaper = new HarfBuzzTextShaper(fonts);

        var shaped = shaper.Shape("Ab", Options(face.FamilyName, features: [new FontFeature("c2sc", 1), new FontFeature("smcp", 1)]));

        var run = Assert.Single(shaped.Runs);
        Assert.Equal(face.Id, run.Font);
        Assert.Equal(16 * 0.7f, run.SizePx, 3);
    }

    [Theory]
    [InlineData("sans-serif", 700, FontSlant.Upright, FontSynthesis.None)]
    [InlineData("monospace", 700, FontSlant.Upright, FontSynthesis.Bold)]
    [InlineData("sans-serif", 400, FontSlant.Italic, FontSynthesis.Oblique)]
    [InlineData("monospace", 800, FontSlant.Oblique, FontSynthesis.Bold | FontSynthesis.Oblique)]
    [InlineData("monospace", 400, FontSlant.Upright, FontSynthesis.None)]
    public void Runs_carry_the_synthesis_the_face_needs(string family, int weight, FontSlant slant, FontSynthesis expected)
    {
        var run = Assert.Single(_shaper.Shape("Hello", Options(family, weight, slant)).Runs);

        Assert.Equal(expected, run.Synthesis);
    }

    [Fact]
    public void Font_stretch_picks_the_condensed_face_when_one_is_available()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-stretch-");
        try
        {
            var regular = EmbeddedFont("NotoSans-Regular.ttf");
            var regularPath = Path.Combine(folder.FullName, "regular.ttf");
            var condensedPath = Path.Combine(folder.FullName, "condensed.ttf");
            File.WriteAllBytes(regularPath, regular);
            File.WriteAllBytes(condensedPath, WithWidthClass(regular, 3));
            using var fonts = new HarfBuzzFontSystem(useSystemFonts: false,
                new Dictionary<string, IReadOnlyList<string>> { ["sans-serif"] = [regularPath, condensedPath] });

            Assert.Equal(75, fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright, 75)).Stretch);
            Assert.Equal(75, fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright, 88)).Stretch);
            Assert.Equal(100, fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright)).Stretch);
            Assert.Equal(100, fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright, 125)).Stretch);
            // Stretch outranks weight: a bold condensed query still gets the condensed (regular weight) face.
            Assert.Equal(75, fonts.Match(new FontQuery(["sans-serif"], 700, FontSlant.Upright, 75)).Stretch);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    public void Dispose()
    {
        _shaper.Dispose();
        _fonts.Dispose();
    }

    private FontFile FileOf(string family)
    {
        var face = _fonts.Match(new FontQuery([family], 400, FontSlant.Upright));
        return new FontFile(face.Data, face.CollectionIndex);
    }

    /// <summary>A copy of the font whose smcp and c2sc features are renamed in the GSUB feature list: a face without small caps.</summary>
    private static byte[] WithoutSmallCaps(byte[] font)
    {
        var copy = (byte[])font.Clone();
        var gsub = TableOffset(copy, "GSUB"u8);
        var list = gsub + BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(gsub + 6));
        var count = BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(list));
        for (var i = 0; i < count; i++)
        {
            var tag = copy.AsSpan(list + 2 + i * 6, 4);
            if (tag.SequenceEqual("smcp"u8) || tag.SequenceEqual("c2sc"u8))
            {
                "zzzz"u8.CopyTo(tag);
            }
        }

        return copy;
    }

    private static int TableOffset(byte[] font, ReadOnlySpan<byte> tag)
    {
        var tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var i = 0; i < tables; i++)
        {
            var record = 12 + i * 16;
            if (font.AsSpan(record, 4).SequenceEqual(tag))
            {
                return (int)BinaryPrimitives.ReadUInt32BigEndian(font.AsSpan(record + 8));
            }
        }

        throw new InvalidOperationException("The font lacks the table.");
    }

    private static byte[] EmbeddedFont(string file)
    {
        using var stream = typeof(HarfBuzzFontSystem).Assembly.GetManifestResourceStream($"ManagedWebEngine.Text.HarfBuzz.Fonts.{file}")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>A copy of the font with another usWidthClass in its OS/2 table (3 = condensed).</summary>
    private static byte[] WithWidthClass(byte[] font, ushort widthClass)
    {
        var copy = (byte[])font.Clone();
        BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(TableOffset(copy, "OS/2"u8) + 6), widthClass);
        return copy;
    }
}
