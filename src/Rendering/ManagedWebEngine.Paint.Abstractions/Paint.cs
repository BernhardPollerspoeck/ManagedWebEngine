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

public sealed record PushClip(Rect Rect, CornerRadii Radii) : DisplayItem;

public sealed record PopClip : DisplayItem;

public sealed record PushOpacity(float Opacity) : DisplayItem;

public sealed record PopOpacity : DisplayItem;

/// <summary>
/// The items up to the matching <see cref="PopTransform"/> are drawn through <paramref name="Matrix"/>: their coordinates
/// are mapped by it into the coordinates of the items around it (CSS transform, already composed with its origin).
/// </summary>
public sealed record PushTransform(Matrix2D Matrix) : DisplayItem;

public sealed record PopTransform : DisplayItem;

/// <summary>
/// A 2D affine matrix in CSS order: a point (x, y) maps to (A·x + C·y + E, B·x + D·y + F), as in CSS matrix(a, b, c, d, e, f).
/// </summary>
public readonly record struct Matrix2D(float A, float B, float C, float D, float E, float F)
{
    public static Matrix2D Identity { get; } = new(1, 0, 0, 1, 0, 0);

    public bool IsIdentity => this == Identity;

    public static Matrix2D Translation(float x, float y) => new(1, 0, 0, 1, x, y);

    /// <summary>The matrix that applies <paramref name="first"/> to a point, then <paramref name="second"/>.</summary>
    public static Matrix2D Then(Matrix2D first, Matrix2D second) => new(
        second.A * first.A + second.C * first.B,
        second.B * first.A + second.D * first.B,
        second.A * first.C + second.C * first.D,
        second.B * first.C + second.D * first.D,
        second.A * first.E + second.C * first.F + second.E,
        second.B * first.E + second.D * first.F + second.F);

    public Point Map(Point point) => new(A * point.X + C * point.Y + E, B * point.X + D * point.Y + F);

    /// <summary>The inverse matrix; false if the matrix is not invertible (for example scale(0)).</summary>
    public bool TryInvert(out Matrix2D inverse)
    {
        var determinant = A * D - B * C;
        if (determinant == 0 || !float.IsFinite(determinant))
        {
            inverse = Identity;
            return false;
        }

        inverse = new Matrix2D(D / determinant, -B / determinant, -C / determinant, A / determinant,
            (C * F - D * E) / determinant, (B * E - A * F) / determinant);
        return true;
    }
}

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
