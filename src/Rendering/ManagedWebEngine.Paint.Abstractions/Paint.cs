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

public sealed record DrawGlyphs(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color) : DisplayItem;

/// <summary>Text decoration.</summary>
public sealed record DrawLine(Point From, Point To, float Thickness, Color Color, LineStyle Style) : DisplayItem;

public sealed record DrawImage(ImageId Image, Rect Source, Rect Destination, ImageSampling Sampling) : DisplayItem;

/// <summary>background-repeat: the image drawn into Tile, repeated as Repeat says, clipped to Area.</summary>
public sealed record DrawImageTiled(ImageId Image, Rect Area, Rect Tile, TileRepeat Repeat) : DisplayItem;

/// <summary>
/// One box-shadow (CSS Backgrounds 3, §7.1). Rect and Radii are the border box for an outer shadow, the padding box for an
/// inset one. The backend moves the shape by Offset, grows it by Spread (shrinks it for inset), blurs it with a Gaussian of
/// sigma Blur / 2, and paints an outer shadow only outside the border box, an inset one only inside the padding box.
/// </summary>
public sealed record DrawBoxShadow(Rect Rect, CornerRadii Radii, Point Offset, float Blur, float Spread, Color Color, bool Inset) : DisplayItem;

/// <summary>
/// One text-shadow (CSS Text Decoration 3, §4): the glyph run, already moved by the shadow offset, painted in the shadow
/// colour and blurred with a Gaussian of sigma Blur / 2.
/// </summary>
public sealed record DrawTextShadow(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color, float Blur) : DisplayItem;

/// <summary>
/// The text-shadow of a text decoration line (CSS Text Decoration 3, §4): the line, already moved by the shadow offset,
/// painted in the shadow colour and blurred with a Gaussian of sigma Blur / 2.
/// </summary>
public sealed record DrawLineShadow(Point From, Point To, float Thickness, Color Color, LineStyle Style, float Blur) : DisplayItem;

/// <summary>
/// A gradient background layer: the gradient drawn into Tile (its geometry relative to Tile's top-left corner),
/// repeated as Repeat says, clipped to Area. Colours interpolate in sRGB with premultiplied alpha.
/// </summary>
public sealed record DrawGradient(Rect Area, Rect Tile, TileRepeat Repeat, GradientPaint Gradient) : DisplayItem;

/// <summary>
/// A resolved gradient. Offsets of <see cref="Stops"/> run from 0 to 1 and never decrease (hard stops repeat an offset):
/// <list type="bullet">
/// <item>Linear: from <see cref="Start"/> (offset 0) to <see cref="End"/> (offset 1).</item>
/// <item>Radial: centre <see cref="Start"/>; offset 1 on the ellipse with <see cref="Radii"/>, offset 0 at
/// <see cref="From"/> times the radii (0 for a plain gradient).</item>
/// <item>Conic: centre <see cref="Start"/>; offset 0 at the angle <see cref="From"/>, offset 1 at <see cref="To"/>
/// (degrees, 0 = up, clockwise).</item>
/// </list>
/// Beyond offset 0 and 1 the end colours continue, or the stops repeat when <see cref="Repeating"/> is set.
/// </summary>
public sealed record GradientPaint(GradientPaintKind Kind, IReadOnlyList<GradientColorStop> Stops, bool Repeating)
{
    public Point Start { get; init; }
    public Point End { get; init; }
    public Size Radii { get; init; }
    public float From { get; init; }
    public float To { get; init; } = 360;
}

public readonly record struct GradientColorStop(float Offset, Color Color);

public enum GradientPaintKind : byte { Linear, Radial, Conic }

public sealed record PushClip(Rect Rect, CornerRadii Radii) : DisplayItem;

/// <summary>background-clip: text. Clips to the outlines of the glyph runs until the matching <see cref="PopClip"/>.</summary>
public sealed record PushGlyphClip(IReadOnlyList<DrawGlyphs> Runs) : DisplayItem;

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
