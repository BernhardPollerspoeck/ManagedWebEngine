using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Paint;

/// <summary>
/// The 2D canvas backend (HTML, §4.12.5.1, CanvasRenderingContext2D): creates the bitmap of a &lt;canvas&gt; that scripts
/// draw on. Core keeps one surface per canvas element and hands its pixels to the image cache, so the display list draws
/// a canvas like an image. Synchronous, engine thread only.
/// </summary>
public interface ICanvas2DBackend
{
    /// <summary>
    /// A transparent black bitmap of <paramref name="width"/> by <paramref name="height"/> pixels (either may be 0, then
    /// nothing is drawn); text is resolved by <paramref name="fonts"/> and shaped by <paramref name="shaper"/>.
    /// </summary>
    ICanvas2DSurface CreateSurface(int width, int height, IFontSystem fonts, ITextShaper shaper);
}

/// <summary>
/// The bitmap of one canvas. The context's state (styles, line and text settings, shadows, transform) comes with each call
/// as a <see cref="CanvasDrawState"/>; the surface itself keeps only the clipping region, saved and restored with
/// <see cref="Save"/> and <see cref="Restore"/>. Coordinates are canvas pixels before the call's transform.
/// </summary>
public interface ICanvas2DSurface : IDisposable
{
    int Width { get; }

    int Height { get; }

    /// <summary>Pushes the clipping region.</summary>
    void Save();

    /// <summary>Pops the clipping region; ignored with nothing saved.</summary>
    void Restore();

    /// <summary>Clears the bitmap to transparent black and drops the clipping region and every saved one.</summary>
    void Reset();

    /// <summary>Fills the path with <see cref="CanvasDrawState.Style"/> (fill(), fillRect()).</summary>
    void Fill(CanvasPath path, CanvasFillRule rule, CanvasDrawState state);

    /// <summary>Strokes the path with <see cref="CanvasDrawState.Style"/> and the line settings (stroke(), strokeRect()).</summary>
    void Stroke(CanvasPath path, CanvasDrawState state);

    /// <summary>Intersects the clipping region with the path, mapped by <paramref name="transform"/>.</summary>
    void Clip(CanvasPath path, CanvasFillRule rule, Matrix2D transform);

    /// <summary>clearRect(): the rectangle, mapped by <paramref name="transform"/> and clipped, becomes transparent black.</summary>
    void ClearRect(Rect rect, Matrix2D transform);

    /// <summary>
    /// fillText() and strokeText(): the text shaped in <see cref="CanvasDrawState.Font"/>, placed at (x, y) by the text
    /// alignment and baseline, squeezed horizontally to <paramref name="maxWidth"/> if it is wider.
    /// </summary>
    void DrawText(string text, float x, float y, float? maxWidth, bool stroke, CanvasDrawState state);

    /// <summary>measureText(): the metrics of the text in the state's font, relative to the alignment point.</summary>
    CanvasTextMetrics MeasureText(string text, CanvasDrawState state);

    /// <summary>drawImage(): the <paramref name="source"/> rectangle of the image drawn into <paramref name="destination"/>.</summary>
    void DrawImage(Bitmap image, Rect source, Rect destination, CanvasDrawState state);

    /// <summary>
    /// getImageData(): the pixels of the rectangle as RGBA8 with straight alpha, rows top to bottom; pixels outside the
    /// bitmap are transparent black.
    /// </summary>
    byte[] GetImageData(int x, int y, int width, int height);

    /// <summary>
    /// putImageData(): writes the <paramref name="dirty"/> part of RGBA8 straight-alpha pixels (<paramref name="width"/> by
    /// <paramref name="height"/>) with their top left corner at (dx, dy), ignoring transform, clip, alpha and compositing.
    /// </summary>
    void PutImageData(ReadOnlySpan<byte> rgba, int width, int height, int dx, int dy, PixelRect dirty);

    /// <summary>The current pixels (BGRA8 premultiplied), for the image cache and for drawing this canvas elsewhere.</summary>
    Bitmap Snapshot();

    /// <summary>The current pixels as a PNG file (toDataURL(), toBlob()).</summary>
    byte[] EncodePng();

    /// <summary>isPointInPath(): whether the point (canvas pixels) is inside the path mapped by <paramref name="transform"/>.</summary>
    bool IsPointInPath(CanvasPath path, float x, float y, CanvasFillRule rule, Matrix2D transform);

    /// <summary>isPointInStroke(): whether the point is inside the stroke of the path with the state's line settings.</summary>
    bool IsPointInStroke(CanvasPath path, float x, float y, CanvasDrawState state);
}

/// <summary>A rectangle in whole pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height);

/// <summary>A path of the canvas API (the current default path or a Path2D), as the commands that built it.</summary>
public sealed record CanvasPath(IReadOnlyList<CanvasPathCommand> Commands);

public abstract record CanvasPathCommand;

public sealed record CanvasMoveTo(float X, float Y) : CanvasPathCommand;

public sealed record CanvasLineTo(float X, float Y) : CanvasPathCommand;

public sealed record CanvasQuadraticCurveTo(float Cx, float Cy, float X, float Y) : CanvasPathCommand;

public sealed record CanvasBezierCurveTo(float C1x, float C1y, float C2x, float C2y, float X, float Y) : CanvasPathCommand;

/// <summary>arcTo(): a straight line and an arc of <paramref name="Radius"/> tangent to both lines.</summary>
public sealed record CanvasArcTo(float X1, float Y1, float X2, float Y2, float Radius) : CanvasPathCommand;

/// <summary>arc() and ellipse(): angles in radians, clockwise from the positive x axis unless counter-clockwise.</summary>
public sealed record CanvasEllipse(float X, float Y, float RadiusX, float RadiusY, float Rotation, float StartAngle, float EndAngle,
    bool CounterClockwise) : CanvasPathCommand;

public sealed record CanvasRectangle(float X, float Y, float Width, float Height) : CanvasPathCommand;

/// <summary>roundRect(): the radii of the corners top left, top right, bottom right and bottom left.</summary>
public sealed record CanvasRoundRectangle(Rect Rect, CornerRadii Radii) : CanvasPathCommand;

public sealed record CanvasClosePath : CanvasPathCommand;

/// <summary>A path added to another (Path2D.addPath()), mapped by <paramref name="Transform"/>.</summary>
public sealed record CanvasAddPath(CanvasPath Path, Matrix2D Transform) : CanvasPathCommand;

public enum CanvasFillRule : byte { NonZero, EvenOdd }

/// <summary>
/// The state of the context that a drawing call uses. <see cref="Style"/> is the fill style for fills and fillText, the
/// stroke style for strokes and strokeText (unused by drawImage).
/// </summary>
public sealed record CanvasDrawState
{
    public Matrix2D Transform { get; init; } = Matrix2D.Identity;

    public CanvasStyle Style { get; init; } = new CanvasColor(new Color(0, 0, 0, 255));

    public float GlobalAlpha { get; init; } = 1;

    public CanvasCompositeOperation Composite { get; init; }

    public float LineWidth { get; init; } = 1;

    public CanvasLineCap LineCap { get; init; }

    public CanvasLineJoin LineJoin { get; init; }

    public float MiterLimit { get; init; } = 10;

    /// <summary>setLineDash(): already of even length; empty for solid lines.</summary>
    public IReadOnlyList<float> LineDash { get; init; } = [];

    public float LineDashOffset { get; init; }

    public Color ShadowColor { get; init; }

    public float ShadowBlur { get; init; }

    public float ShadowOffsetX { get; init; }

    public float ShadowOffsetY { get; init; }

    public CanvasFont Font { get; init; } = CanvasFont.Default;

    public CanvasTextAlign TextAlign { get; init; }

    public CanvasTextBaseline TextBaseline { get; init; }

    public TextDirection Direction { get; init; }

    public bool ImageSmoothing { get; init; } = true;
}

/// <summary>The font of a context: the CSS font shorthand, parsed.</summary>
public sealed record CanvasFont(IReadOnlyList<string> Families, float SizePx, int Weight, FontSlant Slant)
{
    /// <summary>10px sans-serif.</summary>
    public static CanvasFont Default { get; } = new(["sans-serif"], 10, 400, FontSlant.Upright);
}

/// <summary>fillStyle and strokeStyle: a colour, a gradient or a pattern.</summary>
public abstract record CanvasStyle;

public sealed record CanvasColor(Color Color) : CanvasStyle;

/// <summary>createLinearGradient(): from (X0, Y0) at offset 0 to (X1, Y1) at offset 1.</summary>
public sealed record CanvasLinearGradient(float X0, float Y0, float X1, float Y1, IReadOnlyList<GradientColorStop> Stops) : CanvasStyle;

/// <summary>createRadialGradient(): the cone between the circles (X0, Y0, R0) at offset 0 and (X1, Y1, R1) at offset 1.</summary>
public sealed record CanvasRadialGradient(float X0, float Y0, float R0, float X1, float Y1, float R1, IReadOnlyList<GradientColorStop> Stops)
    : CanvasStyle;

/// <summary>createConicGradient(): around (X, Y), offset 0 at <paramref name="StartAngle"/> (radians from the x axis), clockwise.</summary>
public sealed record CanvasConicGradient(float StartAngle, float X, float Y, IReadOnlyList<GradientColorStop> Stops) : CanvasStyle;

/// <summary>createPattern(): the image repeated as <paramref name="Repeat"/> says, mapped by <paramref name="Transform"/> (setTransform()).</summary>
public sealed record CanvasPattern(Bitmap Image, TileRepeat Repeat, Matrix2D Transform) : CanvasStyle;

/// <summary>globalCompositeOperation (Compositing and Blending 1): the Porter-Duff operators and the blend modes.</summary>
public enum CanvasCompositeOperation : byte
{
    SourceOver, SourceIn, SourceOut, SourceAtop, DestinationOver, DestinationIn, DestinationOut, DestinationAtop, Lighter, Copy,
    Xor, Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight, Difference, Exclusion, Hue,
    Saturation, Color, Luminosity,
}

public enum CanvasLineCap : byte { Butt, Round, Square }

public enum CanvasLineJoin : byte { Miter, Round, Bevel }

/// <summary>textAlign; Start and End follow the direction.</summary>
public enum CanvasTextAlign : byte { Start, End, Left, Right, Center }

public enum CanvasTextBaseline : byte { Alphabetic, Top, Hanging, Middle, Ideographic, Bottom }

/// <summary>TextMetrics: distances in canvas pixels from the alignment point (x right, ascents up, descents down).</summary>
public sealed record CanvasTextMetrics(float Width, float ActualBoundingBoxLeft, float ActualBoundingBoxRight,
    float FontBoundingBoxAscent, float FontBoundingBoxDescent, float ActualBoundingBoxAscent, float ActualBoundingBoxDescent,
    float EmHeightAscent, float EmHeightDescent, float HangingBaseline, float AlphabeticBaseline, float IdeographicBaseline);
