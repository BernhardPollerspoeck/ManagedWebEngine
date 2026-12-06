using ManagedWebEngine.Images;
using ManagedWebEngine.Images.Skia;

namespace ManagedWebEngine.Contracts.Tests.Images;

/// <summary>
/// AVIF through <see cref="SkiaImageDecoder"/> with the bundled dav1d (#1303). The fixtures are made by
/// tests/make-avif-fixtures.sh with libavif's avifenc from own PNGs (avif-quadrants-16x16.png, avif-alpha-16x8.png and red,
/// blue, green blocks); the decoded colours are compared with the source PNG, decoded by the same decoder.
/// </summary>
public sealed class AvifDecodingTests
{
    // Lossy AV1 at quality 90 and nearest-neighbour chroma: a channel may differ this much from the source PNG.
    private const int Tolerance = 12;

    private readonly SkiaImageDecoder _decoder = new();

    [Theory]
    [InlineData("avif-420-8bit.avif")]
    [InlineData("avif-444-10bit.avif")]
    [InlineData("avif-422-12bit-bt709-limited.avif")]
    public void Decoded_colours_are_close_to_the_source_png(string file)
    {
        var source = _decoder.Decode(Fixture("avif-quadrants-16x16.png"), "image/png");
        var bitmap = _decoder.Decode(Fixture(file), "image/avif");

        Assert.NotNull(source);
        Assert.NotNull(bitmap);
        Assert.Equal((16, 16), (bitmap.Width, bitmap.Height));
        // The middle of every quadrant (the edges between them blur a little in lossy AV1).
        foreach (var (x, y) in new[] { (3, 3), (12, 3), (3, 12), (12, 12) })
        {
            AssertClose(Pixel(source, x, y), Pixel(bitmap, x, y));
        }
    }

    [Fact]
    public void Probe_reads_format_and_natural_size()
    {
        Assert.Equal(new ImageInfo("avif", 16, 16, false), _decoder.Probe(Fixture("avif-420-8bit.avif")));
        Assert.Equal(new ImageInfo("avif", 128, 128, false), _decoder.Probe(Fixture("avif-grid-2x2.avif")));
        Assert.Equal(new ImageInfo("avif", 8, 16, false), _decoder.Probe(Fixture("avif-irot-90.avif")));
    }

    [Fact]
    public void Alpha_comes_from_the_auxiliary_image_and_is_premultiplied()
    {
        var bitmap = _decoder.Decode(Fixture("avif-alpha.avif"), "image/avif");

        Assert.NotNull(bitmap);
        Assert.Equal((16, 8), (bitmap.Width, bitmap.Height));
        AssertClose([200, 60, 40, 255], Pixel(bitmap, 3, 4));
        // Red (220, 40, 40) at alpha 128, premultiplied: about (20, 20, 110, 128) in BGRA.
        AssertClose([20, 20, 110, 128], Pixel(bitmap, 12, 4));
    }

    [Fact]
    public void A_grid_is_assembled_from_its_tiles()
    {
        var bitmap = _decoder.Decode(Fixture("avif-grid-2x2.avif"), "image/avif");

        Assert.NotNull(bitmap);
        Assert.Equal((128, 128), (bitmap.Width, bitmap.Height));
        AssertClose([40, 40, 220, 255], Pixel(bitmap, 32, 32));
        AssertClose([60, 180, 40, 255], Pixel(bitmap, 96, 32));
        AssertClose([200, 60, 40, 255], Pixel(bitmap, 32, 96));
        AssertClose([50, 200, 230, 255], Pixel(bitmap, 96, 96));
    }

    [Fact]
    public void Rotation_turns_the_image_anticlockwise()
    {
        // Red left, blue right, turned by 90 degrees anticlockwise: blue on top, red below.
        var bitmap = _decoder.Decode(Fixture("avif-irot-90.avif"), "image/avif");

        Assert.NotNull(bitmap);
        Assert.Equal((8, 16), (bitmap.Width, bitmap.Height));
        AssertClose([200, 60, 40, 255], Pixel(bitmap, 4, 3));
        AssertClose([40, 40, 220, 255], Pixel(bitmap, 4, 12));
    }

    [Fact]
    public void Mirroring_exchanges_left_and_right()
    {
        var bitmap = _decoder.Decode(Fixture("avif-imir-left-right.avif"), "image/avif");

        Assert.NotNull(bitmap);
        Assert.Equal((16, 8), (bitmap.Width, bitmap.Height));
        AssertClose([200, 60, 40, 255], Pixel(bitmap, 3, 4));
        AssertClose([40, 40, 220, 255], Pixel(bitmap, 12, 4));
    }

    [Fact]
    public void A_sequence_shows_its_first_frame()
    {
        var bitmap = _decoder.Decode(Fixture("avif-sequence-green-red.avif"), "image/avif");

        Assert.NotNull(bitmap);
        Assert.Equal((16, 8), (bitmap.Width, bitmap.Height));
        AssertClose([60, 180, 40, 255], Pixel(bitmap, 8, 4));
    }

    [Theory]
    [InlineData("avif-truncated.avif")]
    [InlineData("avif-wrong-ftyp.avif")]
    public void Broken_files_are_null_not_an_exception(string file)
    {
        Assert.Null(_decoder.Decode(Fixture(file), "image/avif"));
        Assert.Null(_decoder.Probe(Fixture(file)));
    }

    [Fact]
    public void Every_cut_of_a_file_is_null_or_an_image_never_an_exception()
    {
        var data = Fixture("avif-alpha.avif");
        for (var length = 0; length < data.Length; length += 7)
        {
            var bitmap = _decoder.Decode(data.AsSpan(0, length), "image/avif");
            Assert.True(bitmap is null || bitmap.Width == 16);
        }
    }

    private static void AssertClose(byte[] expected, byte[] actual)
    {
        for (var channel = 0; channel < 4; channel++)
        {
            Assert.True(
                Math.Abs(expected[channel] - actual[channel]) <= Tolerance,
                $"Expected BGRA {Convert.ToHexString(expected)}, got {Convert.ToHexString(actual)}.");
        }
    }

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Images", "Fixtures", name));

    private static byte[] Pixel(Bitmap bitmap, int x, int y) => bitmap.Pixels.Slice((y * bitmap.Stride) + (x * 4), 4).ToArray();
}
