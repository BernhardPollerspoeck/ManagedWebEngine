using SkiaSharp;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>Compares two renderings pixel by pixel on the colour channels (r, g, b), as WPT's fuzzy matching defines it.</summary>
internal static class PixelCompare
{
    /// <summary>Compares two RGBA8 buffers of the same size.</summary>
    public static PixelDifference Compare(ReadOnlySpan<byte> rgbaA, ReadOnlySpan<byte> rgbaB)
    {
        if (rgbaA.Length != rgbaB.Length)
        {
            return new PixelDifference(255, int.MaxValue);
        }

        int max = 0, pixels = 0;
        for (var i = 0; i + 3 < rgbaA.Length; i += 4)
        {
            var difference = Math.Max(Math.Abs(rgbaA[i] - rgbaB[i]),
                Math.Max(Math.Abs(rgbaA[i + 1] - rgbaB[i + 1]), Math.Abs(rgbaA[i + 2] - rgbaB[i + 2])));
            if (difference > 0)
            {
                pixels++;
                max = Math.Max(max, difference);
            }
        }

        return new PixelDifference(max, pixels);
    }

    /// <summary>Compares two PNGs; the same bytes are the same pixels (the headless encoder is deterministic).</summary>
    public static PixelDifference ComparePng(byte[] pngA, byte[] pngB)
    {
        if (pngA.AsSpan().SequenceEqual(pngB))
        {
            return new PixelDifference(0, 0);
        }

        var a = Decode(pngA);
        var b = Decode(pngB);
        return a is null || b is null || a.Value.Width != b.Value.Width || a.Value.Height != b.Value.Height
            ? new PixelDifference(255, int.MaxValue)
            : Compare(a.Value.Rgba, b.Value.Rgba);
    }

    /// <summary>Decodes a PNG to RGBA8 (unpremultiplied); null when it is no image.</summary>
    public static (int Width, int Height, byte[] Rgba)? Decode(byte[] png)
    {
        using var codec = SKCodec.Create(new MemoryStream(png));
        if (codec is null)
        {
            return null;
        }

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        return codec.GetPixels(info, bitmap.GetPixels()) == SKCodecResult.Success
            ? (info.Width, info.Height, bitmap.Bytes)
            : null;
    }
}
