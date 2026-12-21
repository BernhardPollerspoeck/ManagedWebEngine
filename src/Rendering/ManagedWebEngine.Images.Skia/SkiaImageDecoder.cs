using ManagedWebEngine.Images.Skia.Avif;
using SkiaSharp;

namespace ManagedWebEngine.Images.Skia;

/// <summary>
/// Decodes PNG, JPEG, GIF (first frame), WebP, BMP and ICO through Skia's codecs, and AVIF (stills, and the first frame of
/// a sequence) through <see cref="AvifDecoder"/> with the bundled dav1d, into <see cref="Bitmap"/>.
/// </summary>
public sealed class SkiaImageDecoder : IImageDecoder
{
    public ImageInfo? Probe(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        if (AvifContainer.HasAvifBrand(data))
        {
            return AvifDecoder.Probe(data);
        }

        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData);
        if (codec is null || FormatName(codec.EncodedFormat) is not { } format)
        {
            return null;
        }

        return new ImageInfo(format, codec.Info.Width, codec.Info.Height, codec.FrameCount > 1);
    }

    /// <summary>The format is sniffed from the bytes; the MIME type hint is not needed by Skia's codecs.</summary>
    public unsafe Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        if (AvifContainer.HasAvifBrand(data))
        {
            return AvifDecoder.Decode(data);
        }

        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData);
        if (codec is null || FormatName(codec.EncodedFormat) is null)
        {
            return null;
        }

        var width = codec.Info.Width;
        var height = codec.Info.Height;
        var stride = (long)width * 4;
        if (width <= 0 || height <= 0 || stride * height > Array.MaxLength)
        {
            return null;
        }

        var pixels = new byte[stride * height];
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        SKCodecResult result;
        fixed (byte* destination = pixels)
        {
            result = codec.GetPixels(info, (IntPtr)destination);
        }

        Premultiply(pixels);

        return result is SKCodecResult.Success or SKCodecResult.IncompleteInput
            ? new Bitmap(width, height, (int)stride, pixels)
            : null;
    }

    // Premultiplied by the image's alpha, rounded down (#1483): Skia's codec rounds to nearest, which leaves the anti-aliased
    // edge of a nearly opaque pixel one level brighter than Acid2's reference (its eyes).
    private static void Premultiply(byte[] pixels)
    {
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (alpha == 255)
            {
                continue;
            }

            pixels[i] = (byte)(pixels[i] * alpha / 255);
            pixels[i + 1] = (byte)(pixels[i + 1] * alpha / 255);
            pixels[i + 2] = (byte)(pixels[i + 2] * alpha / 255);
        }
    }

    private static string? FormatName(SKEncodedImageFormat format) => format switch
    {
        SKEncodedImageFormat.Png => "png",
        SKEncodedImageFormat.Jpeg => "jpeg",
        SKEncodedImageFormat.Gif => "gif",
        SKEncodedImageFormat.Webp => "webp",
        SKEncodedImageFormat.Bmp => "bmp",
        SKEncodedImageFormat.Ico => "ico",
        _ => null,
    };
}
