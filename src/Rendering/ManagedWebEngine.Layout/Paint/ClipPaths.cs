using System.Globalization;
using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// clip-path (CSS Masking 1, §5.1): the outline of a box's basic shape in its reference box, for the paint phase's
/// <see cref="PushPathClip"/> and for hit testing, which tests the same outline.
/// </summary>
internal static class ClipPaths
{
    private const int CurveSegments = 16;

    /// <summary>The clip outline of the box at <paramref name="borderBox"/> (viewport space); null without clip-path.</summary>
    public static PaintPath? Of(BoxFragment box, Rect borderBox)
    {
        if (box.Style.ClipPath is not { } clipPath)
        {
            return null;
        }

        var kind = clipPath.Box switch
        {
            ShapeBox.PaddingBox => BackgroundBox.PaddingBox,
            ShapeBox.ContentBox => BackgroundBox.ContentBox,
            // The margin box is not kept on fragments: it falls back to the border box.
            _ => BackgroundBox.BorderBox,
        };
        var reference = PaintPhase.BoxOf(kind, borderBox, box.Border, box.Padding);
        return clipPath.Shape switch
        {
            null => RoundedRect(reference, PaintPhase.LayerRadii(kind, PaintPhase.Radii(box.Style, box.Size), box.Border, box.Padding)),
            InsetShape inset => Inset(inset, reference),
            CircleShape circle => Circle(circle, reference),
            EllipseShape ellipse => Ellipse(ellipse, reference),
            PolygonShape polygon => Polygon(polygon, reference),
            PathShape path => new PaintPath(SvgPath(path.Data, new Point(reference.X, reference.Y)), FillRule(path.FillRule)),
            _ => null,
        };
    }

    private static PaintPath Inset(InsetShape inset, Rect box)
    {
        var top = inset.Top.Resolve(box.Height);
        var left = inset.Left.Resolve(box.Width);
        var width = Math.Max(0, box.Width - left - inset.Right.Resolve(box.Width));
        var height = Math.Max(0, box.Height - top - inset.Bottom.Resolve(box.Height));
        var rect = new Rect(box.X + left, box.Y + top, width, height);
        Size Corner(CornerRadius radius) => new(Math.Max(0, radius.Horizontal.Resolve(rect.Width)), Math.Max(0, radius.Vertical.Resolve(rect.Height)));
        var tl = Corner(inset.TopLeft);
        var tr = Corner(inset.TopRight);
        var br = Corner(inset.BottomRight);
        var bl = Corner(inset.BottomLeft);

        // Overlapping radii shrink as for border-radius (CSS Backgrounds 3, §5.5).
        static float Ratio(float length, float sum) => sum > 0 ? length / sum : 1;
        var f = Math.Min(1, Math.Min(Math.Min(Ratio(width, tl.Width + tr.Width), Ratio(width, bl.Width + br.Width)),
            Math.Min(Ratio(height, tl.Height + bl.Height), Ratio(height, tr.Height + br.Height))));
        Size Scale(Size size) => size.Width * f > 0 && size.Height * f > 0 ? new Size(size.Width * f, size.Height * f) : default;
        return RoundedRect(rect, new CornerRadii(Scale(tl), Scale(tr), Scale(br), Scale(bl)));
    }

    private static PaintPath RoundedRect(Rect rect, CornerRadii radii)
    {
        float l = rect.X, t = rect.Y, r = rect.X + rect.Width, b = rect.Y + rect.Height;
        var commands = new List<PaintPathCommand> { new PathMoveTo(new Point(l + radii.TopLeft.Width, t)) };
        void Corner(Size radius, Point to)
        {
            if (radius != default)
            {
                commands.Add(new PathArcTo(radius, 0, false, true, to));
            }
        }

        commands.Add(new PathLineTo(new Point(r - radii.TopRight.Width, t)));
        Corner(radii.TopRight, new Point(r, t + radii.TopRight.Height));
        commands.Add(new PathLineTo(new Point(r, b - radii.BottomRight.Height)));
        Corner(radii.BottomRight, new Point(r - radii.BottomRight.Width, b));
        commands.Add(new PathLineTo(new Point(l + radii.BottomLeft.Width, b)));
        Corner(radii.BottomLeft, new Point(l, b - radii.BottomLeft.Height));
        commands.Add(new PathLineTo(new Point(l, t + radii.TopLeft.Height)));
        Corner(radii.TopLeft, new Point(l + radii.TopLeft.Width, t));
        commands.Add(new PathClose());
        return new PaintPath(commands, PaintFillRule.NonZero);
    }

    private static PaintPath Circle(CircleShape circle, Rect box)
    {
        var cx = circle.CenterX.Resolve(box.Width);
        var cy = circle.CenterY.Resolve(box.Height);
        var r = circle.Radius.Kind switch
        {
            ShapeRadiusKind.ClosestSide => Math.Min(Math.Min(cx, box.Width - cx), Math.Min(cy, box.Height - cy)),
            ShapeRadiusKind.FarthestSide => Math.Max(Math.Max(cx, box.Width - cx), Math.Max(cy, box.Height - cy)),
            // Percentages of the normalised diagonal (CSS Shapes 1, §3.1).
            _ => circle.Radius.Length.Resolve(MathF.Sqrt(box.Width * box.Width + box.Height * box.Height) / MathF.Sqrt(2)),
        };
        return EllipsePath(box.X + cx, box.Y + cy, Math.Max(0, r), Math.Max(0, r));
    }

    private static PaintPath Ellipse(EllipseShape ellipse, Rect box)
    {
        var cx = ellipse.CenterX.Resolve(box.Width);
        var cy = ellipse.CenterY.Resolve(box.Height);
        static float Radius(ShapeRadius radius, float center, float size) => radius.Kind switch
        {
            ShapeRadiusKind.ClosestSide => Math.Min(center, size - center),
            ShapeRadiusKind.FarthestSide => Math.Max(center, size - center),
            _ => radius.Length.Resolve(size),
        };
        return EllipsePath(box.X + cx, box.Y + cy, Math.Max(0, Radius(ellipse.RadiusX, cx, box.Width)),
            Math.Max(0, Radius(ellipse.RadiusY, cy, box.Height)));
    }

    private static PaintPath EllipsePath(float cx, float cy, float rx, float ry)
    {
        if (rx <= 0 || ry <= 0)
        {
            return new PaintPath([], PaintFillRule.NonZero);
        }

        var radii = new Size(rx, ry);
        return new PaintPath(
        [
            new PathMoveTo(new Point(cx + rx, cy)),
            new PathArcTo(radii, 0, false, true, new Point(cx - rx, cy)),
            new PathArcTo(radii, 0, false, true, new Point(cx + rx, cy)),
            new PathClose(),
        ], PaintFillRule.NonZero);
    }

    private static PaintPath Polygon(PolygonShape polygon, Rect box)
    {
        var commands = new List<PaintPathCommand>(polygon.Points.Count + 1);
        foreach (var point in polygon.Points)
        {
            var at = new Point(box.X + point.X.Resolve(box.Width), box.Y + point.Y.Resolve(box.Height));
            commands.Add(commands.Count == 0 ? new PathMoveTo(at) : new PathLineTo(at));
        }

        commands.Add(new PathClose());
        return new PaintPath(commands, FillRule(polygon.FillRule));
    }

    private static PaintFillRule FillRule(ShapeFillRule rule) => rule == ShapeFillRule.EvenOdd ? PaintFillRule.EvenOdd : PaintFillRule.NonZero;

    /// <summary>
    /// SVG path data (SVG 2, §9.3) as absolute commands moved by <paramref name="origin"/>. As SVG does, an error ends the
    /// path: the commands before it are kept.
    /// </summary>
    internal static List<PaintPathCommand> SvgPath(string data, Point origin)
    {
        var commands = new List<PaintPathCommand>();
        var reader = new PathReader(data);
        var current = new Point(0, 0);
        var start = current;
        Point? lastCubic = null, lastQuad = null;
        var command = '\0';
        while (true)
        {
            reader.SkipSeparators();
            if (reader.AtEnd)
            {
                break;
            }

            if (char.IsAsciiLetter(reader.Peek))
            {
                command = reader.Next();
            }
            else if (command is '\0' or 'Z' or 'z')
            {
                break;
            }

            var relative = char.IsAsciiLetterLower(command);
            var at = relative ? current : default;
            Point P(float x, float y) => new(at.X + x, at.Y + y);
            Point O(Point p) => new(p.X + origin.X, p.Y + origin.Y);
            var ok = true;
            switch (char.ToUpperInvariant(command))
            {
                case 'M':
                    if (ok = reader.Numbers(out var m, 2))
                    {
                        current = start = P(m[0], m[1]);
                        commands.Add(new PathMoveTo(O(current)));
                        // Further pairs after a moveto are linetos.
                        command = relative ? 'l' : 'L';
                    }

                    lastCubic = lastQuad = null;
                    break;
                case 'L':
                    if (ok = reader.Numbers(out var l, 2))
                    {
                        current = P(l[0], l[1]);
                        commands.Add(new PathLineTo(O(current)));
                    }

                    lastCubic = lastQuad = null;
                    break;
                case 'H':
                    if (ok = reader.Numbers(out var h, 1))
                    {
                        current = new Point(at.X + h[0], current.Y);
                        commands.Add(new PathLineTo(O(current)));
                    }

                    lastCubic = lastQuad = null;
                    break;
                case 'V':
                    if (ok = reader.Numbers(out var v, 1))
                    {
                        current = new Point(current.X, at.Y + v[0]);
                        commands.Add(new PathLineTo(O(current)));
                    }

                    lastCubic = lastQuad = null;
                    break;
                case 'C' or 'S':
                {
                    var smooth = char.ToUpperInvariant(command) == 'S';
                    if (ok = reader.Numbers(out var c, smooth ? 4 : 6))
                    {
                        var c1 = smooth ? (lastCubic is { } prev ? new Point(2 * current.X - prev.X, 2 * current.Y - prev.Y) : current) : P(c[0], c[1]);
                        var i = smooth ? 0 : 2;
                        var c2 = P(c[i], c[i + 1]);
                        current = P(c[i + 2], c[i + 3]);
                        commands.Add(new PathCubicTo(O(c1), O(c2), O(current)));
                        lastCubic = c2;
                        lastQuad = null;
                    }

                    break;
                }

                case 'Q' or 'T':
                {
                    var smooth = char.ToUpperInvariant(command) == 'T';
                    if (ok = reader.Numbers(out var q, smooth ? 2 : 4))
                    {
                        var control = smooth ? (lastQuad is { } prev ? new Point(2 * current.X - prev.X, 2 * current.Y - prev.Y) : current) : P(q[0], q[1]);
                        var i = smooth ? 0 : 2;
                        current = P(q[i], q[i + 1]);
                        commands.Add(new PathQuadTo(O(control), O(current)));
                        lastQuad = control;
                        lastCubic = null;
                    }

                    break;
                }

                case 'A':
                    if (ok = reader.Arc(out var rx, out var ry, out var rotation, out var large, out var sweep, out var x, out var y))
                    {
                        current = P(x, y);
                        commands.Add(new PathArcTo(new Size(Math.Abs(rx), Math.Abs(ry)), rotation, large, sweep, O(current)));
                    }

                    lastCubic = lastQuad = null;
                    break;
                case 'Z':
                    current = start;
                    commands.Add(new PathClose());
                    lastCubic = lastQuad = null;
                    break;
                default:
                    ok = false;
                    break;
            }

            if (!ok)
            {
                break;
            }
        }

        return commands;
    }

    /// <summary>Whether <paramref name="point"/> is inside the outline, by its fill rule (curves flattened).</summary>
    public static bool Contains(PaintPath path, Point point)
    {
        var winding = 0;
        var crossings = 0;
        foreach (var (a, b) in Edges(path))
        {
            if ((a.Y <= point.Y) == (b.Y <= point.Y))
            {
                continue;
            }

            var x = a.X + (point.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X);
            if (x > point.X)
            {
                crossings++;
                winding += b.Y > a.Y ? 1 : -1;
            }
        }

        return path.FillRule == PaintFillRule.EvenOdd ? crossings % 2 == 1 : winding != 0;
    }

    /// <summary>The edges of the flattened outline, every subpath closed.</summary>
    private static IEnumerable<(Point A, Point B)> Edges(PaintPath path)
    {
        var current = new Point(0, 0);
        var start = current;
        var edges = new List<(Point, Point)>();
        void Line(Point to)
        {
            edges.Add((current, to));
            current = to;
        }

        foreach (var command in path.Commands)
        {
            switch (command)
            {
                case PathMoveTo move:
                    Line(start);
                    current = start = move.To;
                    break;
                case PathLineTo line:
                    Line(line.To);
                    break;
                case PathQuadTo quad:
                {
                    var from = current;
                    for (var i = 1; i <= CurveSegments; i++)
                    {
                        var t = i / (float)CurveSegments;
                        var u = 1 - t;
                        Line(new Point(u * u * from.X + 2 * u * t * quad.Control.X + t * t * quad.To.X,
                            u * u * from.Y + 2 * u * t * quad.Control.Y + t * t * quad.To.Y));
                    }

                    break;
                }

                case PathCubicTo cubic:
                {
                    var from = current;
                    for (var i = 1; i <= CurveSegments; i++)
                    {
                        var t = i / (float)CurveSegments;
                        var u = 1 - t;
                        Line(new Point(
                            u * u * u * from.X + 3 * u * u * t * cubic.Control1.X + 3 * u * t * t * cubic.Control2.X + t * t * t * cubic.To.X,
                            u * u * u * from.Y + 3 * u * u * t * cubic.Control1.Y + 3 * u * t * t * cubic.Control2.Y + t * t * t * cubic.To.Y));
                    }

                    break;
                }

                case PathArcTo arc:
                    foreach (var point in ArcPoints(current, arc))
                    {
                        Line(point);
                    }

                    break;
                case PathClose:
                    Line(start);
                    break;
            }
        }

        Line(start);
        return edges;
    }

    /// <summary>The points of an SVG arc, by the endpoint-to-centre conversion of SVG 2, Appendix B.2.4.</summary>
    private static IEnumerable<Point> ArcPoints(Point from, PathArcTo arc)
    {
        double rx = Math.Abs(arc.Radii.Width), ry = Math.Abs(arc.Radii.Height);
        if (rx == 0 || ry == 0 || from == arc.To)
        {
            yield return arc.To;
            yield break;
        }

        var phi = arc.Rotation * Math.PI / 180;
        double cos = Math.Cos(phi), sin = Math.Sin(phi);
        double dx = (from.X - arc.To.X) / 2.0, dy = (from.Y - arc.To.Y) / 2.0;
        var x1 = cos * dx + sin * dy;
        var y1 = -sin * dx + cos * dy;
        var lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (lambda > 1)
        {
            rx *= Math.Sqrt(lambda);
            ry *= Math.Sqrt(lambda);
        }

        var numerator = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
        var denominator = rx * rx * y1 * y1 + ry * ry * x1 * x1;
        var factor = Math.Sqrt(Math.Max(0, numerator / denominator)) * (arc.LargeArc == arc.Sweep ? -1 : 1);
        var cxp = factor * rx * y1 / ry;
        var cyp = -factor * ry * x1 / rx;
        var cx = cos * cxp - sin * cyp + (from.X + arc.To.X) / 2.0;
        var cy = sin * cxp + cos * cyp + (from.Y + arc.To.Y) / 2.0;
        var theta1 = Math.Atan2((y1 - cyp) / ry, (x1 - cxp) / rx);
        var theta2 = Math.Atan2((-y1 - cyp) / ry, (-x1 - cxp) / rx);
        var delta = theta2 - theta1;
        if (arc.Sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }
        else if (!arc.Sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }

        for (var i = 1; i <= CurveSegments; i++)
        {
            var angle = theta1 + delta * i / CurveSegments;
            double ex = rx * Math.Cos(angle), ey = ry * Math.Sin(angle);
            yield return new Point((float)(cos * ex - sin * ey + cx), (float)(sin * ex + cos * ey + cy));
        }
    }

    /// <summary>Reads the numbers and flags of SVG path data.</summary>
    private sealed class PathReader(string data)
    {
        private int _index;

        public bool AtEnd => _index >= data.Length;

        public char Peek => data[_index];

        public char Next() => data[_index++];

        public void SkipSeparators()
        {
            while (_index < data.Length && (char.IsWhiteSpace(data[_index]) || data[_index] == ','))
            {
                _index++;
            }
        }

        public bool Numbers(out float[] numbers, int count)
        {
            numbers = new float[count];
            for (var i = 0; i < count; i++)
            {
                if (Number() is not { } number)
                {
                    return false;
                }

                numbers[i] = number;
            }

            return true;
        }

        public bool Arc(out float rx, out float ry, out float rotation, out bool large, out bool sweep, out float x, out float y)
        {
            rx = ry = rotation = x = y = 0;
            large = sweep = false;
            if (Number() is not { } a || Number() is not { } b || Number() is not { } c || Flag() is not { } d || Flag() is not { } e
                || Number() is not { } f || Number() is not { } g)
            {
                return false;
            }

            (rx, ry, rotation, large, sweep, x, y) = (a, b, c, d, e, f, g);
            return true;
        }

        private bool? Flag()
        {
            SkipSeparators();
            if (_index < data.Length && data[_index] is '0' or '1')
            {
                return data[_index++] == '1';
            }

            return null;
        }

        private float? Number()
        {
            SkipSeparators();
            var begin = _index;
            if (_index < data.Length && data[_index] is '+' or '-')
            {
                _index++;
            }

            var digits = false;
            var dot = false;
            while (_index < data.Length && (char.IsAsciiDigit(data[_index]) || (data[_index] == '.' && !dot)))
            {
                dot |= data[_index] == '.';
                digits |= data[_index] != '.';
                _index++;
            }

            if (digits && _index < data.Length && data[_index] is 'e' or 'E')
            {
                var mark = _index;
                _index++;
                if (_index < data.Length && data[_index] is '+' or '-')
                {
                    _index++;
                }

                if (_index < data.Length && char.IsAsciiDigit(data[_index]))
                {
                    while (_index < data.Length && char.IsAsciiDigit(data[_index]))
                    {
                        _index++;
                    }
                }
                else
                {
                    _index = mark;
                }
            }

            if (!digits)
            {
                _index = begin;
                return null;
            }

            return float.Parse(data.AsSpan(begin, _index - begin), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
