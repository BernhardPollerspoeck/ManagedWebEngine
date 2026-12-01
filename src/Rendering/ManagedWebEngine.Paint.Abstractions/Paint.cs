using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Paint;

/// <summary>A flat list of drawing operations; plain data, so it can cross a process boundary unchanged.</summary>
public sealed record DisplayList(IReadOnlyList<DisplayItem> Items, Size ViewportCssPx);

/// <summary>Coordinates: CSS px in viewport space (scroll already applied).</summary>
public abstract record DisplayItem;

public sealed record FillRect(Rect Rect, Color Color) : DisplayItem;

public sealed record FillRoundedRect(Rect Rect, CornerRadii Radii, Color Color) : DisplayItem;

public sealed record DrawBorder(Rect Rect, Edges Widths, BorderSide Top, BorderSide Right, BorderSide Bottom, BorderSide Left, CornerRadii Radii) : DisplayItem;

public sealed record DrawGlyphs(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color) : DisplayItem
{
    /// <summary>From the glyph run: bold drawn emboldened, oblique drawn skewed.</summary>
    public FontSynthesis Synthesis { get; init; }
}

/// <summary>Text decoration.</summary>
public sealed record DrawLine(Point From, Point To, float Thickness, Color Color, LineStyle Style) : DisplayItem;

public sealed record DrawImage(ImageId Image, Rect Source, Rect Destination, ImageSampling Sampling) : DisplayItem;

/// <summary>background-repeat: the image drawn into Tile, repeated as Repeat says, clipped to Area.</summary>
public sealed record DrawImageTiled(ImageId Image, Rect Area, Rect Tile, TileRepeat Repeat) : DisplayItem;

public sealed record PushClip(Rect Rect, CornerRadii Radii) : DisplayItem;

public sealed record PopClip : DisplayItem;

public sealed record PushOpacity(float Opacity) : DisplayItem;

public sealed record PopOpacity : DisplayItem;

public readonly record struct BorderSide(Color Color, BorderLineStyle Style);

public enum BorderLineStyle : byte { Solid, Dashed, Dotted, Double, Groove, Ridge, Inset, Outset }

/// <summary>The style of a text decoration line.</summary>
public enum LineStyle : byte { Solid, Double, Dotted, Dashed, Wavy }

public enum ImageSampling : byte { Smooth, Pixelated }

/// <summary>The axes along which a tiled image repeats.</summary>
public enum TileRepeat : byte { None, X, Y, Both }

/// <summary>Rasterizes display lists. Synchronous.</summary>
public interface IPaintBackend
{
    IRenderSurface CreateSurface(PixelSize size);

    /// <summary>Rasterizes the display list onto the surface, scaled by devicePixelRatio.</summary>
    void Render(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources);
}

public interface IRenderSurface : IDisposable
{
    PixelSize Size { get; }

    /// <summary>Copies the pixels as BGRA8, premultiplied alpha, rows top to bottom.</summary>
    void ReadPixels(Span<byte> destination, int stride);
}

/// <summary>Resolves ids at paint time; an unknown id throws <see cref="KeyNotFoundException"/>.</summary>
public interface IPaintResources
{
    /// <summary>From IFontSystem.</summary>
    FontFace GetFont(FontFaceId id);

    /// <summary>From Core's image cache.</summary>
    Bitmap GetImage(ImageId id);
}
