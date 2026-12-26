using SkiaSharp;

namespace ManagedWebEngine.RealSites;

/// <summary>Writes an engine frame (BGRA premultiplied, rows of <c>Stride</c> bytes) as a PNG file, its folder created.</summary>
internal static class FramePng
{
    public static async Task WriteAsync((byte[] Pixels, int Width, int Height, int Stride) frame, string path)
    {
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        var target = bitmap.GetPixelSpan();
        for (var y = 0; y < frame.Height; y++)
        {
            frame.Pixels.AsSpan(y * frame.Stride, frame.Width * 4).CopyTo(target.Slice(y * bitmap.RowBytes, frame.Width * 4));
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, data.ToArray());
    }
}
