namespace ManagedWebEngine.Images;

/// <summary>Decodes images. Synchronous, CPU-bound; a broken image is not an exception.</summary>
public interface IImageDecoder
{
    /// <summary>Reads only the header: format and natural size. Null if the format is not recognised.</summary>
    ImageInfo? Probe(ReadOnlySpan<byte> data);

    /// <summary>Decodes the first frame. Null if the data is broken or the format unsupported.</summary>
    Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint);
}

/// <summary>Format: "png", "jpeg", "gif", "webp", "bmp", "ico".</summary>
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
