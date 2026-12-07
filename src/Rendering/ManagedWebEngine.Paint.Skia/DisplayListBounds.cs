using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// The pre-pass of <see cref="SkiaPaintBackend.Render"/> (#1344): the device bounds of every item of a display list, so the
/// raster step skips what cannot reach the frame. For a draw item they cover everything it paints (shadow blur, stroke
/// widths, glyph overhang, anti-aliasing); for a push they cover what its whole group paints, up to the matching pop
/// (<see cref="End"/>). <see cref="Content"/> holds a group's bounds before its filter, the bounds of its layer. Bounds are
/// conservative: larger than what is painted, never smaller. Unknown items and anything under a perspective are unbounded.
/// </summary>
internal sealed class DisplayListBounds
{
    /// <summary>Bounds of what may paint anywhere: never culled, a layer without bounds.</summary>
    public static readonly SKRect Unbounded = new(-Huge, -Huge, Huge, Huge);

    private const float Huge = 1e9f;

    // Device pixels added around every item and clip: anti-aliased edges reach about one pixel beyond the geometry.
    private const float AntiAliasing = 1;

    private readonly Func<FontFaceId, SKRect?> _emBox;
    private readonly Dictionary<FontFaceId, SKRect?> _emBoxes = [];
    private readonly Stack<Frame> _frames = new();
    private SKRect[] _bounds = [];
    private SKRect[] _content = [];
    private int[] _end = [];
    private bool[] _backdrop = [];

    /// <param name="emBox">The extent of a face's glyphs around the pen in em (x min, top, x max, bottom), null for a face Skia cannot read.</param>
    public DisplayListBounds(Func<FontFaceId, SKRect?> emBox) => _emBox = emBox;

    /// <summary>The device bounds of the item at an index: of the item, or of the whole group of a push.</summary>
    public SKRect Bounds(int index) => _bounds[index];

    /// <summary>The device bounds of what a push's group draws before its filter, the bounds of its layer.</summary>
    public SKRect Content(int index) => _content[index];

    /// <summary>The index of the pop that closes a push (the list's length for an unclosed one); the index itself otherwise.</summary>
    public int End(int index) => _end[index];

    /// <summary>True when a group holds a backdrop, which reads the pixels below it: its layer must not be bounded.</summary>
    public bool HasBackdrop(int index) => _backdrop[index];

    /// <summary>Forgets the fonts' metrics, when the backend's typefaces are dropped.</summary>
    public void Clear() => _emBoxes.Clear();

    /// <summary>Computes the bounds of every item of <paramref name="items"/>, drawn with <paramref name="matrix"/> as the canvas's total matrix.</summary>
    public void Measure(IReadOnlyList<DisplayItem> items, SKMatrix matrix)
    {
        var count = items.Count;
        if (_bounds.Length < count)
        {
            var length = Math.Max(count, _bounds.Length * 2);
            _bounds = new SKRect[length];
            _content = new SKRect[length];
            _end = new int[length];
            _backdrop = new bool[length];
        }

        _frames.Clear();
        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            _end[i] = i;
            _backdrop[i] = false;
            _content[i] = SKRect.Empty;
            switch (item)
            {
                case PushClip or PushPathClip or PushGlyphClip or PushMask or PushOpacity or PushFilter or PushBlend
                    or PushTransform or PushTransform3D:
                    _end[i] = count;
                    _frames.Push(new Frame(i, matrix));
                    matrix = item switch
                    {
                        PushTransform transform => matrix.PreConcat(ToSk(transform.Matrix)),
                        PushTransform3D transform3D => matrix.PreConcat(ToSk(transform3D.Matrix)),
                        _ => matrix,
                    };
                    break;
                case PopClip or PopOpacity or PopTransform or PopFilter or PopBlend or PopMask:
                    // A pop closes whatever push is open, as the raster step does; one without a push is ignored there.
                    _bounds[i] = Unbounded;
                    if (_frames.Count > 0)
                    {
                        matrix = Close(items, i);
                    }

                    break;
                default:
                    var bounds = Device(matrix, LocalBounds(item));
                    _bounds[i] = bounds;
                    if (_frames.TryPeek(out var open))
                    {
                        open.Union = Union(open.Union, bounds);
                        open.Backdrop |= item is DrawBackdrop;
                    }

                    break;
            }
        }

        while (_frames.Count > 0)
        {
            Close(items, count);
        }
    }

    /// <summary>Closes the innermost open group at the pop <paramref name="pop"/>; returns the matrix around the group.</summary>
    private SKMatrix Close(IReadOnlyList<DisplayItem> items, int pop)
    {
        var frame = _frames.Pop();
        var push = frame.Push;
        _end[push] = pop;
        _content[push] = frame.Union;
        _backdrop[push] = frame.Backdrop;
        var bounds = items[push] switch
        {
            PushClip clip => Intersect(frame.Union, Device(frame.Matrix, ToSk(clip.Rect))),
            PushFilter filter => Filtered(frame.Union, filter.Filters, frame.Matrix),
            _ => frame.Union,
        };
        _bounds[push] = bounds;
        if (_frames.TryPeek(out var parent))
        {
            parent.Union = Union(parent.Union, bounds);
            parent.Backdrop |= frame.Backdrop;
        }

        return frame.Matrix;
    }

    /// <summary>The bounds of what an item paints in its own coordinates; null for an item of unknown extent.</summary>
    private SKRect? LocalBounds(DisplayItem item) => item switch
    {
        FillRect fill => ToSk(fill.Rect),
        FillRoundedRect fill => ToSk(fill.Rect),
        // The border is drawn inside its rectangle, dashes and dots too.
        DrawBorder border => ToSk(border.Rect),
        DrawGlyphs glyphs => GlyphBounds(glyphs.Font, glyphs.SizePx, glyphs.Origin, glyphs.Positions, glyphs.Synthesis),
        DrawLine line => LineBounds(line.From, line.To, line.Thickness),
        DrawImage image => ToSk(image.Destination),
        DrawImageTiled tiled => ToSk(tiled.Area),
        DrawGradient gradient => ToSk(gradient.Area),
        DrawBoxShadow shadow => ShadowBounds(shadow),
        DrawTextShadow shadow => Inflate(GlyphBounds(shadow.Font, shadow.SizePx, shadow.Origin, shadow.Positions, shadow.Synthesis),
            BlurReach(shadow.Blur)),
        DrawLineShadow shadow => Inflate(LineBounds(shadow.From, shadow.To, shadow.Thickness), BlurReach(shadow.Blur)),
        // The backdrop is drawn clipped to its rectangle.
        DrawBackdrop backdrop => ToSk(backdrop.Rect),
        _ => null,
    };

    /// <summary>
    /// The glyphs' pen positions grown by the face's extent around the pen (its bounding box from the font metrics), a
    /// margin for synthetic bold, and the slant of synthetic oblique.
    /// </summary>
    private SKRect GlyphBounds(FontFaceId font, float sizePx, Point origin, Point[] positions, FontSynthesis synthesis)
    {
        if (positions.Length == 0)
        {
            return SKRect.Empty;
        }

        var (minX, minY, maxX, maxY) = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
        foreach (var position in positions)
        {
            minX = Math.Min(minX, position.X);
            maxX = Math.Max(maxX, position.X);
            minY = Math.Min(minY, position.Y);
            maxY = Math.Max(maxY, position.Y);
        }

        // Em-relative extents; a face whose metrics say nothing gets a generous box.
        var (left, right, top, bottom) = (-1f, 2f, -2f, 1f);
        if (EmBox(font) is { } box && box.Right > box.Left && box.Bottom > box.Top)
        {
            (left, right, top, bottom) = (Math.Min(box.Left, 0), Math.Max(box.Right, 1), Math.Min(box.Top, -1), Math.Max(box.Bottom, 0.5f));
        }

        var margin = 0.1f * sizePx;
        if (synthesis.HasFlag(FontSynthesis.Oblique))
        {
            margin += 0.25f * (bottom - top) * sizePx;
        }

        return new SKRect(
            origin.X + minX + left * sizePx - margin,
            origin.Y + minY + top * sizePx - margin,
            origin.X + maxX + right * sizePx + margin,
            origin.Y + maxY + bottom * sizePx + margin);
    }

    private SKRect? EmBox(FontFaceId font)
    {
        if (!_emBoxes.TryGetValue(font, out var box))
        {
            box = _emBox(font);
            _emBoxes.Add(font, box);
        }

        return box;
    }

    /// <summary>A text decoration line: double lines and waves reach up to three thicknesses beside it.</summary>
    private static SKRect LineBounds(Point from, Point to, float thickness)
    {
        // Built grown: a horizontal or vertical line alone is an empty rectangle.
        var reach = 4 * Math.Max(thickness, 0.5f);
        return new SKRect(Math.Min(from.X, to.X) - reach, Math.Min(from.Y, to.Y) - reach, Math.Max(from.X, to.X) + reach, Math.Max(from.Y, to.Y) + reach);
    }

    /// <summary>An inset shadow stays inside its box; an outer one is the moved box, grown by spread and blur.</summary>
    private static SKRect ShadowBounds(DrawBoxShadow shadow)
    {
        var box = ToSk(shadow.Rect);
        if (shadow.Inset)
        {
            return box;
        }

        box.Offset(shadow.Offset.X, shadow.Offset.Y);
        return Inflate(box, Math.Max(shadow.Spread, 0) + BlurReach(shadow.Blur));
    }

    /// <summary>How far the Gaussian of a shadow's blur radius (sigma radius / 2) reaches: four sigma.</summary>
    private static float BlurReach(float blurRadius) => Math.Max(blurRadius, 0) * 2;

    /// <summary>The device bounds of a group drawn through its filters: blurs and drop shadows reach beyond its content.</summary>
    private static SKRect Filtered(SKRect content, IReadOnlyList<FilterOperation> filters, SKMatrix matrix)
    {
        if (IsEmpty(content) || IsUnbounded(content))
        {
            return content;
        }

        if (!IsAffine(matrix))
        {
            return Unbounded;
        }

        // The largest stretch of the matrix (at most its Frobenius norm): how far a length in the group's coordinates reaches on the device.
        var stretch = MathF.Sqrt(matrix.ScaleX * matrix.ScaleX + matrix.SkewX * matrix.SkewX + matrix.SkewY * matrix.SkewY + matrix.ScaleY * matrix.ScaleY);
        var bounds = content;
        foreach (var operation in filters)
        {
            switch (operation.Kind)
            {
                case FilterOperationKind.Blur when operation.Amount > 0:
                    bounds = Inflate(bounds, 4 * operation.Amount * stretch + AntiAliasing);
                    break;
                case FilterOperationKind.DropShadow:
                    var shadow = bounds;
                    shadow.Offset(matrix.ScaleX * operation.Offset.X + matrix.SkewX * operation.Offset.Y,
                        matrix.SkewY * operation.Offset.X + matrix.ScaleY * operation.Offset.Y);
                    bounds = Union(bounds, Inflate(shadow, 2 * Math.Max(operation.Amount, 0) * stretch + AntiAliasing));
                    break;
            }

            // The colour functions keep transparent pixels transparent: they do not grow the bounds.
        }

        return bounds;
    }

    /// <summary>Local bounds mapped to the device and grown by the anti-aliased edge; unbounded under a perspective.</summary>
    private static SKRect Device(SKMatrix matrix, SKRect? local)
    {
        if (local is not { } rect || !float.IsFinite(rect.Left) || !float.IsFinite(rect.Top) || !float.IsFinite(rect.Right)
            || !float.IsFinite(rect.Bottom) || !IsAffine(matrix))
        {
            return Unbounded;
        }

        if (IsEmpty(rect))
        {
            return SKRect.Empty;
        }

        return Inflate(matrix.MapRect(rect), AntiAliasing);
    }

    public static bool IsUnbounded(SKRect rect) => rect.Left <= -Huge / 2;

    public static bool IsEmpty(SKRect rect) => !(rect.Right > rect.Left && rect.Bottom > rect.Top);

    /// <summary>True when bounds lie wholly outside the device clip (empty bounds draw nothing).</summary>
    public static bool Misses(SKRect bounds, SKRectI clip) =>
        IsEmpty(bounds) || bounds.Right <= clip.Left || bounds.Left >= clip.Right || bounds.Bottom <= clip.Top || bounds.Top >= clip.Bottom;

    private static bool IsAffine(SKMatrix matrix) => matrix.Persp0 == 0 && matrix.Persp1 == 0 && matrix.Persp2 == 1;

    private static SKRect Union(SKRect a, SKRect b) =>
        IsEmpty(a) ? b : IsEmpty(b) ? a
            : new SKRect(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    private static SKRect Intersect(SKRect a, SKRect b)
    {
        var rect = new SKRect(Math.Max(a.Left, b.Left), Math.Max(a.Top, b.Top), Math.Min(a.Right, b.Right), Math.Min(a.Bottom, b.Bottom));
        return IsEmpty(rect) ? SKRect.Empty : rect;
    }

    private static SKRect Inflate(SKRect rect, float by) =>
        IsEmpty(rect) ? rect : new SKRect(rect.Left - by, rect.Top - by, rect.Right + by, rect.Bottom + by);

    // Sorted, as Skia sorts the rectangles it draws and clips to.
    private static SKRect ToSk(Rect rect) => SkiaPaintBackend.ToSk(rect).Standardized;

    internal static SKMatrix ToSk(Matrix2D m) => new(m.A, m.C, m.E, m.B, m.D, m.F, 0, 0, 1);

    // Flattened to the projective 3x3 matrix: the z row and column dropped (x, y and w stay).
    internal static SKMatrix ToSk(Matrix3D p) => new(p.M11, p.M21, p.M41, p.M12, p.M22, p.M42, p.M14, p.M24, p.M44);

    /// <summary>An open group: its push, the matrix around it and what its items paint so far.</summary>
    private sealed class Frame(int push, SKMatrix matrix)
    {
        public int Push { get; } = push;

        public SKMatrix Matrix { get; } = matrix;

        public SKRect Union { get; set; } = SKRect.Empty;

        public bool Backdrop { get; set; }
    }
}
