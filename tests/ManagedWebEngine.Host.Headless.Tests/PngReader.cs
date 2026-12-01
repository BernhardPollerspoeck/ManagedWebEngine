using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>Reads the PNGs the headless host writes (8-bit RGBA, filter type None) back into pixels.</summary>
internal sealed class PngReader
{
    private readonly byte[] _rgba;

    private PngReader(int width, int height, byte[] rgba)
    {
        Width = width;
        Height = height;
        _rgba = rgba;
    }

    public int Width { get; }

    public int Height { get; }

    public static PngReader Read(byte[] png)
    {
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        int width = 0, height = 0;
        using var idat = new MemoryStream();
        for (var offset = 8; offset < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            var data = png.AsSpan(offset + 8, length);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(data);
                height = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                Assert.Equal(8, data[8]);
                Assert.Equal(6, data[9]);
            }
            else if (type == "IDAT")
            {
                idat.Write(data);
            }

            offset += 12 + length;
        }

        idat.Position = 0;
        using var zlib = new ZLibStream(idat, CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        var bytes = raw.ToArray();
        var rowLength = 1 + width * 4;
        Assert.Equal(rowLength * height, bytes.Length);
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            Assert.Equal(0, bytes[y * rowLength]);
            bytes.AsSpan(y * rowLength + 1, width * 4).CopyTo(rgba.AsSpan(y * width * 4));
        }

        return new PngReader(width, height, rgba);
    }

    public (byte R, byte G, byte B, byte A) Pixel(int x, int y)
    {
        var i = (y * Width + x) * 4;
        return (_rgba[i], _rgba[i + 1], _rgba[i + 2], _rgba[i + 3]);
    }

    public void AssertColor(int x, int y, byte r, byte g, byte b, int tolerance = 3)
    {
        var actual = Pixel(x, y);
        var close = Math.Abs(actual.R - r) <= tolerance && Math.Abs(actual.G - g) <= tolerance && Math.Abs(actual.B - b) <= tolerance
            && actual.A == 255;
        Assert.True(close, $"pixel ({x}, {y}) is {actual}, expected ({r}, {g}, {b}, 255) ± {tolerance}");
    }
}
