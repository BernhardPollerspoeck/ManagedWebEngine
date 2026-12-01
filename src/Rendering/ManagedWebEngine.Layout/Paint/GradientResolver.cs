using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// Resolves a computed gradient for a gradient box of a given size into a <see cref="GradientPaint"/> (CSS Images 3, §3):
/// the gradient line or ray, the colour stop fixup, hints turned into stops, and the stop offsets mapped onto 0..1.
/// </summary>
internal static class GradientResolver
{
    // Stops a colour hint is turned into, between its two colour stops.
    private const int HintSteps = 8;

    public static GradientPaint Resolve(Gradient gradient, Size box)
    {
        return gradient.Kind switch
        {
            GradientKind.Linear => Linear(gradient, box),
            GradientKind.Radial => Radial(gradient, box),
            _ => Conic(gradient, box),
        };
    }

    private static GradientPaint Linear(Gradient gradient, Size box)
    {
        // CSS Images 3, §3.1.1: the gradient line goes through the centre; its length makes the corners reach 0% and 100%.
        // "to <corner>": the 50% line runs through the two other corners (the magic corners).
        var corner = MathF.Atan2(box.Height, box.Width) * 180 / MathF.PI;
        var degrees = gradient.Corner switch
        {
            GradientCorner.TopRight => corner,
            GradientCorner.BottomRight => 180 - corner,
            GradientCorner.BottomLeft => 180 + corner,
            GradientCorner.TopLeft => 360 - corner,
            _ => gradient.Angle,
        };
        var radians = degrees * MathF.PI / 180;
        var direction = new Point(MathF.Sin(radians), -MathF.Cos(radians));
        var length = MathF.Abs(box.Width * direction.X) + MathF.Abs(box.Height * direction.Y);
        var (stops, first, last) = Stops(gradient, length);
        var center = new Point(box.Width / 2, box.Height / 2);
        var start = -length / 2;
        return new GradientPaint(GradientPaintKind.Linear, stops, gradient.Repeating)
        {
            Start = new Point(center.X + direction.X * (start + first), center.Y + direction.Y * (start + first)),
            End = new Point(center.X + direction.X * (start + last), center.Y + direction.Y * (start + last)),
        };
    }

    private static GradientPaint Radial(Gradient gradient, Size box)
    {
        var cx = Resolve(gradient.CenterX, box.Width);
        var cy = Resolve(gradient.CenterY, box.Height);
        var radii = EndingShape(gradient, box, cx, cy);
        var rx = Math.Max(radii.Width, 0.0001f);
        var ry = Math.Max(radii.Height, 0.0001f);

        // The gradient ray runs from the centre to the right; its length is the horizontal radius.
        var (stops, first, last) = Stops(gradient, rx);
        if (first < 0)
        {
            // A negative radius: repeating gradients move the first period up, plain ones start at the centre.
            var period = last - first;
            first = gradient.Repeating && period > 0 ? first + MathF.Ceiling(-first / period) * period : 0;
            last = gradient.Repeating && period > 0 ? first + period : Math.Max(last, 0.0001f);
        }

        var scale = last / rx;
        return new GradientPaint(GradientPaintKind.Radial, stops, gradient.Repeating)
        {
            Start = new Point(cx, cy),
            Radii = new Size(rx * scale, ry * scale),
            From = last > 0 ? first / last : 0,
        };
    }

    private static GradientPaint Conic(Gradient gradient, Size box)
    {
        // Positions are percentages of the full turn: the "line" is 360 degrees long.
        var (stops, first, last) = Stops(gradient, 360);
        var center = new Point(Resolve(gradient.CenterX, box.Width), Resolve(gradient.CenterY, box.Height));
        if (gradient.Repeating)
        {
            // The stops repeat with the period between the first and the last stop.
            return new GradientPaint(GradientPaintKind.Conic, stops, true) { Start = center, From = gradient.Angle + first, To = gradient.Angle + last };
        }

        // A plain gradient spans the whole turn from its "from" angle, so the part before the first stop gets the first colour.
        var span = last - first;
        var turn = new GradientColorStop[stops.Length];
        for (var i = 0; i < stops.Length; i++)
        {
            turn[i] = stops[i] with { Offset = Math.Clamp((first + stops[i].Offset * span) / 360, 0, 1) };
        }

        return new GradientPaint(GradientPaintKind.Conic, turn, false) { Start = center, From = gradient.Angle, To = gradient.Angle + 360 };
    }

    /// <summary>CSS Images 3, §3.2.2: the radii of the ending shape.</summary>
    private static Size EndingShape(Gradient gradient, Size box, float cx, float cy)
    {
        var left = MathF.Abs(cx);
        var right = MathF.Abs(box.Width - cx);
        var top = MathF.Abs(cy);
        var bottom = MathF.Abs(box.Height - cy);
        var circle = gradient.Shape == RadialShape.Circle;
        switch (gradient.Extent)
        {
            case RadialExtent.Explicit:
                return circle
                    ? new Size(Resolve(gradient.SizeX, box.Width), Resolve(gradient.SizeX, box.Width))
                    : new Size(Resolve(gradient.SizeX, box.Width), Resolve(gradient.SizeY, box.Height));
            case RadialExtent.ClosestSide or RadialExtent.FarthestSide:
                var closest = gradient.Extent == RadialExtent.ClosestSide;
                var sx = closest ? Math.Min(left, right) : Math.Max(left, right);
                var sy = closest ? Math.Min(top, bottom) : Math.Max(top, bottom);
                if (circle)
                {
                    var r = closest ? Math.Min(sx, sy) : Math.Max(sx, sy);
                    return new Size(r, r);
                }

                return new Size(sx, sy);
            default:
                var nearCorner = gradient.Extent == RadialExtent.ClosestCorner;
                var dx = nearCorner ? Math.Min(left, right) : Math.Max(left, right);
                var dy = nearCorner ? Math.Min(top, bottom) : Math.Max(top, bottom);
                if (circle)
                {
                    var r = MathF.Sqrt(dx * dx + dy * dy);
                    return new Size(r, r);
                }

                // The ellipse keeps the aspect ratio of the matching side ellipse and passes through the corner.
                if (dx <= 0 || dy <= 0)
                {
                    return new Size(dx, dy);
                }

                return new Size(dx * MathF.Sqrt(2), dy * MathF.Sqrt(2));
        }
    }

    /// <summary>
    /// The colour stop fixup (CSS Images 3, §3.5.1) on a line of the given length, hints expanded into stops (CSS Images 4,
    /// §3.5.3), and the offsets mapped so that the first stop is 0 and the last 1. Returns the first and last position on the line.
    /// </summary>
    private static (GradientColorStop[] Stops, float First, float Last) Stops(Gradient gradient, float length)
    {
        var source = gradient.Stops;
        var count = source.Count;
        var positions = new float?[count];
        for (var i = 0; i < count; i++)
        {
            positions[i] = source[i].Position is { } p ? Resolve(p, length) : null;
        }

        var lastColor = -1;
        var firstColor = -1;
        for (var i = 0; i < count; i++)
        {
            if (!source[i].IsHint)
            {
                firstColor = firstColor < 0 ? i : firstColor;
                lastColor = i;
            }
        }

        if (firstColor < 0)
        {
            return ([new GradientColorStop(0, default), new GradientColorStop(1, default)], 0, Math.Max(length, 0.0001f));
        }

        positions[firstColor] ??= 0;
        positions[lastColor] ??= length;

        // A position below an earlier one is raised to it.
        var max = float.NegativeInfinity;
        for (var i = 0; i < count; i++)
        {
            if (positions[i] is { } p)
            {
                max = Math.Max(max, p);
                positions[i] = max;
            }
        }

        // Colour stops without a position are spread evenly between their positioned neighbours.
        for (var i = 0; i < count; i++)
        {
            if (positions[i] is not null)
            {
                continue;
            }

            var end = i;
            while (positions[end] is null)
            {
                end++;
            }

            var before = positions[i - 1]!.Value;
            var after = positions[end]!.Value;
            for (var j = i; j < end; j++)
            {
                positions[j] = before + (after - before) * (j - i + 1) / (end - i + 1);
            }
        }

        var stops = new List<(float Position, Color Color)>();
        for (var i = 0; i < count; i++)
        {
            if (!source[i].IsHint)
            {
                stops.Add((positions[i]!.Value, source[i].Color));
                continue;
            }

            // A hint between the colour stops before and after it: the midpoint of the transition moves to the hint.
            var (p0, c0) = stops[^1];
            var p1 = positions[i + 1]!.Value;
            var c1 = source[i + 1].Color;
            var hint = positions[i]!.Value;
            if (p1 <= p0)
            {
                continue;
            }

            var h = (hint - p0) / (p1 - p0);
            for (var step = 1; step < HintSteps; step++)
            {
                var t = (float)step / HintSteps;
                var weight = h <= 0 ? 1 : h >= 1 ? 0 : MathF.Pow(t, MathF.Log(0.5f) / MathF.Log(h));
                stops.Add((p0 + (p1 - p0) * t, Mix(c0, c1, weight)));
            }
        }

        var first = stops[0].Position;
        var last = stops[^1].Position;
        var span = last - first;
        if (span <= 0)
        {
            // All stops at one place: a hard switch from the first to the last colour.
            last = first + 0.0001f;
            span = last - first;
        }

        var result = new GradientColorStop[stops.Count];
        for (var i = 0; i < stops.Count; i++)
        {
            result[i] = new GradientColorStop(Math.Clamp((stops[i].Position - first) / span, 0, 1), stops[i].Color);
        }

        return (result, first, last);
    }

    /// <summary>Interpolation in sRGB with premultiplied alpha (CSS Images 4, §3.5.4).</summary>
    internal static Color Mix(Color from, Color to, float t)
    {
        var a0 = from.A / 255f;
        var a1 = to.A / 255f;
        var a = a0 + (a1 - a0) * t;
        if (a <= 0)
        {
            return new Color(0, 0, 0, 0);
        }

        byte Channel(byte c0, byte c1) => (byte)MathF.Round(Math.Clamp((c0 * a0 + (c1 * a1 - c0 * a0) * t) / a, 0, 255));
        return new Color(Channel(from.R, to.R), Channel(from.G, to.G), Channel(from.B, to.B), (byte)MathF.Round(a * 255));
    }

    private static float Resolve(LengthPercentage value, float basis) => value.IsPercentage ? value.Value / 100 * basis : value.Value;
}
