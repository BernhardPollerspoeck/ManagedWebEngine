using SkiaSharp;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// A rough indicator of how alike two screenshots look, not a pass or fail: real sites never match pixel for pixel (fonts,
/// ads, dates, anti-aliasing), so the images are compared in blocks of <see cref="BlockSize"/> px. A block matches when the
/// mean colours of both images differ by at most <see cref="Tolerance"/> on each channel (r, g, b); the similarity is the share
/// of matching blocks over the larger of both images, so an area only one image has counts as different.
/// </summary>
internal static class Similarity
{
    public const int BlockSize = 16;

    public const int Tolerance = 24;

    /// <summary>Compares two RGBA8 images (rows without padding); 0 (nothing alike) to 1 (every block alike).</summary>
    public static double Compare(int widthA, int heightA, ReadOnlySpan<byte> rgbaA, int widthB, int heightB, ReadOnlySpan<byte> rgbaB)
    {
        var columns = (Math.Max(widthA, widthB) + BlockSize - 1) / BlockSize;
        var rows = (Math.Max(heightA, heightB) + BlockSize - 1) / BlockSize;
        if (columns == 0 || rows == 0)
        {
            return 1;
        }

        var matching = 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var a = BlockMean(widthA, heightA, rgbaA, column, row);
                var b = BlockMean(widthB, heightB, rgbaB, column, row);
                if (a is { } meanA && b is { } meanB && Math.Abs(meanA.R - meanB.R) <= Tolerance
                    && Math.Abs(meanA.G - meanB.G) <= Tolerance && Math.Abs(meanA.B - meanB.B) <= Tolerance)
                {
                    matching++;
                }
            }
        }

        return (double)matching / (columns * rows);
    }

    /// <summary>Compares two PNG files; null when one cannot be decoded.</summary>
    public static double? ComparePngFiles(string pathA, string pathB)
    {
        var a = DecodeRgba(pathA);
        var b = DecodeRgba(pathB);
        return a is { } imageA && b is { } imageB
            ? Compare(imageA.Width, imageA.Height, imageA.Rgba, imageB.Width, imageB.Height, imageB.Rgba)
            : null;
    }

    /// <summary>
    /// The mean colour of one block of an image, null where the image has no pixels. The colours are composited on white, as
    /// a page's transparent background shows.
    /// </summary>
    private static (double R, double G, double B)? BlockMean(int width, int height, ReadOnlySpan<byte> rgba, int column, int row)
    {
        var left = column * BlockSize;
        var top = row * BlockSize;
        var right = Math.Min(width, left + BlockSize);
        var bottom = Math.Min(height, top + BlockSize);
        if (left >= right || top >= bottom)
        {
            return null;
        }

        double r = 0, g = 0, b = 0;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                var i = ((y * width) + x) * 4;
                var alpha = rgba[i + 3] / 255.0;
                r += (rgba[i] * alpha) + (255 * (1 - alpha));
                g += (rgba[i + 1] * alpha) + (255 * (1 - alpha));
                b += (rgba[i + 2] * alpha) + (255 * (1 - alpha));
            }
        }

        var count = (right - left) * (bottom - top);
        return (r / count, g / count, b / count);
    }

    private static (int Width, int Height, byte[] Rgba)? DecodeRgba(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null)
        {
            return null;
        }

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        return codec.GetPixels(info, bitmap.GetPixels()) == SKCodecResult.Success ? (info.Width, info.Height, bitmap.Bytes) : null;
    }
}
