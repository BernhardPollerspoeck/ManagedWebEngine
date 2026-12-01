using ManagedWebEngine.Text;
using ManagedWebEngine.Text.HarfBuzz;

namespace ManagedWebEngine.Text.HarfBuzz.Tests;

/// <summary>Shaping with the embedded fonts only (no system fonts), so the expected values come from the font files.</summary>
public sealed class TextShaperTests : IDisposable
{
    private readonly HarfBuzzFontSystem _fonts = new(useSystemFonts: false);
    private readonly HarfBuzzTextShaper _shaper;

    public TextShaperTests()
    {
        _shaper = new HarfBuzzTextShaper(_fonts);
    }

    private static ShapeOptions SansSerif(float size = 16) => new(new FontQuery(["sans-serif"], 400, FontSlant.Upright), size, TextDirection.Ltr);

    [Fact]
    public void Latin_text_is_one_run_with_one_glyph_per_character_and_the_font_advances()
    {
        var shaped = _shaper.Shape("Hello", SansSerif());

        var run = Assert.Single(shaped.Runs);
        Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _fonts.Get(run.Font).FamilyName);
        Assert.Equal([0, 1, 2, 3, 4], run.Clusters);
        // Noto Sans advances in design units (1000 per em): H 741, e 564, l 258, o 605; at 16 px one unit is 0.016 px.
        float[] expected = [741 * 0.016f, 564 * 0.016f, 258 * 0.016f, 258 * 0.016f, 605 * 0.016f];
        Assert.Equal(expected.Length, run.Advances.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], run.Advances[i], 3);
        }

        Assert.Equal(expected.Sum(), run.Width, 3);
        Assert.Equal(run.Width, shaped.Width, 3);
        Assert.Equal(0, run.TextStart);
        Assert.Equal(5, run.TextLength);
    }

    [Fact]
    public void Advances_scale_with_the_size()
    {
        var small = _shaper.Shape("Hello world", SansSerif(10));
        var large = _shaper.Shape("Hello world", SansSerif(20));

        Assert.Equal(small.Width * 2, large.Width, 3);
    }

    [Fact]
    public void Fi_becomes_one_ligature_glyph_for_both_characters()
    {
        var shaped = _shaper.Shape("fit", SansSerif());

        var run = Assert.Single(shaped.Runs);
        // Glyph 734 is the fi ligature of the embedded Noto Sans (the glyph of U+FB01), 602 units wide.
        Assert.Equal(2, run.GlyphIds.Length);
        Assert.Equal(734, run.GlyphIds[0]);
        Assert.Equal([0, 2], run.Clusters);
        Assert.Equal(602 * 0.016f, run.Advances[0], 3);
    }

    [Fact]
    public void Letter_spacing_turns_the_ligature_off_and_adds_after_each_character()
    {
        var plain = _shaper.Shape("fi", SansSerif());
        var spaced = _shaper.Shape("fi", SansSerif() with { LetterSpacing = 2 });

        var run = Assert.Single(spaced.Runs);
        Assert.Equal(2, run.GlyphIds.Length);
        Assert.Equal([0, 1], run.Clusters);
        Assert.Equal((344 + 258) * 0.016f + 4, spaced.Width, 3);
        Assert.NotEqual(plain.Width, spaced.Width);
    }

    [Fact]
    public void Word_spacing_is_added_to_spaces()
    {
        var plain = _shaper.Shape("a b c", SansSerif());
        var spaced = _shaper.Shape("a b c", SansSerif() with { WordSpacing = 3 });

        Assert.Equal(plain.Width + 6, spaced.Width, 3);
    }

    [Fact]
    public void A_character_missing_in_the_primary_font_falls_back_to_a_face_that_has_it()
    {
        // The embedded Noto Sans has no box drawing characters; the embedded Noto Sans Mono has them.
        const string text = "ab\u2500cd";
        var shaped = _shaper.Shape(text, SansSerif());

        Assert.Equal(3, shaped.Runs.Count);
        Assert.Equal([HarfBuzzFontSystem.DefaultFamily, HarfBuzzFontSystem.MonospaceFamily, HarfBuzzFontSystem.DefaultFamily],
            shaped.Runs.Select(r => _fonts.Get(r.Font).FamilyName));
        Assert.Equal([(0, 2), (2, 1), (3, 2)], shaped.Runs.Select(r => (r.TextStart, r.TextLength)));
        var fallback = shaped.Runs[1];
        Assert.Equal(736, fallback.GlyphIds.Single());
        Assert.Equal([2], fallback.Clusters);
        Assert.Equal([3, 4], shaped.Runs[2].Clusters);
        Assert.Equal(shaped.Width, shaped.Runs.Sum(r => r.Width), 3);
    }

    [Fact]
    public void A_character_no_face_has_shapes_as_notdef_of_the_primary_face()
    {
        // The embedded fonts have no CJK ideographs; the ideograph is a run of its own because its script differs.
        var shaped = _shaper.Shape("a\u4E00", SansSerif());

        Assert.Equal(2, shaped.Runs.Count);
        Assert.All(shaped.Runs, run => Assert.Equal(HarfBuzzFontSystem.DefaultFamily, _fonts.Get(run.Font).FamilyName));
        Assert.Equal(0, shaped.Runs[1].GlyphIds.Single());
        Assert.Equal([1], shaped.Runs[1].Clusters);
    }

    [Fact]
    public void A_combining_mark_stays_in_the_run_and_cluster_of_its_base()
    {
        var shaped = _shaper.Shape("e\u0301x", SansSerif());

        var run = Assert.Single(shaped.Runs);
        Assert.Equal(0, run.Clusters[0]);
        Assert.Equal(2, run.Clusters[^1]);
        Assert.All(run.Clusters[..^1], cluster => Assert.Equal(0, cluster));
    }

    [Fact]
    public void Right_to_left_runs_come_out_in_visual_order()
    {
        var shaped = _shaper.Shape("abc", SansSerif());
        var rtl = _shaper.Shape("abc", SansSerif() with { Direction = TextDirection.Rtl });

        Assert.Equal(shaped.Runs[0].GlyphIds.Reverse(), rtl.Runs[0].GlyphIds);
        Assert.Equal([2, 1, 0], rtl.Runs[0].Clusters);
        Assert.Equal(shaped.Width, rtl.Width, 3);
    }

    public void Dispose()
    {
        _shaper.Dispose();
        _fonts.Dispose();
    }
}
