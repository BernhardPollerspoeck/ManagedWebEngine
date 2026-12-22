using ManagedWebEngine.Images;

namespace ManagedWebEngine.Contracts.Tests.Images;

/// <summary>
/// The contract of <see cref="IImageDecoder"/>. The fixtures are tiny own images: 4x2 with the left half red and the
/// right half blue (PNG, GIF, WebP), and an 8x8 green JPEG.
/// </summary>
public abstract class ImageDecoderContract
{
    protected abstract IImageDecoder CreateDecoder();

    [Theory]
    [InlineData("red-blue-4x2.png", "png", 4, 2)]
    [InlineData("red-blue-4x2.gif", "gif", 4, 2)]
    [InlineData("red-blue-4x2.webp", "webp", 4, 2)]
    [InlineData("green-8x8.jpg", "jpeg", 8, 8)]
    public void Probe_reads_format_and_natural_size(string file, string format, int width, int height)
    {
        var info = CreateDecoder().Probe(Fixture(file));

        Assert.Equal(new ImageInfo(format, width, height, false), info);
    }

    [Theory]
    [InlineData("red-blue-4x2.png", "image/png")]
    [InlineData("red-blue-4x2.gif", "image/gif")]
    [InlineData("red-blue-4x2.webp", null)]
    public void Decode_returns_bgra_premultiplied_pixels(string file, string? mimeType)
    {
        var bitmap = CreateDecoder().Decode(Fixture(file), mimeType);

        Assert.NotNull(bitmap);
        Assert.Equal((4, 2), (bitmap.Width, bitmap.Height));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(bitmap, 0, 0));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(bitmap, 3, 1));
    }

    [Fact]
    public void Decode_of_a_jpeg_is_close_to_its_colour()
    {
        var bitmap = CreateDecoder().Decode(Fixture("green-8x8.jpg"), "image/jpeg");

        Assert.NotNull(bitmap);
        var pixel = Pixel(bitmap, 4, 4);
        Assert.InRange(pixel[0], 0, 8);
        Assert.InRange(pixel[1], 120, 136);
        Assert.InRange(pixel[2], 0, 8);
        Assert.Equal(255, pixel[3]);
    }

    [Fact]
    public void Truncated_data_is_null_not_an_exception()
    {
        var data = Fixture("red-blue-4x2.png")[..20];

        Assert.Null(CreateDecoder().Decode(data, "image/png"));
    }

    [Fact]
    public void Unknown_bytes_are_null_for_probe_and_decode()
    {
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        var decoder = CreateDecoder();

        Assert.Null(decoder.Probe(data));
        Assert.Null(decoder.Decode(data, "image/png"));
        Assert.Null(decoder.Probe([]));
        Assert.Null(decoder.Decode([], null));
    }

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Images", "Fixtures", name));

    private static byte[] Pixel(Bitmap bitmap, int x, int y) => bitmap.Pixels.Slice(y * bitmap.Stride + x * 4, 4).ToArray();
}

public sealed class SkiaImageDecoderContract : ImageDecoderContract
{
    protected override IImageDecoder CreateDecoder() => new ManagedWebEngine.Images.Skia.SkiaImageDecoder();

    [Fact]
    public void Premultiplication_rounds_down()
    {
        // Acid2's eyes (#1483): a dark grey at alpha 254 premultiplies to 32.87, which its reference takes as 32, not 33.
        using var source = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(1, 1, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Unpremul));
        source.SetPixel(0, 0, new SkiaSharp.SKColor(33, 33, 33, 254));
        using var png = source.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);

        var bitmap = CreateDecoder().Decode(png.ToArray(), "image/png");

        Assert.NotNull(bitmap);
        Assert.Equal((byte[])[32, 32, 32, 254], bitmap.Pixels[..4].ToArray());
    }
}
