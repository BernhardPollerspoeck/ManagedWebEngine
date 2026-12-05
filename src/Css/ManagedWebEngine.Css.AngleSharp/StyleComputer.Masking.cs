namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>The computed clip-path (CSS Masking 1, §5.1): basic shapes with lengths in px, rect() and xywh() as inset().</summary>
internal static partial class StyleComputer
{
    private static ClipPath? ClipPathOf(CssValue value, Lengths lengths)
    {
        var (shapeValue, boxValue) = value switch
        {
            CssList { Items: [CssFunction function, CssKeyword keyword] } => (function, keyword),
            CssFunction function => (function, null),
            CssKeyword keyword => ((CssFunction?)null, keyword),
            _ => (null, null),
        };
        var box = ShapeBox.BorderBox;
        if (boxValue is not null)
        {
            if (Enum<ShapeBox>(boxValue) is not { } parsed)
            {
                return null;
            }

            box = parsed;
        }

        if (shapeValue is null)
        {
            return boxValue is null ? null : new ClipPath(null, box);
        }

        return BasicShapeOf(shapeValue, lengths) is { } shape ? new ClipPath(shape, box) : null;
    }

    private static BasicShape? BasicShapeOf(CssFunction function, Lengths lengths)
    {
        var args = function.Arguments;
        switch (function.Name)
        {
            case "inset" or "rect" or "xywh" when args.Count == 12:
            {
                var radii = new LengthPercentage[8];
                for (var i = 0; i < 8; i++)
                {
                    if (lengths.Lp(args[4 + i], nonNegative: true) is not { } radius)
                    {
                        return null;
                    }

                    radii[i] = radius;
                }

                LengthPercentage? Edge(int index, float auto) =>
                    args[index] is CssKeyword { Value: Keyword.Auto } ? new LengthPercentage(auto, true) : lengths.Lp(args[index]);
                if (Edge(0, 0) is not { } a || Edge(1, 100) is not { } b || Edge(2, 100) is not { } c || Edge(3, 0) is not { } d)
                {
                    return null;
                }

                var (top, right, bottom, left) = function.Name switch
                {
                    // rect(top right bottom left): right and bottom are measured from the left and top edges.
                    "rect" => (a, FromEnd(b), FromEnd(c), d),
                    // xywh(x y width height).
                    "xywh" => (b, FromEnd(Sum(a, c)), FromEnd(Sum(b, d)), a),
                    _ => (a, b, c, d),
                };
                return new InsetShape(top, right, bottom, left)
                {
                    TopLeft = new CornerRadius(radii[0], radii[4]),
                    TopRight = new CornerRadius(radii[1], radii[5]),
                    BottomRight = new CornerRadius(radii[2], radii[6]),
                    BottomLeft = new CornerRadius(radii[3], radii[7]),
                };
            }

            case "circle" when args.Count == 3:
                return ShapeRadiusOf(args[0], lengths) is { } r && lengths.Lp(args[1]) is { } cx && lengths.Lp(args[2]) is { } cy
                    ? new CircleShape(r, cx, cy)
                    : null;
            case "ellipse" when args.Count == 4:
                return ShapeRadiusOf(args[0], lengths) is { } rx && ShapeRadiusOf(args[1], lengths) is { } ry
                    && lengths.Lp(args[2]) is { } ex && lengths.Lp(args[3]) is { } ey
                    ? new EllipseShape(rx, ry, ex, ey)
                    : null;
            case "polygon" when args.Count >= 3 && args.Count % 2 == 1:
            {
                var points = new List<ShapePoint>((args.Count - 1) / 2);
                for (var i = 1; i < args.Count; i += 2)
                {
                    if (lengths.Lp(args[i]) is not { } x || lengths.Lp(args[i + 1]) is not { } y)
                    {
                        return null;
                    }

                    points.Add(new ShapePoint(x, y));
                }

                return new PolygonShape(FillRuleOf(args[0]), points);
            }

            case "path" when args is [var rule, CssString data]:
                return new PathShape(FillRuleOf(rule), data.Value);
            default:
                return null;
        }
    }

    private static ShapeFillRule FillRuleOf(CssValue value) =>
        value is CssKeyword { Value: Keyword.EvenOdd } ? ShapeFillRule.EvenOdd : ShapeFillRule.NonZero;

    private static ShapeRadius? ShapeRadiusOf(CssValue value, Lengths lengths) => value switch
    {
        CssKeyword { Value: Keyword.ClosestSide } => new ShapeRadius(ShapeRadiusKind.ClosestSide, default),
        CssKeyword { Value: Keyword.FarthestSide } => new ShapeRadius(ShapeRadiusKind.FarthestSide, default),
        _ when lengths.Lp(value, nonNegative: true) is { } length => new ShapeRadius(ShapeRadiusKind.Length, length),
        _ => null,
    };

    /// <summary>100% minus the value: an offset from the far edge.</summary>
    private static LengthPercentage FromEnd(LengthPercentage value) => value is { Calc: null, IsPercentage: true }
        ? new LengthPercentage(100 - value.Value, true)
        : new LengthPercentage(0, true) { Calc = new CalcSum(new CalcPercentage(100), new CalcProduct(CalcOf(value), -1)) };

    private static LengthPercentage Sum(LengthPercentage a, LengthPercentage b) => (a, b) switch
    {
        ({ Calc: null }, { Calc: null }) when a.IsPercentage == b.IsPercentage => new LengthPercentage(a.Value + b.Value, a.IsPercentage),
        _ => new LengthPercentage(0, true) { Calc = new CalcSum(CalcOf(a), CalcOf(b)) },
    };

    private static CalcNode CalcOf(LengthPercentage value) =>
        value.Calc ?? (value.IsPercentage ? new CalcPercentage(value.Value) : new CalcLength(value.Value, LengthUnit.Px));
}
