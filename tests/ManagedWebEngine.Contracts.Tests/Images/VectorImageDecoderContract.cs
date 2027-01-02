using ManagedWebEngine.Images;

namespace ManagedWebEngine.Contracts.Tests.Images;

/// <summary>
/// The contract of <see cref="IVectorImageDecoder"/>. The fixtures are tiny own SVGs, left half red and right half blue:
/// one 20x10 with a 2:1 viewBox, one with only the viewBox, and one cut off in the middle of an element.
/// </summary>
public abstract class VectorImageDecoderContract
{
    protected abstract IVectorImageDecoder CreateDecoder();

    [Fact]
    public void Natural_size_and_ratio_come_from_width_and_height()
    {
        var image = CreateDecoder().Decode(Fixture("red-blue-20x10.svg"), "image/svg+xml");

        Assert.NotNull(image);
        Assert.Equal(new NaturalDimensions(20, 10, 2), image.Natural);
    }

    [Fact]
    public void Only_a_view_box_gives_a_ratio_but_no_size()
    {
        var image = CreateDecoder().Decode(Fixture("ratio-only-2x1.svg"), null);

        Assert.NotNull(image);
        Assert.Equal(new NaturalDimensions(null, null, 2), image.Natural);
    }

    [Theory]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" width="40" viewBox="0 0 4 1"/>""", 40f, 10f, 4f)]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" width="1in" height="0.5in"/>""", 96f, 48f, 2f)]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" width="50%" height="30"/>""", null, 30f, null)]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"/>""", null, null, null)]
    public void Missing_dimensions_follow_from_the_ratio_or_stay_missing(string svg, float? width, float? height, float? ratio)
    {
        var image = CreateDecoder().Decode(System.Text.Encoding.UTF8.GetBytes(svg), "image/svg+xml");

        Assert.NotNull(image);
        Assert.Equal(new NaturalDimensions(width, height, ratio), image.Natural);
    }

    [Theory]
    [InlineData("red-blue-20x10.svg", 1)]
    [InlineData("red-blue-20x10.svg", 3)]
    [InlineData("ratio-only-2x1.svg", 1)]
    [InlineData("ratio-only-2x1.svg", 3)]
    public void Rasterize_draws_sharp_at_the_requested_size(string file, int scale)
    {
        var image = CreateDecoder().Decode(Fixture(file), "image/svg+xml");
        var width = 20 * scale;
        var height = 10 * scale;

        var bitmap = image!.Rasterize(width, height);

        Assert.NotNull(bitmap);
        Assert.Equal((width, height), (bitmap.Width, bitmap.Height));
        // BGRA8 premultiplied: red left, blue right, and the edge between them falls exactly on the middle column.
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(bitmap, 0, 0));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(bitmap, width / 2 - 1, height - 1));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(bitmap, width / 2, 0));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(bitmap, width - 1, height - 1));
    }

    [Fact]
    public void Rasterize_keeps_the_view_box_ratio_in_a_box_of_another_shape()
    {
        var image = CreateDecoder().Decode(Fixture("red-blue-20x10.svg"), "image/svg+xml");

        // preserveAspectRatio's default (xMidYMid meet): 20x10 content centred in 20x20, transparent above and below.
        var bitmap = image!.Rasterize(20, 20);

        Assert.NotNull(bitmap);
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(bitmap, 5, 2));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(bitmap, 5, 10));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(bitmap, 15, 10));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(bitmap, 15, 17));
    }

    [Fact]
    public void Text_in_families_the_system_lacks_is_drawn_in_the_default_typeface()
    {
        // Black text on white: each of the listed families is missing, so the text falls back (#1651), drawn twice to see
        // that the second raster of the same list and style draws it too.
        var svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="80" height="30"><rect width="80" height="30" fill="#fff"/>
            <text x="4" y="24" font-family="No Such Family,'Also Missing'" font-size="24" font-weight="700" fill="#000">WWW</text></svg>
            """;
        var image = CreateDecoder().Decode(System.Text.Encoding.UTF8.GetBytes(svg), "image/svg+xml");

        foreach (var width in (int[])[80, 160])
        {
            var bitmap = image!.Rasterize(width, width * 30 / 80);

            Assert.NotNull(bitmap);
            var dark = 0;
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    dark += Pixel(bitmap, x, y)[1] < 64 ? 1 : 0;
                }
            }

            Assert.True(dark > bitmap.Width * bitmap.Height / 50, $"{dark} dark pixels at {width}");
        }
    }

    [Fact]
    public void Rasterize_of_an_empty_size_is_null()
    {
        var image = CreateDecoder().Decode(Fixture("red-blue-20x10.svg"), "image/svg+xml");

        Assert.Null(image!.Rasterize(0, 10));
    }

    [Fact]
    public void A_broken_svg_is_a_decode_error_not_an_exception()
    {
        Assert.Null(CreateDecoder().Decode(Fixture("broken.svg"), "image/svg+xml"));
    }

    [Fact]
    public void Bytes_that_are_not_svg_are_null()
    {
        var decoder = CreateDecoder();

        Assert.Null(decoder.Decode(Fixture("red-blue-4x2.png"), "image/svg+xml"));
        Assert.Null(decoder.Decode("""<html xmlns="http://www.w3.org/1999/xhtml"/>"""u8, null));
        Assert.Null(decoder.Decode([], null));
    }

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Images", "Fixtures", name));

    private static byte[] Pixel(Bitmap bitmap, int x, int y) => bitmap.Pixels.Slice(y * bitmap.Stride + x * 4, 4).ToArray();
}

public sealed class SvgImageDecoderContract : VectorImageDecoderContract
{
    protected override IVectorImageDecoder CreateDecoder() => new ManagedWebEngine.Images.Svg.SvgImageDecoder();
}
