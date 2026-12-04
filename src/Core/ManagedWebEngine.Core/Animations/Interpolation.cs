using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Animations;

/// <summary>
/// The animatable properties of the computed style (CSS Values 4, §3; CSS Transitions 1, §2) and how each interpolates:
/// lengths and percentages (mixed ones as calc()), colours (premultiplied RGBA), numbers, transform lists (pairwise, or as
/// decomposed 2D matrices), shadow lists, filter lists, and visibility. Properties not listed here are not animated.
/// </summary>
internal static class Interpolation
{
    private static readonly Dictionary<PropertyId, AnimatableProperty> ById;
    private static readonly Dictionary<string, PropertyId[]> ByName;

    static Interpolation()
    {
        AnimatableProperty[] properties =
        [
            Number(PropertyId.Opacity, "opacity", s => s.Opacity, (s, v) => s with { Opacity = Math.Clamp(v, 0, 1) }, paintOnly: true),
            new(PropertyId.Visibility, "visibility", true,
                (a, b, p, s) => s with { Visibility = Visibility(a.Visibility, b.Visibility, p) }, (a, b) => a.Visibility == b.Visibility),
            Colour(PropertyId.Color, "color", s => s.Color, (s, v) => s with { Color = v }, paintOnly: false),
            Colour(PropertyId.BackgroundColor, "background-color", s => s.BackgroundColor, (s, v) => s with { BackgroundColor = v }),
            Colour(PropertyId.BorderTopColor, "border-top-color", s => s.BorderTopColor, (s, v) => s with { BorderTopColor = v }),
            Colour(PropertyId.BorderRightColor, "border-right-color", s => s.BorderRightColor, (s, v) => s with { BorderRightColor = v }),
            Colour(PropertyId.BorderBottomColor, "border-bottom-color", s => s.BorderBottomColor, (s, v) => s with { BorderBottomColor = v }),
            Colour(PropertyId.BorderLeftColor, "border-left-color", s => s.BorderLeftColor, (s, v) => s with { BorderLeftColor = v }),
            Colour(PropertyId.OutlineColor, "outline-color", s => s.OutlineColor, (s, v) => s with { OutlineColor = v }),
            Colour(PropertyId.TextDecorationColor, "text-decoration-color", s => s.TextDecorationColor, (s, v) => s with { TextDecorationColor = v }),
            Auto(PropertyId.Top, "top", s => s.Top, (s, v) => s with { Top = v }),
            Auto(PropertyId.Right, "right", s => s.Right, (s, v) => s with { Right = v }),
            Auto(PropertyId.Bottom, "bottom", s => s.Bottom, (s, v) => s with { Bottom = v }),
            Auto(PropertyId.Left, "left", s => s.Left, (s, v) => s with { Left = v }),
            Auto(PropertyId.Width, "width", s => s.Width, (s, v) => s with { Width = v }),
            Auto(PropertyId.Height, "height", s => s.Height, (s, v) => s with { Height = v }),
            Auto(PropertyId.MinWidth, "min-width", s => s.MinWidth, (s, v) => s with { MinWidth = v }),
            Auto(PropertyId.MinHeight, "min-height", s => s.MinHeight, (s, v) => s with { MinHeight = v }),
            Max(PropertyId.MaxWidth, "max-width", s => s.MaxWidth, (s, v) => s with { MaxWidth = v }),
            Max(PropertyId.MaxHeight, "max-height", s => s.MaxHeight, (s, v) => s with { MaxHeight = v }),
            Auto(PropertyId.MarginTop, "margin-top", s => s.MarginTop, (s, v) => s with { MarginTop = v }),
            Auto(PropertyId.MarginRight, "margin-right", s => s.MarginRight, (s, v) => s with { MarginRight = v }),
            Auto(PropertyId.MarginBottom, "margin-bottom", s => s.MarginBottom, (s, v) => s with { MarginBottom = v }),
            Auto(PropertyId.MarginLeft, "margin-left", s => s.MarginLeft, (s, v) => s with { MarginLeft = v }),
            Auto(PropertyId.FlexBasis, "flex-basis", s => s.FlexBasis, (s, v) => s with { FlexBasis = v }),
            Length(PropertyId.PaddingTop, "padding-top", s => s.PaddingTop, (s, v) => s with { PaddingTop = v }),
            Length(PropertyId.PaddingRight, "padding-right", s => s.PaddingRight, (s, v) => s with { PaddingRight = v }),
            Length(PropertyId.PaddingBottom, "padding-bottom", s => s.PaddingBottom, (s, v) => s with { PaddingBottom = v }),
            Length(PropertyId.PaddingLeft, "padding-left", s => s.PaddingLeft, (s, v) => s with { PaddingLeft = v }),
            Length(PropertyId.TextIndent, "text-indent", s => s.TextIndent, (s, v) => s with { TextIndent = v }),
            Length(PropertyId.RowGap, "row-gap", s => s.RowGap, (s, v) => s with { RowGap = v }),
            Length(PropertyId.ColumnGap, "column-gap", s => s.ColumnGap, (s, v) => s with { ColumnGap = v }),
            Number(PropertyId.BorderTopWidth, "border-top-width", s => s.BorderTopWidth, (s, v) => s with { BorderTopWidth = Math.Max(0, v) }),
            Number(PropertyId.BorderRightWidth, "border-right-width", s => s.BorderRightWidth, (s, v) => s with { BorderRightWidth = Math.Max(0, v) }),
            Number(PropertyId.BorderBottomWidth, "border-bottom-width", s => s.BorderBottomWidth, (s, v) => s with { BorderBottomWidth = Math.Max(0, v) }),
            Number(PropertyId.BorderLeftWidth, "border-left-width", s => s.BorderLeftWidth, (s, v) => s with { BorderLeftWidth = Math.Max(0, v) }),
            Number(PropertyId.FontSize, "font-size", s => s.FontSize, (s, v) => s with { FontSize = Math.Max(0, v) }),
            Number(PropertyId.LetterSpacing, "letter-spacing", s => s.LetterSpacing, (s, v) => s with { LetterSpacing = v }),
            Number(PropertyId.WordSpacing, "word-spacing", s => s.WordSpacing, (s, v) => s with { WordSpacing = v }),
            Number(PropertyId.FlexGrow, "flex-grow", s => s.FlexGrow, (s, v) => s with { FlexGrow = Math.Max(0, v) }),
            Number(PropertyId.FlexShrink, "flex-shrink", s => s.FlexShrink, (s, v) => s with { FlexShrink = Math.Max(0, v) }),
            Number(PropertyId.OutlineWidth, "outline-width", s => s.OutlineWidth, (s, v) => s with { OutlineWidth = Math.Max(0, v) }, paintOnly: true),
            Number(PropertyId.OutlineOffset, "outline-offset", s => s.OutlineOffset, (s, v) => s with { OutlineOffset = v }, paintOnly: true),
            Radius(PropertyId.BorderTopLeftRadius, "border-top-left-radius", s => s.BorderTopLeftRadius, (s, v) => s with { BorderTopLeftRadius = v }),
            Radius(PropertyId.BorderTopRightRadius, "border-top-right-radius", s => s.BorderTopRightRadius, (s, v) => s with { BorderTopRightRadius = v }),
            Radius(PropertyId.BorderBottomRightRadius, "border-bottom-right-radius", s => s.BorderBottomRightRadius, (s, v) => s with { BorderBottomRightRadius = v }),
            Radius(PropertyId.BorderBottomLeftRadius, "border-bottom-left-radius", s => s.BorderBottomLeftRadius, (s, v) => s with { BorderBottomLeftRadius = v }),
            new(PropertyId.BoxShadow, "box-shadow", true,
                (a, b, p, s) => s with { BoxShadow = Shadows(a.BoxShadow, b.BoxShadow, p) }, (a, b) => a.BoxShadow.SequenceEqual(b.BoxShadow)),
            new(PropertyId.TextShadow, "text-shadow", false,
                (a, b, p, s) => s with { TextShadow = Shadows(a.TextShadow, b.TextShadow, p) }, (a, b) => a.TextShadow.SequenceEqual(b.TextShadow)),
            new(PropertyId.Filter, "filter", true,
                (a, b, p, s) => s with { Filter = Filters(a.Filter, b.Filter, p) }, (a, b) => a.Filter.SequenceEqual(b.Filter)),
            new(PropertyId.Transform, "transform", true,
                (a, b, p, s) => s with { Transform = Transforms(a.Transform, b.Transform, p) }, (a, b) => a.Transform.SequenceEqual(b.Transform)),
            new(PropertyId.Translate, "translate", true,
                (a, b, p, s) => s with { Translate = a.Translate is null && b.Translate is null ? null : (TranslateTransform)Function(a.Translate ?? Identity(b.Translate!), b.Translate ?? Identity(a.Translate!), p) },
                (a, b) => Equals(a.Translate, b.Translate)),
            new(PropertyId.Rotate, "rotate", true,
                (a, b, p, s) => s with { Rotate = a.Rotate is null && b.Rotate is null ? null : new RotateTransform((float)Lerp(a.Rotate?.Degrees ?? 0, b.Rotate?.Degrees ?? 0, p)) },
                (a, b) => Equals(a.Rotate, b.Rotate)),
            new(PropertyId.Scale, "scale", true,
                (a, b, p, s) => s with { Scale = a.Scale is null && b.Scale is null ? null : new ScaleTransform((float)Lerp(a.Scale?.X ?? 1, b.Scale?.X ?? 1, p), (float)Lerp(a.Scale?.Y ?? 1, b.Scale?.Y ?? 1, p)) },
                (a, b) => Equals(a.Scale, b.Scale)),
            new(PropertyId.ClipPath, "clip-path", true,
                (a, b, p, s) => s with { ClipPath = ClipPaths(a.ClipPath, b.ClipPath, p) }, (a, b) => Equals(a.ClipPath, b.ClipPath)),
            new(PropertyId.TransformOrigin, "transform-origin", true,
                (a, b, p, s) => s with { TransformOriginX = Lerp(a.TransformOriginX, b.TransformOriginX, p), TransformOriginY = Lerp(a.TransformOriginY, b.TransformOriginY, p) },
                (a, b) => a.TransformOriginX == b.TransformOriginX && a.TransformOriginY == b.TransformOriginY),
        ];
        ById = properties.ToDictionary(p => p.Id);
        ByName = properties.ToDictionary(p => p.Name, p => new[] { p.Id }, StringComparer.Ordinal);
        PropertyId[] Sides(string prefix, string suffix) =>
            [.. new[] { "top", "right", "bottom", "left" }.Select(side => ByName[$"{prefix}{side}{suffix}"][0])];
        ByName["margin"] = Sides("margin-", "");
        ByName["padding"] = Sides("padding-", "");
        ByName["inset"] = [PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left];
        ByName["border-width"] = Sides("border-", "-width");
        ByName["border-color"] = Sides("border-", "-color");
        ByName["border"] = [.. ByName["border-width"], .. ByName["border-color"]];
        foreach (var side in new[] { "top", "right", "bottom", "left" })
        {
            ByName[$"border-{side}"] = [ByName[$"border-{side}-width"][0], ByName[$"border-{side}-color"][0]];
        }

        ByName["border-radius"] = [PropertyId.BorderTopLeftRadius, PropertyId.BorderTopRightRadius, PropertyId.BorderBottomRightRadius, PropertyId.BorderBottomLeftRadius];
        ByName["outline"] = [PropertyId.OutlineWidth, PropertyId.OutlineColor];
        ByName["background"] = [PropertyId.BackgroundColor];
        ByName["gap"] = [PropertyId.RowGap, PropertyId.ColumnGap];
        ByName["flex"] = [PropertyId.FlexGrow, PropertyId.FlexShrink, PropertyId.FlexBasis];
        ByName["text-decoration"] = [PropertyId.TextDecorationColor];
        ByName["font"] = [PropertyId.FontSize];
        All = [.. properties.Select(p => p.Id)];
    }

    /// <summary>Every animatable property, in a fixed order.</summary>
    public static IReadOnlyList<PropertyId> All { get; }

    public static bool IsAnimatable(PropertyId property) => ById.ContainsKey(property);

    /// <summary>A change of the property needs only paint and raster, no layout (opacity, transforms, colours of boxes, shadows).</summary>
    public static bool IsPaintOnly(PropertyId property) => ById.TryGetValue(property, out var p) && p.PaintOnly;

    /// <summary>The longhands a name of transition-property stands for ("all" for all of them); empty for unknown names.</summary>
    public static IReadOnlyList<PropertyId> Longhands(string name) =>
        name == "all" ? All : ByName.TryGetValue(name, out var ids) ? ids : [];

    public static string NameOf(PropertyId property) => ById[property].Name;

    public static bool Equal(PropertyId property, ComputedStyle a, ComputedStyle b) => ById[property].Equal(a, b);

    /// <summary><paramref name="into"/> with the property set to the value between a's (progress 0) and b's (progress 1).</summary>
    public static ComputedStyle Blend(PropertyId property, ComputedStyle a, ComputedStyle b, double progress, ComputedStyle into) =>
        ById[property].Blend(a, b, progress, into);

    /// <summary><paramref name="into"/> with the property copied from <paramref name="source"/>.</summary>
    public static ComputedStyle Copy(PropertyId property, ComputedStyle source, ComputedStyle into) => ById[property].Blend(source, source, 0, into);

    public static double Lerp(double a, double b, double p) => a + (b - a) * p;

    public static Color Lerp(Color a, Color b, double p)
    {
        // Premultiplied (CSS Color 4, §12.3), so a fade to transparent does not darken.
        var alpha = Lerp(a.A, b.A, p);
        if (alpha <= 0)
        {
            return new Color(0, 0, 0, 0);
        }

        byte Channel(byte x, byte y) => (byte)Math.Clamp(Math.Round(Lerp(x * a.A, y * b.A, p) / alpha), 0, 255);
        return new Color(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B), (byte)Math.Clamp(Math.Round(alpha), 0, 255));
    }

    public static LengthPercentage Lerp(LengthPercentage a, LengthPercentage b, double p)
    {
        if (a.Calc is null && b.Calc is null && a.IsPercentage == b.IsPercentage)
        {
            return new LengthPercentage((float)Lerp(a.Value, b.Value, p), a.IsPercentage);
        }

        return new LengthPercentage(0, true) { Calc = Mix(Node(a.Calc, a.Value, a.IsPercentage), Node(b.Calc, b.Value, b.IsPercentage), p) };
    }

    public static LengthPercentageAuto Lerp(LengthPercentageAuto a, LengthPercentageAuto b, double p)
    {
        static bool Numeric(LengthPercentageAuto v) => v.Calc is not null || v.Kind is LengthKind.Length or LengthKind.Percentage;
        if (!Numeric(a) || !Numeric(b))
        {
            return p < 0.5 ? a : b;
        }

        if (a.Calc is null && b.Calc is null && a.Kind == b.Kind)
        {
            return new LengthPercentageAuto((float)Lerp(a.Value, b.Value, p), a.Kind);
        }

        return new LengthPercentageAuto(0, LengthKind.Percentage)
        {
            Calc = Mix(Node(a.Calc, a.Value, a.Kind == LengthKind.Percentage), Node(b.Calc, b.Value, b.Kind == LengthKind.Percentage), p),
        };
    }

    private static MaxSize Lerp(MaxSize a, MaxSize b, double p)
    {
        static bool Numeric(MaxSize v) => v.Calc is not null || v.Kind is LengthKind.Length or LengthKind.Percentage;
        if (!Numeric(a) || !Numeric(b))
        {
            return p < 0.5 ? a : b;
        }

        if (a.Calc is null && b.Calc is null && a.Kind == b.Kind)
        {
            return new MaxSize((float)Lerp(a.Value, b.Value, p), a.Kind);
        }

        return new MaxSize(0, LengthKind.Percentage)
        {
            Calc = Mix(Node(a.Calc, a.Value, a.Kind == LengthKind.Percentage), Node(b.Calc, b.Value, b.Kind == LengthKind.Percentage), p),
        };
    }

    private static CalcNode Node(CalcNode? calc, float value, bool percentage) =>
        calc ?? (percentage ? new CalcPercentage(value) : new CalcLength(value, LengthUnit.Px));

    // calc(a * (1 - p) + b * p): a length and a percentage interpolate to a mix of both (CSS Values 4, §3.1).
    private static CalcSum Mix(CalcNode a, CalcNode b, double p) => new(new CalcProduct(a, (float)(1 - p)), new CalcProduct(b, (float)p));

    private static Visibility Visibility(Visibility a, Visibility b, double p)
    {
        // visible wins between 0 and 1 when one end is visible (CSS Values 4, visibility's animation type).
        if (a != b && (a == Css.Visibility.Visible || b == Css.Visibility.Visible))
        {
            return p <= 0 ? a : p >= 1 ? b : Css.Visibility.Visible;
        }

        return p < 0.5 ? a : b;
    }

    public static IReadOnlyList<Shadow> Shadows(IReadOnlyList<Shadow> a, IReadOnlyList<Shadow> b, double p)
    {
        // The shorter list is padded with transparent shadows of zero size (CSS Backgrounds 3, §7.2).
        var count = Math.Max(a.Count, b.Count);
        var result = new Shadow[count];
        for (var i = 0; i < count; i++)
        {
            var from = i < a.Count ? a[i] : Transparent(b[i]);
            var to = i < b.Count ? b[i] : Transparent(a[i]);
            if (from.Inset != to.Inset)
            {
                return p < 0.5 ? a : b;
            }

            result[i] = new Shadow((float)Lerp(from.OffsetX, to.OffsetX, p), (float)Lerp(from.OffsetY, to.OffsetY, p),
                (float)Math.Max(0, Lerp(from.Blur, to.Blur, p)), (float)Lerp(from.Spread, to.Spread, p), Lerp(from.Color, to.Color, p), from.Inset);
        }

        return result;
    }

    private static Shadow Transparent(Shadow like) => new(0, 0, 0, 0, new Color(0, 0, 0, 0), like.Inset);

    /// <summary>
    /// Filter lists (Filter Effects 1, §15): function by function where the kinds match; the shorter list (or none) is
    /// padded with the initial values of the other list's functions. Lists whose kinds differ change at the midpoint.
    /// </summary>
    public static IReadOnlyList<FilterFunction> Filters(IReadOnlyList<FilterFunction> a, IReadOnlyList<FilterFunction> b, double p)
    {
        var count = Math.Max(a.Count, b.Count);
        var result = new FilterFunction[count];
        for (var i = 0; i < count; i++)
        {
            var from = i < a.Count ? a[i] : InitialFilter(b[i]);
            var to = i < b.Count ? b[i] : InitialFilter(a[i]);
            if (from.Kind != to.Kind)
            {
                return p < 0.5 ? a : b;
            }

            var amount = Lerp(from.Amount, to.Amount, p);
            result[i] = new FilterFunction(from.Kind, (float)(from.Kind is FilterKind.Blur or FilterKind.Brightness or FilterKind.Contrast
                or FilterKind.Saturate ? Math.Max(0, amount) : from.Kind == FilterKind.HueRotate ? amount : Math.Clamp(amount, 0, 1)))
            {
                Shadow = Shadows([from.Shadow], [to.Shadow], p)[0],
            };
        }

        return result;
    }

    // The value of a filter function that leaves the image unchanged (its initial value for interpolation).
    private static FilterFunction InitialFilter(FilterFunction like) => new(like.Kind,
        like.Kind is FilterKind.Brightness or FilterKind.Contrast or FilterKind.Opacity or FilterKind.Saturate ? 1 : 0)
    {
        Shadow = Transparent(like.Shadow),
    };

    public static IReadOnlyList<TransformFunction> Transforms(IReadOnlyList<TransformFunction> a, IReadOnlyList<TransformFunction> b, double p)
    {
        // none against a list: identity functions of the other list's kinds (CSS Transforms 1, §9).
        if (a.Count == 0 && b.Count == 0)
        {
            return a;
        }

        var from = a.Count == 0 ? [.. b.Select(Identity)] : a;
        var to = b.Count == 0 ? [.. a.Select(Identity)] : b;
        if (from.Count == to.Count && from.Zip(to).All(pair => pair.First.GetType() == pair.Second.GetType()))
        {
            return [.. from.Zip(to, (x, y) => Function(x, y, p))];
        }

        // Different lists: as matrices, decomposed and recomposed; a percentage translation cannot be a matrix yet.
        if (ToMatrix(from) is { } m1 && ToMatrix(to) is { } m2)
        {
            return [Matrix(m1, m2, p)];
        }

        return p < 0.5 ? from : to;
    }

    private static TransformFunction Identity(TransformFunction function) => function switch
    {
        TranslateTransform => new TranslateTransform(default, default),
        ScaleTransform => new ScaleTransform(1, 1),
        RotateTransform => new RotateTransform(0),
        SkewTransform => new SkewTransform(0, 0),
        _ => new MatrixTransform(1, 0, 0, 1, 0, 0),
    };

    private static TransformFunction Function(TransformFunction a, TransformFunction b, double p) => (a, b) switch
    {
        (TranslateTransform x, TranslateTransform y) => new TranslateTransform(Lerp(x.X, y.X, p), Lerp(x.Y, y.Y, p)),
        (ScaleTransform x, ScaleTransform y) => new ScaleTransform((float)Lerp(x.X, y.X, p), (float)Lerp(x.Y, y.Y, p)),
        (RotateTransform x, RotateTransform y) => new RotateTransform((float)Lerp(x.Degrees, y.Degrees, p)),
        (SkewTransform x, SkewTransform y) => new SkewTransform((float)Lerp(x.XDegrees, y.XDegrees, p), (float)Lerp(x.YDegrees, y.YDegrees, p)),
        (MatrixTransform x, MatrixTransform y) => Matrix([x.A, x.B, x.C, x.D, x.E, x.F], [y.A, y.B, y.C, y.D, y.E, y.F], p),
        _ => p < 0.5 ? a : b,
    };

    // [a, b, c, d, e, f] of the product of the functions, or null with a percentage translation.
    private static double[]? ToMatrix(IReadOnlyList<TransformFunction> functions)
    {
        double[] m = [1, 0, 0, 1, 0, 0];
        foreach (var function in functions)
        {
            double[] f;
            switch (function)
            {
                case TranslateTransform t when t.X.Calc is null && t.Y.Calc is null && !t.X.IsPercentage && !t.Y.IsPercentage:
                    f = [1, 0, 0, 1, t.X.Value, t.Y.Value];
                    break;
                case ScaleTransform s:
                    f = [s.X, 0, 0, s.Y, 0, 0];
                    break;
                case RotateTransform r:
                    var angle = r.Degrees * Math.PI / 180;
                    f = [Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 0, 0];
                    break;
                case SkewTransform k:
                    f = [1, Math.Tan(k.YDegrees * Math.PI / 180), Math.Tan(k.XDegrees * Math.PI / 180), 1, 0, 0];
                    break;
                case MatrixTransform x:
                    f = [x.A, x.B, x.C, x.D, x.E, x.F];
                    break;
                default:
                    return null;
            }

            m = Multiply(m, f);
        }

        return m;
    }

    private static double[] Multiply(double[] m, double[] f) =>
    [
        m[0] * f[0] + m[2] * f[1], m[1] * f[0] + m[3] * f[1],
        m[0] * f[2] + m[2] * f[3], m[1] * f[2] + m[3] * f[3],
        m[0] * f[4] + m[2] * f[5] + m[4], m[1] * f[4] + m[3] * f[5] + m[5],
    ];

    // CSS Transforms 1, §9.1 (2D): decompose both into translate, rotate, skew and scale, interpolate, recompose.
    private static MatrixTransform Matrix(double[] a, double[] b, double p)
    {
        var x = Decompose(a);
        var y = Decompose(b);

        // Rotate the short way round.
        if (x.ScaleX < 0 && y.ScaleY < 0 || x.ScaleY < 0 && y.ScaleX < 0)
        {
            x = x with { ScaleX = -x.ScaleX, ScaleY = -x.ScaleY, Angle = x.Angle + (x.Angle < 0 ? 180 : -180) };
        }

        var ax = x.Angle == 0 ? 360 : x.Angle;
        var ay = y.Angle == 0 ? 360 : y.Angle;
        if (Math.Abs(ax - ay) > 180)
        {
            if (ax > ay)
            {
                x = x with { Angle = ax - 360 };
            }
            else
            {
                y = y with { Angle = ay - 360 };
            }
        }

        var angle = Lerp(x.Angle, y.Angle, p) * Math.PI / 180;
        var skew = Lerp(x.Skew, y.Skew, p);
        var m = Multiply([1, 0, 0, 1, Lerp(x.TranslateX, y.TranslateX, p), Lerp(x.TranslateY, y.TranslateY, p)],
            [Math.Cos(angle), Math.Sin(angle), -Math.Sin(angle), Math.Cos(angle), 0, 0]);
        m = Multiply(m, [1, 0, skew, 1, 0, 0]);
        m = Multiply(m, [Lerp(x.ScaleX, y.ScaleX, p), 0, 0, Lerp(x.ScaleY, y.ScaleY, p), 0, 0]);
        return new MatrixTransform((float)m[0], (float)m[1], (float)m[2], (float)m[3], (float)m[4], (float)m[5]);
    }

    private static Decomposed Decompose(double[] m)
    {
        double r0x = m[0], r0y = m[1], r1x = m[2], r1y = m[3];
        var scaleX = Math.Sqrt(r0x * r0x + r0y * r0y);
        if (scaleX != 0)
        {
            r0x /= scaleX;
            r0y /= scaleX;
        }

        var skew = r0x * r1x + r0y * r1y;
        r1x -= skew * r0x;
        r1y -= skew * r0y;
        var scaleY = Math.Sqrt(r1x * r1x + r1y * r1y);
        if (scaleY != 0)
        {
            skew /= scaleY;
        }

        // A flip shows as a negative determinant: it goes into the x scale.
        if (r0x * r1y - r0y * r1x < 0)
        {
            scaleX = -scaleX;
            r0x = -r0x;
            r0y = -r0y;
        }

        return new Decomposed(m[4], m[5], scaleX, scaleY, Math.Atan2(r0y, r0x) * 180 / Math.PI, skew);
    }

    private readonly record struct Decomposed(double TranslateX, double TranslateY, double ScaleX, double ScaleY, double Angle, double Skew);

    private static AnimatableProperty Number(PropertyId id, string name, Func<ComputedStyle, float> get, Func<ComputedStyle, float, ComputedStyle> set,
        bool paintOnly = false) =>
        new(id, name, paintOnly, (a, b, p, s) => set(s, (float)Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    private static AnimatableProperty Colour(PropertyId id, string name, Func<ComputedStyle, Color> get, Func<ComputedStyle, Color, ComputedStyle> set,
        bool paintOnly = true) =>
        new(id, name, paintOnly, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    private static AnimatableProperty Auto(PropertyId id, string name, Func<ComputedStyle, LengthPercentageAuto> get,
        Func<ComputedStyle, LengthPercentageAuto, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    private static AnimatableProperty Max(PropertyId id, string name, Func<ComputedStyle, MaxSize> get, Func<ComputedStyle, MaxSize, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    private static AnimatableProperty Length(PropertyId id, string name, Func<ComputedStyle, LengthPercentage> get,
        Func<ComputedStyle, LengthPercentage, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    /// <summary>
    /// clip-path (CSS Masking 1, §5.1, CSS Shapes 1, §3.2): shapes of the same kind with the same reference box (and
    /// polygons with the same fill rule and number of vertices) interpolate value by value; anything else is discrete.
    /// </summary>
    internal static ClipPath? ClipPaths(ClipPath? a, ClipPath? b, double p)
    {
        if (a is null || b is null || a.Box != b.Box || Shape(a.Shape, b.Shape, p) is not { } shape)
        {
            return p < 0.5 ? a : b;
        }

        return new ClipPath(shape, a.Box);
    }

    private static BasicShape? Shape(BasicShape? a, BasicShape? b, double p)
    {
        static ShapeRadius? Radius(ShapeRadius x, ShapeRadius y, double p) =>
            x.Kind == ShapeRadiusKind.Length && y.Kind == ShapeRadiusKind.Length ? new ShapeRadius(ShapeRadiusKind.Length, Lerp(x.Length, y.Length, p))
            : x == y ? x : null;
        static CornerRadius Corner(CornerRadius x, CornerRadius y, double p) => new(Lerp(x.Horizontal, y.Horizontal, p), Lerp(x.Vertical, y.Vertical, p));
        switch (a, b)
        {
            case (InsetShape x, InsetShape y):
                return new InsetShape(Lerp(x.Top, y.Top, p), Lerp(x.Right, y.Right, p), Lerp(x.Bottom, y.Bottom, p), Lerp(x.Left, y.Left, p))
                {
                    TopLeft = Corner(x.TopLeft, y.TopLeft, p),
                    TopRight = Corner(x.TopRight, y.TopRight, p),
                    BottomRight = Corner(x.BottomRight, y.BottomRight, p),
                    BottomLeft = Corner(x.BottomLeft, y.BottomLeft, p),
                };
            case (CircleShape x, CircleShape y) when Radius(x.Radius, y.Radius, p) is { } radius:
                return new CircleShape(radius, Lerp(x.CenterX, y.CenterX, p), Lerp(x.CenterY, y.CenterY, p));
            case (EllipseShape x, EllipseShape y) when Radius(x.RadiusX, y.RadiusX, p) is { } rx && Radius(x.RadiusY, y.RadiusY, p) is { } ry:
                return new EllipseShape(rx, ry, Lerp(x.CenterX, y.CenterX, p), Lerp(x.CenterY, y.CenterY, p));
            case (PolygonShape x, PolygonShape y) when x.FillRule == y.FillRule && x.Points.Count == y.Points.Count:
                return new PolygonShape(x.FillRule,
                    [.. x.Points.Zip(y.Points, (u, v) => new ShapePoint(Lerp(u.X, v.X, p), Lerp(u.Y, v.Y, p)))]);
            default:
                return null;
        }
    }

    private static AnimatableProperty Radius(PropertyId id, string name, Func<ComputedStyle, CornerRadius> get,
        Func<ComputedStyle, CornerRadius, ComputedStyle> set) =>
        new(id, name, true, (a, b, p, s) => set(s, new CornerRadius(Lerp(get(a).Horizontal, get(b).Horizontal, p), Lerp(get(a).Vertical, get(b).Vertical, p))),
            (a, b) => get(a) == get(b));

    private sealed record AnimatableProperty(PropertyId Id, string Name, bool PaintOnly,
        Func<ComputedStyle, ComputedStyle, double, ComputedStyle, ComputedStyle> Blend, Func<ComputedStyle, ComputedStyle, bool> Equal);
}
