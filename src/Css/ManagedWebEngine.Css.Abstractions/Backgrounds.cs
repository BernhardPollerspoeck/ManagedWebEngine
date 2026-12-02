using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css;

/// <summary>
/// One computed background layer (CSS Backgrounds 3, §3): the image and the longhands that belong to it.
/// <see cref="ComputedStyle.BackgroundLayers"/> lists the layers top first, as written in CSS.
/// </summary>
public sealed record BackgroundLayer
{
    /// <summary>Every longhand at its initial value: no image, repeat, 0% 0%, auto, border-box clip, padding-box origin, scroll.</summary>
    public static BackgroundLayer Initial { get; } = new();

    /// <summary>Null = none.</summary>
    public StyleImage? Image { get; init; }
    public BackgroundRepeat Repeat { get; init; }
    public LengthPercentage PositionX { get; init; } = new(0, true);
    public LengthPercentage PositionY { get; init; } = new(0, true);
    public BackgroundSize Size { get; init; }

    /// <summary>background-clip: the painting area. <see cref="BackgroundBox.Text"/> paints only under the box's text.</summary>
    public BackgroundBox Clip { get; init; }

    /// <summary>background-origin: the positioning area (never <see cref="BackgroundBox.Text"/>).</summary>
    public BackgroundBox Origin { get; init; } = BackgroundBox.PaddingBox;
    public BackgroundAttachment Attachment { get; init; }
}

/// <summary>A computed &lt;image&gt;: a url() or a gradient.</summary>
public abstract record StyleImage;

public sealed record UrlImage(Url Url) : StyleImage;

/// <summary>
/// A computed gradient (CSS Images 3/4). One record for the three kinds; each kind reads only its own members.
/// Stops are in the order written, hints included; positions null where the author left them out.
/// Conic stop positions are percentages of the full turn (90deg is 25%).
/// </summary>
public sealed record Gradient(GradientKind Kind, bool Repeating, IReadOnlyList<GradientStop> Stops) : StyleImage
{
    /// <summary>Linear: the direction in degrees (0 = to top, clockwise; default to bottom). Conic: the "from" angle in degrees.</summary>
    public float Angle { get; init; } = 180;

    /// <summary>Linear "to &lt;corner&gt;": the direction depends on the box, so it is resolved at paint time; None uses <see cref="Angle"/>.</summary>
    public GradientCorner Corner { get; init; }

    /// <summary>Radial only.</summary>
    public RadialShape Shape { get; init; }

    /// <summary>Radial only; <see cref="RadialExtent.Explicit"/> uses <see cref="SizeX"/> and <see cref="SizeY"/> (a circle only SizeX).</summary>
    public RadialExtent Extent { get; init; }
    public LengthPercentage SizeX { get; init; }
    public LengthPercentage SizeY { get; init; }

    /// <summary>Radial and conic: the centre ("at"), in the gradient box.</summary>
    public LengthPercentage CenterX { get; init; } = new(50, true);
    public LengthPercentage CenterY { get; init; } = new(50, true);

    public bool Equals(Gradient? other) =>
        other is not null && Kind == other.Kind && Repeating == other.Repeating && Angle.Equals(other.Angle) && Corner == other.Corner
        && Shape == other.Shape && Extent == other.Extent && SizeX == other.SizeX && SizeY == other.SizeY
        && CenterX == other.CenterX && CenterY == other.CenterY && Stops.SequenceEqual(other.Stops);

    public override int GetHashCode() => HashCode.Combine(Kind, Repeating, Angle, Shape, Extent, Stops.Count);
}

/// <summary>A colour stop, or a colour hint (<see cref="IsHint"/>: only <see cref="Position"/> counts).</summary>
public readonly record struct GradientStop(Color Color, LengthPercentage? Position, bool IsHint = false);

public enum GradientKind : byte { Linear, Radial, Conic }

public enum GradientCorner : byte { None, TopLeft, TopRight, BottomRight, BottomLeft }

public enum RadialShape : byte { Ellipse, Circle }

public enum RadialExtent : byte { FarthestCorner, ClosestSide, ClosestCorner, FarthestSide, Explicit }

/// <summary>background-clip and background-origin.</summary>
public enum BackgroundBox : byte { BorderBox, PaddingBox, ContentBox, Text }

public enum BackgroundAttachment : byte { Scroll, Fixed }
