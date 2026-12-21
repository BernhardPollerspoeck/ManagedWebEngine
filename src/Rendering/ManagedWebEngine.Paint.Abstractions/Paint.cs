using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Paint;

/// <summary>
/// A flat list of drawing operations; plain data, so it can cross a process boundary unchanged. <see cref="Layers"/> holds
/// the compositor layers its <see cref="DrawLayer"/> items stand for (#1201); a list without layers draws as it is.
/// </summary>
public sealed record DisplayList(IReadOnlyList<DisplayItem> Items, Size ViewportCssPx)
{
    /// <summary>The layers of the frame, each referenced by exactly one <see cref="DrawLayer"/> item of the list or of another layer.</summary>
    public IReadOnlyList<CompositorLayer> Layers { get; init; } = [];
}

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
public sealed record DrawTextShadow(FontFaceId Font, float SizePx, Point Origin, ushort[] GlyphIds, Point[] Positions, Color Color, float Blur) : DisplayItem
{
    /// <summary>From the glyph run, as on <see cref="DrawGlyphs"/>: the shadow has the shape of the drawn glyphs.</summary>
    public FontSynthesis Synthesis { get; init; }
}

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

/// <summary>clip-path: clips to the path (anti-aliased) until the matching <see cref="PopClip"/>.</summary>
public sealed record PushPathClip(PaintPath Path) : DisplayItem;

/// <summary>
/// A closed outline for clipping and hit testing, in the coordinates of the items around it. Each
/// <see cref="PathMoveTo"/> starts a subpath; every subpath is closed for filling.
/// </summary>
public sealed record PaintPath(IReadOnlyList<PaintPathCommand> Commands, PaintFillRule FillRule)
{
    public bool Equals(PaintPath? other) => other is not null && FillRule == other.FillRule && Commands.SequenceEqual(other.Commands);

    public override int GetHashCode() => HashCode.Combine(FillRule, Commands.Count);
}

public abstract record PaintPathCommand;

public sealed record PathMoveTo(Point To) : PaintPathCommand;

public sealed record PathLineTo(Point To) : PaintPathCommand;

public sealed record PathQuadTo(Point Control, Point To) : PaintPathCommand;

public sealed record PathCubicTo(Point Control1, Point Control2, Point To) : PaintPathCommand;

/// <summary>An elliptical arc as in SVG path data (A): radii, x-axis rotation in degrees, the large-arc and sweep flags, the end point.</summary>
public sealed record PathArcTo(Size Radii, float Rotation, bool LargeArc, bool Sweep, Point To) : PaintPathCommand;

public sealed record PathClose : PaintPathCommand;

public enum PaintFillRule : byte { NonZero, EvenOdd }

/// <summary>
/// mask-image (CSS Masking 1, §7): the items up to the matching <see cref="PopMask"/> are drawn into a group, which is then
/// multiplied by the mask: the layers drawn from the last (bottom) to the first (top), each combined with the layers below
/// by its <see cref="MaskLayerPaint.Composite"/>.
/// </summary>
public sealed record PushMask(IReadOnlyList<MaskLayerPaint> Layers) : DisplayItem
{
    public bool Equals(PushMask? other) => other is not null && Layers.SequenceEqual(other.Layers);

    public override int GetHashCode() => Layers.Count;
}

public sealed record PopMask : DisplayItem;

/// <summary>
/// One mask layer: <paramref name="Image"/> is a <see cref="DrawImageTiled"/> or a <see cref="DrawGradient"/> already
/// sized, positioned and clipped to the layer's painting area; null is a transparent black layer (none, or an image
/// still loading). With <see cref="MaskLayerMode.Luminance"/> the luminance of the colours times their alpha is the mask
/// value, with <see cref="MaskLayerMode.Alpha"/> the alpha alone.
/// </summary>
public sealed record MaskLayerPaint(DisplayItem? Image, MaskLayerMode Mode, MaskCompositeMode Composite);

public enum MaskLayerMode : byte { Alpha, Luminance }

/// <summary>mask-composite: add is source-over, subtract source-out, intersect source-in, exclude xor.</summary>
public enum MaskCompositeMode : byte { Add, Subtract, Intersect, Exclude }

public sealed record PushOpacity(float Opacity) : DisplayItem;

public sealed record PopOpacity : DisplayItem;

/// <summary>
/// CSS filter (#1238): the items up to the matching <see cref="PopFilter"/> are drawn into a group, and the group is drawn
/// through <paramref name="Filters"/>, the first operation applied first. The result may reach beyond the items' bounds
/// (blur, drop-shadow): nothing is clipped but the clips around the group.
/// </summary>
public sealed record PushFilter(IReadOnlyList<FilterOperation> Filters) : DisplayItem;

public sealed record PopFilter : DisplayItem;

/// <summary>
/// CSS mix-blend-mode (#1238): the items up to the matching <see cref="PopBlend"/> are drawn into a group, and the group
/// is blended with what is drawn below it with <paramref name="Mode"/>. With <see cref="PaintBlendMode.Normal"/> it is an
/// isolated group (isolation: isolate): blended items inside it blend only with the group's own content.
/// </summary>
public sealed record PushBlend(PaintBlendMode Mode) : DisplayItem;

public sealed record PopBlend : DisplayItem;

/// <summary>
/// CSS backdrop-filter (#1238): what is drawn below this item within the innermost group around it (the backdrop root:
/// an opacity, filter or blend group, or the whole list) is drawn again through <paramref name="Filters"/>, clipped to
/// the rounded rectangle <paramref name="Rect"/> with <paramref name="Radii"/> (the element's border box). The element's
/// own items follow it.
/// </summary>
public sealed record DrawBackdrop(Rect Rect, CornerRadii Radii, IReadOnlyList<FilterOperation> Filters) : DisplayItem;

/// <summary>
/// One filter operation (Filter Effects 1, §13). <see cref="Amount"/>: Blur, the standard deviation in CSS px; HueRotate,
/// degrees; the others, the factor (1 is no change, except Grayscale, Invert and Sepia, where 0 is). DropShadow: the
/// shadow of the group's alpha moved by <see cref="Offset"/> in <see cref="Color"/>, blurred with a Gaussian of
/// sigma <see cref="Amount"/> / 2 (as box-shadow), drawn below the group.
/// </summary>
public readonly record struct FilterOperation(FilterOperationKind Kind, float Amount)
{
    public Point Offset { get; init; }
    public Color Color { get; init; }
}

public enum FilterOperationKind : byte { Blur, Brightness, Contrast, Grayscale, HueRotate, Invert, Opacity, Saturate, Sepia, DropShadow }

/// <summary>The blend modes of Compositing and Blending 1 (§10): the separable, then the non-separable ones.</summary>
public enum PaintBlendMode : byte
{
    Normal, Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight, Difference, Exclusion,
    Hue, Saturation, Color, Luminosity,
}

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

/// <summary>
/// The items up to the matching <see cref="PopTransform"/> are drawn through the 4x4 matrix <paramref name="Matrix"/>
/// (CSS 3D transform, already composed with its origin and the perspective of its parent), flattened: a point (x, y, 0)
/// maps to (x'/w', y'/w') in the coordinates of the items around it. The paint phase emits it only where the matrix is not
/// a 2D affine one; the 2D path stays <see cref="PushTransform"/>.
/// </summary>
public sealed record PushTransform3D(Matrix3D Matrix) : DisplayItem;

/// <summary>
/// A 4x4 matrix in the order of CSS matrix3d(m11, m12, ..., m44), column by column: a point (x, y, z, 1) maps to
/// x' = M11·x + M21·y + M31·z + M41, y' = M12·x + M22·y + M32·z + M42, z' = M13·x + M23·y + M33·z + M43 and
/// w' = M14·x + M24·y + M34·z + M44.
/// </summary>
public readonly record struct Matrix3D(
    float M11, float M12, float M13, float M14,
    float M21, float M22, float M23, float M24,
    float M31, float M32, float M33, float M34,
    float M41, float M42, float M43, float M44)
{
    public static Matrix3D Identity { get; } = new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    public bool IsIdentity => this == Identity;

    /// <summary>True if the matrix is a 2D affine one, the same as <see cref="ToMatrix2D"/>.</summary>
    public bool Is2D => M13 == 0 && M14 == 0 && M23 == 0 && M24 == 0 && M31 == 0 && M32 == 0 && M33 == 1 && M34 == 0
        && M43 == 0 && M44 == 1;

    /// <summary>The 2D part: exact if <see cref="Is2D"/>.</summary>
    public Matrix2D ToMatrix2D() => new(M11, M12, M21, M22, M41, M42);

    public static Matrix3D From(Matrix2D m) => new(m.A, m.B, 0, 0, m.C, m.D, 0, 0, 0, 0, 1, 0, m.E, m.F, 0, 1);

    public static Matrix3D Translation(float x, float y, float z) => new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1);

    /// <summary>perspective(d) (CSS Transforms 2, §13): the viewer at distance d in front of the z = 0 plane.</summary>
    public static Matrix3D Perspective(float distance) =>
        new(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -1 / Math.Max(distance, 1), 0, 0, 0, 1);

    /// <summary>The matrix that applies <paramref name="first"/> to a point, then <paramref name="second"/>.</summary>
    public static Matrix3D Then(Matrix3D first, Matrix3D second)
    {
        Span<float> a = stackalloc float[16];
        Span<float> b = stackalloc float[16];
        Span<float> r = stackalloc float[16];
        first.CopyTo(a);
        second.CopyTo(b);

        // Column-major: r = second · first.
        for (var column = 0; column < 4; column++)
        {
            for (var row = 0; row < 4; row++)
            {
                float sum = 0;
                for (var k = 0; k < 4; k++)
                {
                    sum += b[k * 4 + row] * a[column * 4 + k];
                }

                r[column * 4 + row] = sum;
            }
        }

        return FromSpan(r);
    }

    /// <summary>
    /// The matrix with its z row and column dropped (CSS Transforms 2, §5: flattening into the plane of the parent): a later
    /// matrix no longer sees the z of points mapped by it.
    /// </summary>
    public Matrix3D Flatten() => this with { M13 = 0, M23 = 0, M43 = 0, M31 = 0, M32 = 0, M34 = 0, M33 = 1 };

    /// <summary>The point (x, y, 0) mapped and divided by w (CSS px of the items around the transform).</summary>
    public Point Map(Point point)
    {
        var (x, y, _, w) = Map4(point);
        return w == 0 ? new Point(float.NaN, float.NaN) : new Point(x / w, y / w);
    }

    /// <summary>The point (x, y, 0, 1) mapped, without the division by w.</summary>
    public (float X, float Y, float Z, float W) Map4(Point point) => (
        M11 * point.X + M21 * point.Y + M41,
        M12 * point.X + M22 * point.Y + M42,
        M13 * point.X + M23 * point.Y + M43,
        M14 * point.X + M24 * point.Y + M44);

    /// <summary>
    /// The point of the z = 0 plane that <see cref="Map"/> draws at <paramref name="point"/>: the inverse of the flattened
    /// projection (hit testing); false if there is none (the plane is seen edge-on, or the point lies behind the viewer).
    /// </summary>
    public bool TryUnproject(Point point, out Point plane)
    {
        // The 3x3 projection of the plane: (x, y, 1) to (x', y', w').
        double a = M11, b = M21, c = M41, d = M12, e = M22, f = M42, g = M14, h = M24, i = M44;
        var cofactor0 = e * i - f * h;
        var cofactor1 = f * g - d * i;
        var cofactor2 = d * h - e * g;
        var determinant = a * cofactor0 + b * cofactor1 + c * cofactor2;
        plane = default;
        if (determinant == 0 || !double.IsFinite(determinant))
        {
            return false;
        }

        double x = point.X, y = point.Y;
        var px = (cofactor0 * x + (c * h - b * i) * y + (b * f - c * e)) / determinant;
        var py = (cofactor1 * x + (a * i - c * g) * y + (c * d - a * f)) / determinant;
        var pw = (cofactor2 * x + (b * g - a * h) * y + (a * e - b * d)) / determinant;
        if (pw <= 0 || !double.IsFinite(px / pw) || !double.IsFinite(py / pw))
        {
            return false;
        }

        plane = new Point((float)(px / pw), (float)(py / pw));
        return true;
    }

    /// <summary>The inverse matrix; false if the matrix is not invertible.</summary>
    public bool TryInvert(out Matrix3D inverse)
    {
        Span<float> m = stackalloc float[16];
        CopyTo(m);
        Span<double> inv = stackalloc double[16];
        inv[0] = m[5] * m[10] * m[15] - m[5] * m[11] * m[14] - m[9] * m[6] * m[15] + m[9] * m[7] * m[14] + m[13] * m[6] * m[11] - m[13] * m[7] * m[10];
        inv[4] = -m[4] * m[10] * m[15] + m[4] * m[11] * m[14] + m[8] * m[6] * m[15] - m[8] * m[7] * m[14] - m[12] * m[6] * m[11] + m[12] * m[7] * m[10];
        inv[8] = m[4] * m[9] * m[15] - m[4] * m[11] * m[13] - m[8] * m[5] * m[15] + m[8] * m[7] * m[13] + m[12] * m[5] * m[11] - m[12] * m[7] * m[9];
        inv[12] = -m[4] * m[9] * m[14] + m[4] * m[10] * m[13] + m[8] * m[5] * m[14] - m[8] * m[6] * m[13] - m[12] * m[5] * m[10] + m[12] * m[6] * m[9];
        inv[1] = -m[1] * m[10] * m[15] + m[1] * m[11] * m[14] + m[9] * m[2] * m[15] - m[9] * m[3] * m[14] - m[13] * m[2] * m[11] + m[13] * m[3] * m[10];
        inv[5] = m[0] * m[10] * m[15] - m[0] * m[11] * m[14] - m[8] * m[2] * m[15] + m[8] * m[3] * m[14] + m[12] * m[2] * m[11] - m[12] * m[3] * m[10];
        inv[9] = -m[0] * m[9] * m[15] + m[0] * m[11] * m[13] + m[8] * m[1] * m[15] - m[8] * m[3] * m[13] - m[12] * m[1] * m[11] + m[12] * m[3] * m[9];
        inv[13] = m[0] * m[9] * m[14] - m[0] * m[10] * m[13] - m[8] * m[1] * m[14] + m[8] * m[2] * m[13] + m[12] * m[1] * m[10] - m[12] * m[2] * m[9];
        inv[2] = m[1] * m[6] * m[15] - m[1] * m[7] * m[14] - m[5] * m[2] * m[15] + m[5] * m[3] * m[14] + m[13] * m[2] * m[7] - m[13] * m[3] * m[6];
        inv[6] = -m[0] * m[6] * m[15] + m[0] * m[7] * m[14] + m[4] * m[2] * m[15] - m[4] * m[3] * m[14] - m[12] * m[2] * m[7] + m[12] * m[3] * m[6];
        inv[10] = m[0] * m[5] * m[15] - m[0] * m[7] * m[13] - m[4] * m[1] * m[15] + m[4] * m[3] * m[13] + m[12] * m[1] * m[7] - m[12] * m[3] * m[5];
        inv[14] = -m[0] * m[5] * m[14] + m[0] * m[6] * m[13] + m[4] * m[1] * m[14] - m[4] * m[2] * m[13] - m[12] * m[1] * m[6] + m[12] * m[2] * m[5];
        inv[3] = -m[1] * m[6] * m[11] + m[1] * m[7] * m[10] + m[5] * m[2] * m[11] - m[5] * m[3] * m[10] - m[9] * m[2] * m[7] + m[9] * m[3] * m[6];
        inv[7] = m[0] * m[6] * m[11] - m[0] * m[7] * m[10] - m[4] * m[2] * m[11] + m[4] * m[3] * m[10] + m[8] * m[2] * m[7] - m[8] * m[3] * m[6];
        inv[11] = -m[0] * m[5] * m[11] + m[0] * m[7] * m[9] + m[4] * m[1] * m[11] - m[4] * m[3] * m[9] - m[8] * m[1] * m[7] + m[8] * m[3] * m[5];
        inv[15] = m[0] * m[5] * m[10] - m[0] * m[6] * m[9] - m[4] * m[1] * m[10] + m[4] * m[2] * m[9] + m[8] * m[1] * m[6] - m[8] * m[2] * m[5];
        var determinant = m[0] * inv[0] + m[1] * inv[4] + m[2] * inv[8] + m[3] * inv[12];
        if (determinant == 0 || !double.IsFinite(determinant))
        {
            inverse = Identity;
            return false;
        }

        Span<float> result = stackalloc float[16];
        for (var k = 0; k < 16; k++)
        {
            result[k] = (float)(inv[k] / determinant);
        }

        inverse = FromSpan(result);
        return true;
    }

    /// <summary>
    /// True if the back of the z = 0 plane faces the viewer (CSS Transforms 2, backface-visibility): the z of the plane's
    /// normal is negative after the matrix, which is where the inverse's M33 is negative.
    /// </summary>
    public bool IsBackFacing => TryInvert(out var inverse) && inverse.M33 < 0;

    /// <summary>The 16 values in CSS matrix3d order.</summary>
    public void CopyTo(Span<float> values)
    {
        values[0] = M11; values[1] = M12; values[2] = M13; values[3] = M14;
        values[4] = M21; values[5] = M22; values[6] = M23; values[7] = M24;
        values[8] = M31; values[9] = M32; values[10] = M33; values[11] = M34;
        values[12] = M41; values[13] = M42; values[14] = M43; values[15] = M44;
    }

    /// <summary>The matrix of 16 values in CSS matrix3d order.</summary>
    public static Matrix3D FromSpan(ReadOnlySpan<float> v) =>
        new(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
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

    /// <summary>
    /// Starts a PDF document written to <paramref name="output"/> (#1301), whose pages take display lists. The default
    /// throws <see cref="NotSupportedException"/>: a backend without PDF output.
    /// </summary>
    IPdfDocument CreatePdf(Stream output) => throw new NotSupportedException("This paint backend writes no PDF.");

    /// <summary>As <see cref="CreatePdf(Stream)"/>, with <paramref name="title"/> as the document's title in its metadata (#1455).</summary>
    IPdfDocument CreatePdf(Stream output, string title) => CreatePdf(output);
}

/// <summary>
/// A PDF document being written (#1301): one page after the other, each the surface of <see cref="BeginPage"/>, which takes
/// <see cref="IPaintBackend.Render"/> (or the compositor's Composite) of display lists in CSS px at device pixel ratio 1.
/// Glyph runs stay text (selectable and searchable), the rest is drawn as vectors where the backend can. Synchronous.
/// </summary>
public interface IPdfDocument : IDisposable
{
    /// <summary>Starts a page of <paramref name="sizeCssPx"/> (1 CSS px is 0.75 pt) and returns its surface; its pixels cannot be read.</summary>
    IRenderSurface BeginPage(Size sizeCssPx);

    /// <summary>A link annotation on the current page: <paramref name="rectCssPx"/> (page coordinates) opens <paramref name="url"/>.</summary>
    void AddLink(Rect rectCssPx, string url);

    /// <summary>Ends the current page.</summary>
    void EndPage();

    /// <summary>Writes the end of the document; the output is a complete PDF file after it.</summary>
    void Close();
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
