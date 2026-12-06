using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>A CPU raster surface in BGRA8 premultiplied, created by <see cref="SkiaPaintBackend.CreateSurface"/>.</summary>
public sealed class SkiaRenderSurface : IRenderSurface
{
    private readonly SKImageInfo _info;
    private SKSurface? _surface;
    private readonly SKCanvas? _pageCanvas;

    internal SkiaRenderSurface(PixelSize size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size.Height);
        _info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = SKSurface.Create(_info) ?? throw new InvalidOperationException($"Skia could not create a {size.Width}x{size.Height} surface.");
        Size = size;
    }

    // A page of a PDF document (#1301): its canvas draws into the document, it has no pixels.
    internal SkiaRenderSurface(SKCanvas pageCanvas, PixelSize size)
    {
        _pageCanvas = pageCanvas;
        Size = size;
    }

    public PixelSize Size { get; }

    /// <summary>True for the page of a PDF document, which is not cleared before a render.</summary>
    internal bool IsDocumentPage => _pageCanvas is not null;

    internal SKCanvas Canvas => _pageCanvas ?? Surface.Canvas;

    private SKSurface Surface => _surface ?? throw new ObjectDisposedException(nameof(SkiaRenderSurface));

    public unsafe void ReadPixels(Span<byte> destination, int stride)
    {
        if (_pageCanvas is not null)
        {
            throw new NotSupportedException("A PDF page has no pixels to read.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(stride, Size.Width * 4);
        ArgumentOutOfRangeException.ThrowIfLessThan((long)destination.Length, (long)stride * (Size.Height - 1) + Size.Width * 4, nameof(destination));
        fixed (byte* pixels = destination)
        {
            if (!Surface.ReadPixels(_info, (IntPtr)pixels, stride, 0, 0))
            {
                throw new InvalidOperationException("Skia could not read the surface's pixels.");
            }
        }
    }

    /// <summary>The surface's current pixels as a PNG file.</summary>
    public byte[] EncodePng()
    {
        using var image = Surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public void Dispose()
    {
        _surface?.Dispose();
        _surface = null;
    }
}
