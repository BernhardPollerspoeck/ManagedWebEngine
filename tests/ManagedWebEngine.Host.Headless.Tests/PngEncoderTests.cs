namespace ManagedWebEngine.Host.Headless.Tests;

public sealed class PngEncoderTests
{
    [Fact]
    public void Encodes_bgra_premultiplied_as_straight_rgba()
    {
        // 2x1: opaque orange, half-transparent blue (premultiplied 0,0,128 at alpha 128); stride with padding.
        byte[] pixels = [0x10, 0x80, 0xFF, 0xFF, 128, 0, 0, 128, 0xEE, 0xEE, 0xEE, 0xEE];

        var png = PngReader.Read(PngEncoder.Encode(pixels, width: 2, height: 1, stride: 12));

        Assert.Equal((2, 1), (png.Width, png.Height));
        Assert.Equal(((byte)0xFF, (byte)0x80, (byte)0x10, (byte)0xFF), png.Pixel(0, 0));
        Assert.Equal(((byte)0, (byte)0, (byte)255, (byte)128), png.Pixel(1, 0));
    }

    [Fact]
    public void Same_pixels_give_the_same_bytes_and_valid_chunk_checksums()
    {
        var pixels = Enumerable.Range(0, 4 * 4 * 4).Select(i => (byte)(i * 7)).ToArray();
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        var first = PngEncoder.Encode(pixels, 4, 4, 16);
        var second = PngEncoder.Encode(pixels, 4, 4, 16);

        Assert.Equal(first, second);
        // IEND has no data; its CRC is the well-known AE 42 60 82.
        Assert.Equal([0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82], first[^12..]);
    }
}
