using ManagedWebEngine.Css;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>The OpenType features and the font query layout builds from the font properties of a style.</summary>
public sealed class FontFeaturesOfStyleTests
{
    [Fact]
    public void A_normal_style_asks_for_no_features()
    {
        Assert.Null(LayoutHelpers.ShapeOptionsOf(ComputedStyle.Initial).Features);
    }

    [Fact]
    public void Variants_and_kerning_become_features_and_feature_settings_come_last()
    {
        var style = ComputedStyle.Initial with
        {
            FontVariantCaps = FontVariantCaps.AllSmallCaps,
            FontVariantNumeric = FontVariantNumeric.TabularNums | FontVariantNumeric.DiagonalFractions,
            FontVariantLigatures = FontVariantLigatures.NoCommonLigatures | FontVariantLigatures.DiscretionaryLigatures,
            FontKerning = FontKerning.None,
            FontFeatureSettings = [new FontFeatureSetting("tnum", 0)],
        };

        Assert.Equal(
        [
            new FontFeature("c2sc", 1), new("smcp", 1), new("tnum", 1), new("frac", 1), new("liga", 0), new("clig", 0),
            new("dlig", 1), new("kern", 0), new("tnum", 0),
        ], LayoutHelpers.ShapeOptionsOf(style).Features);
    }

    [Fact]
    public void Ligatures_none_turns_off_every_ligature_feature()
    {
        var features = LayoutHelpers.FeaturesOf(ComputedStyle.Initial with { FontVariantLigatures = FontVariantLigatures.NoLigatures });

        Assert.Equal([new FontFeature("liga", 0), new("clig", 0), new("dlig", 0), new("hlig", 0), new("calt", 0)], features);
    }

    [Fact]
    public void Font_stretch_goes_into_the_font_query()
    {
        Assert.Equal(75, LayoutHelpers.FontQueryOf(ComputedStyle.Initial with { FontStretch = 75 }).Stretch);
        Assert.Equal(113, LayoutHelpers.FontQueryOf(ComputedStyle.Initial with { FontStretch = 112.5f }).Stretch);
    }
}
