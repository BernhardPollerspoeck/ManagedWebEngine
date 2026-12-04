namespace ManagedWebEngine.Css;

/// <summary>
/// A computed clip-path (CSS Masking 1, §5.1): a basic shape, a reference box, or both. A shape without a box uses the
/// border box; a box without a shape clips to that box, rounded by the border radii.
/// </summary>
public sealed record ClipPath(BasicShape? Shape, ShapeBox Box);

/// <summary>The reference box of clip-path. The SVG boxes (fill-box, stroke-box, view-box) compute to border-box for HTML boxes.</summary>
public enum ShapeBox : byte { BorderBox, PaddingBox, ContentBox, MarginBox }

/// <summary>A computed &lt;basic-shape&gt; (CSS Shapes 1, §3); lengths in CSS px, percentages of the reference box.</summary>
public abstract record BasicShape;

/// <summary>
/// inset(): the reference box moved in by the four offsets, with rounded corners. rect() and xywh() compute to it
/// (CSS Shapes 1, §3.1), so their offsets from the right and bottom edge can be calc() values.
/// </summary>
public sealed record InsetShape(LengthPercentage Top, LengthPercentage Right, LengthPercentage Bottom, LengthPercentage Left) : BasicShape
{
    public CornerRadius TopLeft { get; init; }
    public CornerRadius TopRight { get; init; }
    public CornerRadius BottomRight { get; init; }
    public CornerRadius BottomLeft { get; init; }
}

/// <summary>circle(): the radius (percentages of the reference box's normalised diagonal) and the centre.</summary>
public sealed record CircleShape(ShapeRadius Radius, LengthPercentage CenterX, LengthPercentage CenterY) : BasicShape;

/// <summary>ellipse(): the two radii (percentages of the reference box's width and height) and the centre.</summary>
public sealed record EllipseShape(ShapeRadius RadiusX, ShapeRadius RadiusY, LengthPercentage CenterX, LengthPercentage CenterY) : BasicShape;

/// <summary>polygon(): the vertices, percentages of the reference box's width (X) and height (Y).</summary>
public sealed record PolygonShape(ShapeFillRule FillRule, IReadOnlyList<ShapePoint> Points) : BasicShape
{
    public bool Equals(PolygonShape? other) => other is not null && FillRule == other.FillRule && Points.SequenceEqual(other.Points);

    public override int GetHashCode() => HashCode.Combine(FillRule, Points.Count);
}

/// <summary>path(): SVG path data in CSS px, relative to the reference box's top-left corner, as written.</summary>
public sealed record PathShape(ShapeFillRule FillRule, string Data) : BasicShape;

public readonly record struct ShapePoint(LengthPercentage X, LengthPercentage Y);

/// <summary>A &lt;shape-radius&gt;: a length or percentage, or the distance to the closest or farthest side.</summary>
public readonly record struct ShapeRadius(ShapeRadiusKind Kind, LengthPercentage Length);

public enum ShapeRadiusKind : byte { Length, ClosestSide, FarthestSide }

public enum ShapeFillRule : byte { NonZero, EvenOdd }

/// <summary>
/// One computed mask layer (CSS Masking 1, §7): the image and the longhands that belong to it.
/// <see cref="ComputedStyle.MaskLayers"/> lists the layers top first, as written in CSS.
/// </summary>
public sealed record MaskLayer
{
    /// <summary>Every longhand at its initial value: no image, repeat, 0% 0%, auto, border-box clip and origin, match-source, add.</summary>
    public static MaskLayer Initial { get; } = new();

    /// <summary>Null = none.</summary>
    public StyleImage? Image { get; init; }
    public BackgroundRepeat Repeat { get; init; }
    public LengthPercentage PositionX { get; init; } = new(0, true);
    public LengthPercentage PositionY { get; init; } = new(0, true);
    public BackgroundSize Size { get; init; }

    /// <summary>mask-clip: the painting area of the layer.</summary>
    public MaskBox Clip { get; init; }

    /// <summary>mask-origin: the positioning area (never <see cref="MaskBox.NoClip"/>).</summary>
    public MaskBox Origin { get; init; }
    public MaskMode Mode { get; init; }
    public MaskComposite Composite { get; init; }
}

/// <summary>mask-clip and mask-origin; the SVG boxes compute to border-box for HTML boxes.</summary>
public enum MaskBox : byte { BorderBox, PaddingBox, ContentBox, NoClip }

/// <summary>mask-mode. match-source is alpha for every image a mask layer can reference here (no SVG &lt;mask&gt;).</summary>
public enum MaskMode : byte { MatchSource, Alpha, Luminance }

/// <summary>mask-composite: how a layer combines with the layers below it.</summary>
public enum MaskComposite : byte { Add, Subtract, Intersect, Exclude }
