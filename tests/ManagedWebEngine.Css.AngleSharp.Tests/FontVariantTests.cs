using ManagedWebEngine.Css;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>font-variant-*, font-feature-settings, font-kerning, font-stretch and the shorthands that set them.</summary>
public sealed class FontVariantTests
{
    [Fact]
    public void Initial_values_are_normal()
    {
        var style = StyledDocument.Declarations("");

        Assert.Equal(FontVariantCaps.Normal, style.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.Normal, style.FontVariantNumeric);
        Assert.Equal(FontVariantLigatures.Normal, style.FontVariantLigatures);
        Assert.Empty(style.FontFeatureSettings);
        Assert.Equal(FontKerning.Auto, style.FontKerning);
        Assert.Equal(100, style.FontStretch);
    }

    [Fact]
    public void Longhands_compute_to_their_values()
    {
        var style = StyledDocument.Declarations(
            "font-variant-caps: all-small-caps; font-variant-numeric: oldstyle-nums tabular-nums slashed-zero; "
            + "font-variant-ligatures: no-common-ligatures discretionary-ligatures; font-kerning: none; font-stretch: 62.5%");

        Assert.Equal(FontVariantCaps.AllSmallCaps, style.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.OldstyleNums | FontVariantNumeric.TabularNums | FontVariantNumeric.SlashedZero, style.FontVariantNumeric);
        Assert.Equal(FontVariantLigatures.NoCommonLigatures | FontVariantLigatures.DiscretionaryLigatures, style.FontVariantLigatures);
        Assert.Equal(FontKerning.None, style.FontKerning);
        Assert.Equal(62.5f, style.FontStretch);
    }

    [Theory]
    [InlineData("ultra-condensed", 50f)]
    [InlineData("condensed", 75f)]
    [InlineData("semi-expanded", 112.5f)]
    [InlineData("ultra-expanded", 200f)]
    public void Font_stretch_keywords_compute_to_percentages(string keyword, float percent)
    {
        Assert.Equal(percent, StyledDocument.Declarations("font-stretch: " + keyword).FontStretch);
    }

    [Fact]
    public void Font_variant_ligatures_none_is_its_own_value()
    {
        Assert.Equal(FontVariantLigatures.NoLigatures, StyledDocument.Declarations("font-variant-ligatures: none").FontVariantLigatures);
    }

    [Fact]
    public void Conflicting_numeric_values_drop_the_declaration()
    {
        var style = StyledDocument.Declarations("font-variant-numeric: tabular-nums; font-variant-numeric: lining-nums oldstyle-nums");

        Assert.Equal(FontVariantNumeric.TabularNums, style.FontVariantNumeric);
    }

    [Fact]
    public void Font_feature_settings_keep_tags_and_values_in_order()
    {
        var style = StyledDocument.Declarations("font-feature-settings: \"liga\" 0, \"smcp\", \"ss01\" on, \"salt\" 2, \"kern\" off");

        Assert.Equal(
            [new FontFeatureSetting("liga", 0), new("smcp", 1), new("ss01", 1), new("salt", 2), new("kern", 0)],
            style.FontFeatureSettings);
    }

    [Fact]
    public void Font_feature_settings_with_a_bad_tag_are_dropped()
    {
        Assert.Empty(StyledDocument.Declarations("font-feature-settings: \"toolong\" 1").FontFeatureSettings);
        Assert.Empty(StyledDocument.Declarations("font-feature-settings: \"liga\" maybe").FontFeatureSettings);
    }

    [Fact]
    public void Font_variant_shorthand_sets_all_three_longhands()
    {
        var style = StyledDocument.Declarations("font-variant: all-small-caps tabular-nums no-common-ligatures");

        Assert.Equal(FontVariantCaps.AllSmallCaps, style.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.TabularNums, style.FontVariantNumeric);
        Assert.Equal(FontVariantLigatures.NoCommonLigatures, style.FontVariantLigatures);
    }

    [Fact]
    public void Font_variant_shorthand_resets_the_longhands_it_does_not_name()
    {
        var style = StyledDocument.Declarations("font-variant-numeric: tabular-nums; font-variant-ligatures: none; font-variant: small-caps");

        Assert.Equal(FontVariantCaps.SmallCaps, style.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.Normal, style.FontVariantNumeric);
        Assert.Equal(FontVariantLigatures.Normal, style.FontVariantLigatures);
    }

    [Fact]
    public void Font_variant_none_turns_off_ligatures()
    {
        var style = StyledDocument.Declarations("font-variant: none");

        Assert.Equal(FontVariantLigatures.NoLigatures, style.FontVariantLigatures);
        Assert.Equal(FontVariantCaps.Normal, style.FontVariantCaps);
    }

    [Fact]
    public void Font_shorthand_sets_small_caps_and_stretch_and_resets_them_when_left_out()
    {
        var set = StyledDocument.Declarations("font: italic small-caps bold condensed 20px serif");
        var reset = StyledDocument.Declarations("font-variant: all-small-caps tabular-nums; font-stretch: expanded; font: bold 20px serif");

        Assert.Equal(FontVariantCaps.SmallCaps, set.FontVariantCaps);
        Assert.Equal(75, set.FontStretch);
        Assert.Equal(700, set.FontWeight);
        Assert.Equal(FontStyle.Italic, set.FontStyle);
        Assert.Equal(FontVariantCaps.Normal, reset.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.Normal, reset.FontVariantNumeric);
        Assert.Equal(100, reset.FontStretch);
    }

    [Fact]
    public void The_new_font_properties_are_inherited()
    {
        var document = new StyledDocument();
        var parent = document.Add("div", ("style", "font-variant: small-caps tabular-nums; font-feature-settings: \"liga\" 0; font-kerning: none; font-stretch: condensed"));
        var child = document.Add(parent, "span");
        document.Style();

        var style = StyledDocument.Of(child);
        Assert.Equal(FontVariantCaps.SmallCaps, style.FontVariantCaps);
        Assert.Equal(FontVariantNumeric.TabularNums, style.FontVariantNumeric);
        Assert.Equal([new FontFeatureSetting("liga", 0)], style.FontFeatureSettings);
        Assert.Equal(FontKerning.None, style.FontKerning);
        Assert.Equal(75, style.FontStretch);
    }
}
