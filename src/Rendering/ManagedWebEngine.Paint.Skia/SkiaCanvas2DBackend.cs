using ManagedWebEngine.Text;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>The 2D canvas backend on Skia: CPU raster bitmaps in BGRA8 premultiplied (<see cref="SkiaCanvas2DSurface"/>).</summary>
public sealed class SkiaCanvas2DBackend : ICanvas2DBackend
{
    public ICanvas2DSurface CreateSurface(int width, int height, IFontSystem fonts, ITextShaper shaper) =>
        new SkiaCanvas2DSurface(width, height, fonts, shaper);
}
