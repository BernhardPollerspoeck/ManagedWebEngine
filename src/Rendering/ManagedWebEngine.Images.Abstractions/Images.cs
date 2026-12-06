namespace ManagedWebEngine.Images;

/// <summary>Decodes images. Synchronous, CPU-bound; a broken image is not an exception.</summary>
public interface IImageDecoder
{
    /// <summary>Reads only the header: format and natural size. Null if the format is not recognised.</summary>
    ImageInfo? Probe(ReadOnlySpan<byte> data);

    /// <summary>Decodes the first frame. Null if the data is broken or the format unsupported.</summary>
    Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint);
}

/// <summary>Format: "png", "jpeg", "gif", "webp", "bmp", "ico", "avif".</summary>
public readonly record struct ImageInfo(string Format, int Width, int Height, bool IsAnimated);

/// <summary>Decoded pixels, BGRA8 premultiplied. Immutable after creation, safe to share across threads.</summary>
public sealed class Bitmap
{
    public Bitmap(int width, int height, int stride, byte[] pixels)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, width * 4);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, stride * height);
        Width = width;
        Height = height;
        Stride = stride;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride { get; }

    public ReadOnlyMemory<byte> Pixels { get; }
}

/// <summary>Assigned by Core's image cache.</summary>
public readonly record struct ImageId(int Value);

/// <summary>
/// Decodes vector images (SVG) into <see cref="IVectorImage"/>s, which are rasterised later at the size they are drawn at.
/// Synchronous, CPU-bound; a broken image is not an exception. Raster formats stay with <see cref="IImageDecoder"/>.
/// </summary>
public interface IVectorImageDecoder
{
    /// <summary>Parses the document. Null if the data is broken or not a vector image this decoder reads.</summary>
    IVectorImage? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint);
}

/// <summary>A parsed vector image. Its methods may be called from one thread at a time.</summary>
public interface IVectorImage
{
    /// <summary>The natural dimensions in CSS px (from width, height and viewBox); each may be missing.</summary>
    NaturalDimensions Natural { get; }

    /// <summary>
    /// Draws the image into a bitmap of exactly <paramref name="width"/> by <paramref name="height"/> device pixels,
    /// the whole image scaled into it as the image's own aspect-ratio rules say. Null if the size is not positive.
    /// </summary>
    Bitmap? Rasterize(int width, int height);
}

/// <summary>
/// Natural width, height and aspect ratio (width / height) of an image (CSS Images 3, §4.1). A raster image has all three;
/// an SVG with only a viewBox has just the ratio; an SVG without width, height and viewBox has none.
/// </summary>
public readonly record struct NaturalDimensions(float? Width, float? Height, float? AspectRatio);
