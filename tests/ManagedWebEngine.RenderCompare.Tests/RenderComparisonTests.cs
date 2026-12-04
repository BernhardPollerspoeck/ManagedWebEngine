using ManagedWebEngine.Conformance.Wpt;
using ManagedWebEngine.RenderCompare;
using SkiaSharp;

namespace ManagedWebEngine.RenderCompare.Tests;

/// <summary>The comparison of one page on small PNGs written to a temporary folder.</summary>
public sealed class RenderComparisonTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-render-compare-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Rendered => Path.Combine(_folder, "rendered.png");
    private string Reference => Path.Combine(_folder, "reference.png");
    private string Diff => Path.Combine(_folder, "diff", "feature", "page.png");

    /// <summary>A 20x10 white PNG; <paramref name="changed"/> pixels of the first row get the grey <paramref name="value"/>.</summary>
    private static void WritePng(string path, int changed = 0, byte value = 255, int width = 20, int height = 10)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        bitmap.Erase(SKColors.White);
        for (var x = 0; x < changed; x++)
        {
            bitmap.SetPixel(x % width, x / width, new SKColor(value, value, value));
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    private PageResult Compare(string html = "<p>page</p>") =>
        RenderComparison.ComparePage("feature/page", html, Rendered, Reference, Diff);

    [Fact]
    public void An_identical_rendering_is_unchanged()
    {
        WritePng(Rendered);
        WritePng(Reference);

        var result = Compare();

        Assert.Equal(PageOutcome.Unchanged, result.Outcome);
        Assert.Equal(new PixelDifference(0, 0), result.Difference);
        Assert.False(File.Exists(Diff));
    }

    [Fact]
    public void A_difference_within_the_default_tolerance_is_unchanged()
    {
        WritePng(Rendered, changed: 100, value: 247);
        WritePng(Reference);

        var result = Compare();

        Assert.Equal(PageOutcome.Unchanged, result.Outcome);
        Assert.Equal(new PixelDifference(8, 100), result.Difference);
        Assert.False(File.Exists(Diff));
    }

    [Theory]
    [InlineData(100, 246)]
    [InlineData(101, 247)]
    public void A_difference_beyond_the_default_tolerance_is_changed_and_writes_a_diff_image(int pixels, byte value)
    {
        WritePng(Rendered, changed: pixels, value: value);
        WritePng(Reference);

        var result = Compare();

        Assert.Equal(PageOutcome.Changed, result.Outcome);
        Assert.Equal(Diff, result.DiffImage);
        using var diff = SKBitmap.Decode(Diff);
        Assert.Equal((20, 10), (diff.Width, diff.Height));
        Assert.Equal(new SKColor(255, 0, 0), diff.GetPixel(0, 0));
        Assert.NotEqual(new SKColor(255, 0, 0), diff.GetPixel(19, 9));
    }

    [Fact]
    public void A_page_sets_its_own_tolerance_with_meta_fuzzy()
    {
        WritePng(Rendered, changed: 150, value: 200);
        WritePng(Reference);

        Assert.Equal(PageOutcome.Unchanged, Compare("<meta name=fuzzy content=\"maxDifference=0-60;totalPixels=0-200\">").Outcome);
        Assert.Equal(PageOutcome.Changed, Compare("<meta name=fuzzy content=\"maxDifference=0-10;totalPixels=0-200\">").Outcome);
    }

    [Fact]
    public void A_different_size_is_changed_and_the_diff_image_covers_both()
    {
        WritePng(Rendered, height: 12);
        WritePng(Reference);

        var result = Compare();

        Assert.Equal(PageOutcome.Changed, result.Outcome);
        Assert.Equal((20, 12), result.Size);
        Assert.Equal((20, 10), result.ReferenceSize);
        using var diff = SKBitmap.Decode(Diff);
        Assert.Equal((20, 12), (diff.Width, diff.Height));
        Assert.Equal(new SKColor(255, 0, 0), diff.GetPixel(0, 11));
    }

    [Fact]
    public void A_page_without_a_reference_is_new()
    {
        WritePng(Rendered);

        var result = Compare();

        Assert.Equal(PageOutcome.New, result.Outcome);
        Assert.False(File.Exists(Diff));
    }

    [Fact]
    public void A_page_without_a_rendering_is_not_rendered()
    {
        WritePng(Reference);

        Assert.Equal(PageOutcome.NotRendered, Compare().Outcome);
    }

    [Fact]
    public void The_reference_of_the_machine_variant_is_taken_where_the_page_has_one()
    {
        var html = Path.Combine(_folder, "triangle.html");
        File.WriteAllText(Path.ChangeExtension(html, ".no-adapter.png"), "");

        Assert.Equal(Path.Combine(_folder, "triangle.no-adapter.png"), RenderComparison.ReferenceFor(html, "no-adapter"));
        Assert.Equal(Path.Combine(_folder, "triangle.png"), RenderComparison.ReferenceFor(html, null));
        Assert.Equal(Path.Combine(_folder, "cube.png"), RenderComparison.ReferenceFor(Path.Combine(_folder, "cube.html"), "no-adapter"));
    }
}
