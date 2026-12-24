using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Text;

/// <summary>The contract of <see cref="IFontSystem"/>: what every font system promises, whatever fonts it has.</summary>
public abstract class FontSystemContract
{
    protected abstract IFontSystem CreateFontSystem();

    /// <summary>The bytes of a font file the font system can load.</summary>
    protected abstract byte[] FontFile(IFontSystem fonts);

    /// <param name="families">The family list, separated by "|"; empty for an empty list.</param>
    [Theory]
    [InlineData("sans-serif")]
    [InlineData("serif")]
    [InlineData("monospace")]
    [InlineData("No Such Font")]
    [InlineData("No Such Font|monospace")]
    [InlineData("")]
    public void Match_always_returns_a_face_even_for_unknown_and_generic_families(string families)
    {
        var list = families.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var face = CreateFontSystem().Match(new FontQuery(list, 400, FontSlant.Upright));

        Assert.NotNull(face);
        Assert.True(face.UnitsPerEm > 0);
        Assert.True(face.GetMetrics(16).Ascent > 0);
    }

    [Theory]
    [InlineData(100, FontSlant.Upright)]
    [InlineData(700, FontSlant.Upright)]
    [InlineData(400, FontSlant.Italic)]
    [InlineData(900, FontSlant.Oblique)]
    public void Match_returns_a_face_for_every_weight_and_slant(int weight, FontSlant slant)
    {
        Assert.NotNull(CreateFontSystem().Match(new FontQuery(["sans-serif"], weight, slant)));
    }

    [Fact]
    public void Get_returns_the_face_of_a_matched_id()
    {
        var fonts = CreateFontSystem();
        var face = fonts.Match(new FontQuery(["sans-serif"], 400, FontSlant.Upright));

        Assert.Same(face, fonts.Get(face.Id));
    }

    [Fact]
    public void Match_for_a_code_point_returns_a_face_known_to_get_or_null()
    {
        var fonts = CreateFontSystem();
        var query = new FontQuery(["sans-serif"], 400, FontSlant.Upright);

        var latin = fonts.MatchForCodePoint('a', query, "en");
        Assert.NotNull(latin);
        Assert.Same(latin, fonts.Get(latin.Id));

        // A private use code point: a face or null, never an exception.
        var privateUse = fonts.MatchForCodePoint(0xF0000, query, null);
        if (privateUse is not null)
        {
            Assert.Same(privateUse, fonts.Get(privateUse.Id));
        }
    }

    [Fact]
    public void Load_of_a_broken_font_file_throws_a_font_load_exception()
    {
        var fonts = CreateFontSystem();

        Assert.Throws<FontLoadException>(() => fonts.Load(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }));
    }

    [Fact]
    public void A_web_font_is_matched_by_its_family_on_its_page_and_known_to_get()
    {
        var fonts = CreateFontSystem();
        using var page = fonts.CreatePageFonts();

        var web = page.AddWebFont(FontFile(fonts), new WebFontDescriptor("Page Web Font"));

        Assert.Equal("Page Web Font", web.FamilyName);
        Assert.Same(web, page.Match(new FontQuery(["Page Web Font", "sans-serif"], 400, FontSlant.Upright)));
        Assert.Same(web, page.Get(web.Id));
        using var otherPage = fonts.CreatePageFonts();
        Assert.NotEqual(web.Id, otherPage.Match(new FontQuery(["Page Web Font", "sans-serif"], 400, FontSlant.Upright)).Id);
    }

    [Fact]
    public void A_broken_web_font_throws_a_font_load_exception_and_clear_forgets_web_fonts()
    {
        var fonts = CreateFontSystem();
        using var page = fonts.CreatePageFonts();
        var query = new FontQuery(["Page Web Font", "sans-serif"], 400, FontSlant.Upright);
        var fallback = page.Match(query);

        Assert.Throws<FontLoadException>(() => page.AddWebFont(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, new WebFontDescriptor("Page Web Font")));
        Assert.Equal(fallback.Id, page.Match(query).Id);

        page.AddWebFont(FontFile(fonts), new WebFontDescriptor("Page Web Font"));
        page.Clear();
        Assert.Equal(fallback.Id, page.Match(query).Id);
    }

    [Fact]
    public void The_generation_changes_with_every_added_web_font_and_every_clear()
    {
        var fonts = CreateFontSystem();
        using var page = fonts.CreatePageFonts();
        var start = page.Generation;

        Assert.Throws<FontLoadException>(() => page.AddWebFont(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, new WebFontDescriptor("Page Web Font")));
        Assert.Equal(start, page.Generation);

        page.AddWebFont(FontFile(fonts), new WebFontDescriptor("Page Web Font"));
        var added = page.Generation;
        Assert.NotEqual(start, added);
        page.AddWebFont(FontFile(fonts), new WebFontDescriptor("Second Web Font"));
        Assert.NotEqual(added, page.Generation);
        var beforeClear = page.Generation;
        page.Clear();
        Assert.NotEqual(beforeClear, page.Generation);
    }
}

public sealed class FixedAdvanceFontSystemContract : FontSystemContract
{
    protected override IFontSystem CreateFontSystem() => new TestDoubles.FixedAdvanceFontSystem();

    protected override byte[] FontFile(IFontSystem fonts) => [0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
}

/// <summary>HarfBuzz with the embedded fonts only, so the result does not depend on the installed fonts.</summary>
public sealed class HarfBuzzFontSystemContract : FontSystemContract
{
    protected override IFontSystem CreateFontSystem() => new ManagedWebEngine.Text.HarfBuzz.HarfBuzzFontSystem(useSystemFonts: false);

    protected override byte[] FontFile(IFontSystem fonts) => fonts.Match(new FontQuery(["monospace"], 400, FontSlant.Upright)).Data.ToArray();
}
