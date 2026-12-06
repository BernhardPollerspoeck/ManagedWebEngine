using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

/// <summary>The source selection of srcset, sizes and picture (#1290).</summary>
public sealed class ResponsiveImagesTests
{
    private static readonly Url Base = Fakes.Url("https://img.test/page/");

    [Fact]
    public void Srcset_reads_width_and_density_descriptors_and_urls_with_commas()
    {
        var candidates = ResponsiveImages.ParseSrcset(
            "  small.png 400w,\n large.png   800w , data:image/png;a,b 2x,trailing.png, plain.png , (paren).png 1.5x");

        Assert.Equal(
        [
            new ImageCandidate("small.png", 400, null),
            new ImageCandidate("large.png", 800, null),
            new ImageCandidate("data:image/png;a,b", null, 2),
            new ImageCandidate("trailing.png", null, null),
            new ImageCandidate("plain.png", null, null),
            new ImageCandidate("(paren).png", null, 1.5f),
        ], candidates);
    }

    [Theory]
    [InlineData("a.png 0w")]
    [InlineData("a.png -1x")]
    [InlineData("a.png 2x 3x")]
    [InlineData("a.png 400w 2x")]
    [InlineData("a.png 1.5w")]
    [InlineData("a.png 2y")]
    [InlineData("a.png 100h")]
    [InlineData("a.png x")]
    [InlineData("a.png 1e")]
    public void Malformed_srcset_entries_are_skipped(string entry)
    {
        var candidates = ResponsiveImages.ParseSrcset(entry + ", ok.png 2x");

        Assert.Equal([new ImageCandidate("ok.png", null, 2)], candidates);
    }

    [Fact]
    public void Srcset_keeps_a_width_with_a_future_height_descriptor()
    {
        Assert.Equal([new ImageCandidate("a.png", 400, null)], ResponsiveImages.ParseSrcset("a.png 400w 300h"));
    }

    [Theory]
    [InlineData(null, 800)]
    [InlineData("", 800)]
    [InlineData("300px", 300)]
    [InlineData("50vw", 400)]
    [InlineData("(max-width: 600px) 100vw, 400px", 400)]
    [InlineData("(min-width: 600px) 25vw, 100vw", 200)]
    [InlineData("(min-width: 600px) calc(50vw - 2 * 1em), 100vw", 368)]
    [InlineData("(min-width: 600px) bogus, 10em", 160)]
    [InlineData("-10px, 20rem", 320)]
    [InlineData("(max-width: 100px) 1px", 800)]
    [InlineData("calc(100px + 2vh), 3px", 112)]
    [InlineData("calc(100px+2vh), 3px", 3)]
    [InlineData("calc(10px * 2px), 3px", 3)]
    public void Sizes_take_the_first_entry_whose_condition_matches(string? sizes, float expected)
    {
        Assert.Equal(expected, ResponsiveImages.ParseSizes(sizes, Environment(1)), 3);
    }

    [Theory]
    [InlineData(1, "one.png", 1)]
    [InlineData(2, "two.png", 2)]
    [InlineData(3, "two.png", 2)]
    [InlineData(1.25f, "two.png", 2)]
    public void Density_candidates_are_chosen_for_the_device_pixel_ratio(float ratio, string url, float density)
    {
        var chosen = ResponsiveImages.Choose(ResponsiveImages.ParseSrcset("two.png 2x, one.png"), 400, ratio);

        Assert.Equal((url, density), chosen);
    }

    [Theory]
    [InlineData(1, "w400.png", 1)]
    [InlineData(2, "w800.png", 2)]
    public void Width_candidates_become_densities_by_the_source_size(float ratio, string url, float density)
    {
        var chosen = ResponsiveImages.Choose(ResponsiveImages.ParseSrcset("w200.png 200w, w400.png 400w, w800.png 800w"), 400, ratio);

        Assert.Equal((url, density), chosen);
    }

    [Theory]
    [InlineData(1, "https://img.test/page/one.png", 1)]
    [InlineData(2, "https://img.test/page/two.png", 2)]
    public void An_img_takes_its_src_as_the_1x_candidate(float ratio, string url, float density)
    {
        var img = Parse("<img src=one.png srcset='two.png 2x'>").Img();

        Assert.Equal(new ImageSource(Fakes.Url(url), density), ResponsiveImages.Select(img, Environment(ratio), Base));
    }

    [Fact]
    public void An_img_with_width_candidates_leaves_its_src_out()
    {
        var img = Parse("<img src=fallback.png srcset='w100.png 100w' sizes=50px>").Img();

        Assert.Equal(new ImageSource(Fakes.Url("https://img.test/page/w100.png"), 2), ResponsiveImages.Select(img, Environment(1), Base));
    }

    [Theory]
    [InlineData(800, "https://img.test/page/wide.png")]
    [InlineData(500, "https://img.test/page/narrow.png")]
    public void A_picture_takes_the_first_source_whose_media_matches_and_whose_type_decodes(float width, string url)
    {
        var img = Parse("""
            <picture>
              <source srcset="photo.jxl" type="image/jxl">
              <source srcset="no-candidates.png 0w">
              <source srcset="wide.png" media="(min-width: 700px)" type="image/png">
              <source srcset="narrow.png" type="image/webp; codecs=x">
              <img src="fallback.png">
            </picture>
            """).Img();

        Assert.Equal(Fakes.Url(url), ResponsiveImages.Select(img, Environment(1, width), Base)?.Url);
    }

    [Fact]
    public void A_picture_without_a_usable_source_takes_the_img()
    {
        var img = Parse("<picture><source srcset=a.jxl type=image/jxl><img src=fallback.png></picture>").Img();

        Assert.Equal(Fakes.Url("https://img.test/page/fallback.png"), ResponsiveImages.Select(img, Environment(1), Base)?.Url);
    }

    [Fact]
    public void A_picture_takes_its_avif_source_now_that_avif_decodes()
    {
        var img = Parse("<picture><source srcset=photo.avif type=image/avif><img src=fallback.png></picture>").Img();

        Assert.Equal(Fakes.Url("https://img.test/page/photo.avif"), ResponsiveImages.Select(img, Environment(1), Base)?.Url);
    }

    [Fact]
    public void The_natural_size_of_an_img_is_its_pixels_divided_by_the_source_density()
    {
        var cache = new ImageCache(null!);
        var img = Parse("<img srcset='big.png 800w' sizes=200px>").Img();
        cache.Add(Fakes.Url("https://img.test/page/big.png"), new Bitmap(800, 600, 800 * 4, new byte[800 * 600 * 4]));

        cache.SetSource(img, ResponsiveImages.Select(img, Environment(1), Base));

        Assert.True(cache.TryGetImage(img, out var size, out _));
        Assert.Equal(new Size(200, 150), size);
        Assert.Equal("https://img.test/page/big.png", cache.CurrentSource(img)?.Url.Href);
    }

    // A viewport of 800 by 600 CSS px; media queries answer min-width and max-width in px only, enough for these tests.
    private static ImageEnvironment Environment(float ratio, float width = 800) =>
        new(new Size(width, 600), ratio, query =>
        {
            var parts = query.Trim('(', ')', ' ').Split(':', StringSplitOptions.TrimEntries);
            var value = float.Parse(parts[1].Replace("px", string.Empty), System.Globalization.CultureInfo.InvariantCulture);
            return parts[0] == "min-width" ? width >= value : width <= value;
        });

    private static Document Parse(string html) =>
        new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(html), new HtmlParseOptions(Base)).Document;
}

file static class DocumentExtensions
{
    public static Element Img(this Document document) => FormValidation.Descendants(document).First(e => e.LocalName == "img");
}
