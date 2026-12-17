using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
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
                (a, b, p, s) => s with { Transform = Transforms(a.Transform, b.Transform, p) }, (a, b) => a.Transform.SequenceEqual(b.Transform),
                (a, b, s) => s with { Transform = [.. a.Transform, .. b.Transform] }),
            new(PropertyId.Translate, "translate", true,
                (a, b, p, s) => s with { Translate = a.Translate is null && b.Translate is null ? null : (TranslateTransform)Function(a.Translate ?? Identity(b.Translate!), b.Translate ?? Identity(a.Translate!), p) },
                (a, b) => Equals(a.Translate, b.Translate)),
            new(PropertyId.Rotate, "rotate", true,
                (a, b, p, s) => s with { Rotate = a.Rotate is null && b.Rotate is null ? null : Rotation(a.Rotate ?? (RotateTransform)Identity(b.Rotate!), b.Rotate ?? (RotateTransform)Identity(a.Rotate!), p) },
                (a, b) => Equals(a.Rotate, b.Rotate)),
            new(PropertyId.Scale, "scale", true,
                (a, b, p, s) => s with { Scale = a.Scale is null && b.Scale is null ? null : new ScaleTransform((float)Lerp(a.Scale?.X ?? 1, b.Scale?.X ?? 1, p), (float)Lerp(a.Scale?.Y ?? 1, b.Scale?.Y ?? 1, p), (float)Lerp(a.Scale?.Z ?? 1, b.Scale?.Z ?? 1, p)) },
                (a, b) => Equals(a.Scale, b.Scale)),
            new(PropertyId.ClipPath, "clip-path", true,
                (a, b, p, s) => s with { ClipPath = ClipPaths(a.ClipPath, b.ClipPath, p) }, (a, b) => Equals(a.ClipPath, b.ClipPath)),
            new(PropertyId.TransformOrigin, "transform-origin", true,
                (a, b, p, s) => s with
                {
                    TransformOriginX = Lerp(a.TransformOriginX, b.TransformOriginX, p),
                    TransformOriginY = Lerp(a.TransformOriginY, b.TransformOriginY, p),
                    TransformOriginZ = (float)Lerp(a.TransformOriginZ, b.TransformOriginZ, p),
                },
                (a, b) => a.TransformOriginX == b.TransformOriginX && a.TransformOriginY == b.TransformOriginY && a.TransformOriginZ == b.TransformOriginZ),
            // perspective: two lengths interpolate; none against a length is discrete (CSS Transforms 2, §8).
            new(PropertyId.Perspective, "perspective", true,
                (a, b, p, s) => s with
                {
                    Perspective = a.Perspective is { } from && b.Perspective is { } to ? (float)Math.Max(0, Lerp(from, to, p)) : p < 0.5 ? a.Perspective : b.Perspective,
                },
                (a, b) => a.Perspective == b.Perspective),
            new(PropertyId.PerspectiveOrigin, "perspective-origin", true,
                (a, b, p, s) => s with { PerspectiveOriginX = Lerp(a.PerspectiveOriginX, b.PerspectiveOriginX, p), PerspectiveOriginY = Lerp(a.PerspectiveOriginY, b.PerspectiveOriginY, p) },
                (a, b) => a.PerspectiveOriginX == b.PerspectiveOriginX && a.PerspectiveOriginY == b.PerspectiveOriginY),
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

    /// <summary>
    /// <paramref name="into"/> with the property set to <paramref name="underlying"/>'s value plus <paramref name="value"/>'s
    /// (composite "add" and "accumulate", #1429): numbers, lengths and colours sum, transform lists concatenate; other
    /// properties take <paramref name="value"/>'s value.
    /// </summary>
    public static ComputedStyle Add(PropertyId property, ComputedStyle underlying, ComputedStyle value, ComputedStyle into) =>
        ById[property].Add is { } add ? add(underlying, value, into) : Copy(property, value, into);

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
        if (from.Count == to.Count && from.Zip(to).All(pair => pair.First.GetType() == pair.Second.GetType() && !(pair.First is RotateTransform r1
            && pair.Second is RotateTransform r2 && !SameAxis(r1, r2)) && pair.First is not Matrix3DTransform))
        {
            return [.. from.Zip(to, (x, y) => Function(x, y, p))];
        }

        // Different lists: as matrices, decomposed and recomposed; a percentage translation cannot be a matrix yet. Lists
        // with 3D functions go through the 3D decomposition (CSS Transforms 2, §16.2).
        if (from.Any(Is3D) || to.Any(Is3D))
        {
            if (ToMatrix3D(from) is { } a3 && ToMatrix3D(to) is { } b3 && Interpolate3D(a3, b3, p) is { } blended)
            {
                Span<float> values = stackalloc float[16];
                blended.CopyTo(values);
                return [new Matrix3DTransform(values.ToArray())];
            }

            return p < 0.5 ? from : to;
        }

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
        RotateTransform r => new RotateTransform(0, r.AxisX, r.AxisY, r.AxisZ),
        PerspectiveTransform => new PerspectiveTransform(null),
        SkewTransform => new SkewTransform(0, 0),
        _ => new MatrixTransform(1, 0, 0, 1, 0, 0),
    };

    private static TransformFunction Function(TransformFunction a, TransformFunction b, double p) => (a, b) switch
    {
        (TranslateTransform x, TranslateTransform y) => new TranslateTransform(Lerp(x.X, y.X, p), Lerp(x.Y, y.Y, p), (float)Lerp(x.Z, y.Z, p)),
        (ScaleTransform x, ScaleTransform y) => new ScaleTransform((float)Lerp(x.X, y.X, p), (float)Lerp(x.Y, y.Y, p), (float)Lerp(x.Z, y.Z, p)),
        (RotateTransform x, RotateTransform y) => Rotation(x, y, p),
        // perspective() interpolates its inverse distance, none being 0 (CSS Transforms 2, §16.1).
        (PerspectiveTransform x, PerspectiveTransform y) => Lerp(Inverse(x), Inverse(y), p) is var inverse && inverse > 0
            ? new PerspectiveTransform((float)Math.Max(1, 1 / inverse))
            : new PerspectiveTransform(null),
        (SkewTransform x, SkewTransform y) => new SkewTransform((float)Lerp(x.XDegrees, y.XDegrees, p), (float)Lerp(x.YDegrees, y.YDegrees, p)),
        (MatrixTransform x, MatrixTransform y) => Matrix([x.A, x.B, x.C, x.D, x.E, x.F], [y.A, y.B, y.C, y.D, y.E, y.F], p),
        _ => p < 0.5 ? a : b,
    };

    private static double Inverse(PerspectiveTransform perspective) => perspective.Distance is { } d ? 1 / Math.Max(1, d) : 0;

    private static bool Is3D(TransformFunction function) => function switch
    {
        TranslateTransform t => t.Z != 0,
        ScaleTransform s => s.Z != 1,
        RotateTransform r => !r.Is2D,
        PerspectiveTransform or Matrix3DTransform => true,
        _ => false,
    };

    // Two rotations about the same (normalised) axis interpolate their angles; others go through quaternions.
    private static bool SameAxis(RotateTransform a, RotateTransform b)
    {
        var la = Math.Sqrt(a.AxisX * a.AxisX + a.AxisY * a.AxisY + a.AxisZ * a.AxisZ);
        var lb = Math.Sqrt(b.AxisX * b.AxisX + b.AxisY * b.AxisY + b.AxisZ * b.AxisZ);
        return la > 0 && lb > 0 && Math.Abs(a.AxisX / la - b.AxisX / lb) < 1e-6 && Math.Abs(a.AxisY / la - b.AxisY / lb) < 1e-6
            && Math.Abs(a.AxisZ / la - b.AxisZ / lb) < 1e-6;
    }

    /// <summary>
    /// rotate(), rotate3d() and the rotate property: the angle about a shared axis, else a spherical interpolation of the
    /// rotations as quaternions (CSS Transforms 2, §16.1), turned back into an axis and an angle.
    /// </summary>
    private static RotateTransform Rotation(RotateTransform a, RotateTransform b, double p)
    {
        if (SameAxis(a, b) || a.Degrees == 0 && b.Degrees == 0)
        {
            return new RotateTransform((float)Lerp(a.Degrees, b.Degrees, p), b.AxisX, b.AxisY, b.AxisZ);
        }

        if (a.Degrees == 0)
        {
            a = a with { AxisX = b.AxisX, AxisY = b.AxisY, AxisZ = b.AxisZ };
            return Rotation(a, b, p);
        }

        if (b.Degrees == 0)
        {
            b = b with { AxisX = a.AxisX, AxisY = a.AxisY, AxisZ = a.AxisZ };
            return Rotation(a, b, p);
        }

        var q = Slerp(Quaternion(a), Quaternion(b), p);
        var w = Math.Clamp(q[3], -1, 1);
        var degrees = 2 * Math.Acos(w) * 180 / Math.PI;
        var sin = Math.Sqrt(1 - w * w);
        return sin < 1e-9
            ? new RotateTransform(0, b.AxisX, b.AxisY, b.AxisZ)
            : new RotateTransform((float)degrees, (float)(q[0] / sin), (float)(q[1] / sin), (float)(q[2] / sin));
    }

    private static double[] Quaternion(RotateTransform rotation)
    {
        var length = Math.Sqrt(rotation.AxisX * rotation.AxisX + rotation.AxisY * rotation.AxisY + rotation.AxisZ * rotation.AxisZ);
        var half = rotation.Degrees * Math.PI / 360;
        var sin = length == 0 ? 0 : Math.Sin(half) / length;
        return [rotation.AxisX * sin, rotation.AxisY * sin, rotation.AxisZ * sin, Math.Cos(half)];
    }

    private static double[] Slerp(double[] a, double[] b, double p)
    {
        var product = Math.Clamp(a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3], -1, 1);
        if (Math.Abs(product) >= 1)
        {
            return a;
        }

        var theta = Math.Acos(product);
        var w = Math.Sin(p * theta) / Math.Sqrt(1 - product * product);
        var scaleA = Math.Cos(p * theta) - product * w;
        return [a[0] * scaleA + b[0] * w, a[1] * scaleA + b[1] * w, a[2] * scaleA + b[2] * w, a[3] * scaleA + b[3] * w];
    }

    // The product of the functions as a 4x4 matrix, or null with a percentage translation.
    private static Matrix3D? ToMatrix3D(IReadOnlyList<TransformFunction> functions)
    {
        var matrix = Matrix3D.Identity;
        foreach (var function in functions)
        {
            if (function is TranslateTransform t && (t.X.Calc is not null || t.Y.Calc is not null || t.X.IsPercentage || t.Y.IsPercentage))
            {
                return null;
            }

            matrix = Matrix3D.Then(TransformMatrices.MatrixOf(function, default), matrix);
        }

        return matrix;
    }

    /// <summary>
    /// Interpolates two 4x4 matrices (CSS Transforms 2, §16.2 and §16.3): each decomposed into translation, scale, skew,
    /// perspective and a quaternion, those interpolated (the quaternion spherically) and recomposed; null if one cannot be
    /// decomposed (then the animation steps at the middle).
    /// </summary>
    internal static Matrix3D? Interpolate3D(Matrix3D a, Matrix3D b, double p)
    {
        if (Decompose3D(a) is not { } x || Decompose3D(b) is not { } y)
        {
            return null;
        }

        double[] L(double[] u, double[] v) => [.. u.Zip(v, (i, j) => Lerp(i, j, p))];
        return Recompose3D(L(x.Translate, y.Translate), L(x.Scale, y.Scale), L(x.Skew, y.Skew), L(x.Perspective, y.Perspective),
            Slerp(x.Quaternion, y.Quaternion, p));
    }

    private sealed record Decomposed3D(double[] Translate, double[] Scale, double[] Skew, double[] Perspective, double[] Quaternion);

    private static Decomposed3D? Decompose3D(Matrix3D matrix)
    {
        // m[column, row], as the specification's pseudo code: the translation is m[3, 0..2].
        Span<float> values = stackalloc float[16];
        matrix.CopyTo(values);
        var m = new double[4, 4];
        for (var i = 0; i < 16; i++)
        {
            m[i / 4, i % 4] = values[i];
        }

        if (m[3, 3] == 0)
        {
            return null;
        }

        var w33 = m[3, 3];
        for (var i = 0; i < 4; i++)
        {
            for (var j = 0; j < 4; j++)
            {
                m[i, j] /= w33;
            }
        }

        // The perspective matrix of the normalised matrix: its last row (here the w components) set to 0, 0, 0, 1.
        Span<float> normalised = stackalloc float[16];
        for (var i = 0; i < 16; i++)
        {
            normalised[i] = (float)m[i / 4, i % 4];
        }

        var perspectiveMatrix = Matrix3D.FromSpan(normalised) with { M14 = 0, M24 = 0, M34 = 0, M44 = 1 };
        if (!perspectiveMatrix.TryInvert(out var inverse))
        {
            return null;
        }

        double[] perspective = [0, 0, 0, 1];
        if (m[0, 3] != 0 || m[1, 3] != 0 || m[2, 3] != 0)
        {
            // The right hand side times the transposed inverse of the perspective matrix.
            Span<float> inv = stackalloc float[16];
            (inverse with { }).CopyTo(inv);
            double[] rhs = [m[0, 3], m[1, 3], m[2, 3], m[3, 3]];
            for (var i = 0; i < 4; i++)
            {
                perspective[i] = rhs[0] * inv[i * 4] + rhs[1] * inv[i * 4 + 1] + rhs[2] * inv[i * 4 + 2] + rhs[3] * inv[i * 4 + 3];
            }
        }

        double[] translate = [m[3, 0], m[3, 1], m[3, 2]];
        var row = new double[3][];
        for (var i = 0; i < 3; i++)
        {
            row[i] = [m[i, 0], m[i, 1], m[i, 2]];
        }

        var scale = new double[3];
        var skew = new double[3];
        scale[0] = Length(row[0]);
        row[0] = Normalize(row[0]);
        skew[0] = Dot(row[0], row[1]);
        row[1] = Combine(row[1], row[0], 1, -skew[0]);
        scale[1] = Length(row[1]);
        row[1] = Normalize(row[1]);
        skew[0] = scale[1] == 0 ? 0 : skew[0] / scale[1];
        skew[1] = Dot(row[0], row[2]);
        row[2] = Combine(row[2], row[0], 1, -skew[1]);
        skew[2] = Dot(row[1], row[2]);
        row[2] = Combine(row[2], row[1], 1, -skew[2]);
        scale[2] = Length(row[2]);
        row[2] = Normalize(row[2]);
        if (scale[2] != 0)
        {
            skew[1] /= scale[2];
            skew[2] /= scale[2];
        }

        // A flip: all scales and rows negated.
        double[] cross = [row[1][1] * row[2][2] - row[1][2] * row[2][1], row[1][2] * row[2][0] - row[1][0] * row[2][2],
            row[1][0] * row[2][1] - row[1][1] * row[2][0]];
        if (Dot(row[0], cross) < 0)
        {
            for (var i = 0; i < 3; i++)
            {
                scale[i] = -scale[i];
                row[i] = [-row[i][0], -row[i][1], -row[i][2]];
            }
        }

        double[] quaternion =
        [
            0.5 * Math.Sqrt(Math.Max(1 + row[0][0] - row[1][1] - row[2][2], 0)),
            0.5 * Math.Sqrt(Math.Max(1 - row[0][0] + row[1][1] - row[2][2], 0)),
            0.5 * Math.Sqrt(Math.Max(1 - row[0][0] - row[1][1] + row[2][2], 0)),
            0.5 * Math.Sqrt(Math.Max(1 + row[0][0] + row[1][1] + row[2][2], 0)),
        ];
        if (row[2][1] > row[1][2])
        {
            quaternion[0] = -quaternion[0];
        }

        if (row[0][2] > row[2][0])
        {
            quaternion[1] = -quaternion[1];
        }

        if (row[1][0] > row[0][1])
        {
            quaternion[2] = -quaternion[2];
        }

        return new Decomposed3D(translate, scale, skew, perspective, quaternion);
    }

    private static Matrix3D Recompose3D(double[] translate, double[] scale, double[] skew, double[] perspective, double[] q)
    {
        var matrix = Matrix3D.Identity with
        {
            M14 = (float)perspective[0], M24 = (float)perspective[1], M34 = (float)perspective[2], M44 = (float)perspective[3],
        };
        matrix = Matrix3D.Then(Matrix3D.Translation((float)translate[0], (float)translate[1], (float)translate[2]), matrix);
        double x = q[0], y = q[1], z = q[2], w = q[3];
        var rotation = new Matrix3D(
            (float)(1 - 2 * (y * y + z * z)), (float)(2 * (x * y + z * w)), (float)(2 * (x * z - y * w)), 0,
            (float)(2 * (x * y - z * w)), (float)(1 - 2 * (x * x + z * z)), (float)(2 * (y * z + x * w)), 0,
            (float)(2 * (x * z + y * w)), (float)(2 * (y * z - x * w)), (float)(1 - 2 * (x * x + y * y)), 0,
            0, 0, 0, 1);
        matrix = Matrix3D.Then(rotation, matrix);
        if (skew[2] != 0)
        {
            matrix = Matrix3D.Then(Matrix3D.Identity with { M32 = (float)skew[2] }, matrix);
        }

        if (skew[1] != 0)
        {
            matrix = Matrix3D.Then(Matrix3D.Identity with { M31 = (float)skew[1] }, matrix);
        }

        if (skew[0] != 0)
        {
            matrix = Matrix3D.Then(Matrix3D.Identity with { M21 = (float)skew[0] }, matrix);
        }

        return Matrix3D.Then(Matrix3D.Identity with { M11 = (float)scale[0], M22 = (float)scale[1], M33 = (float)scale[2] }, matrix);
    }

    private static double Length(double[] v) => Math.Sqrt(Dot(v, v));

    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

    private static double[] Normalize(double[] v) => Length(v) is var length && length == 0 ? v : [v[0] / length, v[1] / length, v[2] / length];

    private static double[] Combine(double[] a, double[] b, double scaleA, double scaleB) =>
        [a[0] * scaleA + b[0] * scaleB, a[1] * scaleA + b[1] * scaleB, a[2] * scaleA + b[2] * scaleB];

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
        new(id, name, paintOnly, (a, b, p, s) => set(s, (float)Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b),
            (a, b, s) => set(s, get(a) + get(b)));

    private static AnimatableProperty Colour(PropertyId id, string name, Func<ComputedStyle, Color> get, Func<ComputedStyle, Color, ComputedStyle> set,
        bool paintOnly = true) =>
        new(id, name, paintOnly, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b),
            (a, b, s) => set(s, Sum(get(a), get(b))));

    private static AnimatableProperty Auto(PropertyId id, string name, Func<ComputedStyle, LengthPercentageAuto> get,
        Func<ComputedStyle, LengthPercentageAuto, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b),
            (a, b, s) => set(s, Lerp(new LengthPercentageAuto(0, LengthKind.Length), Lerp(get(a), get(b), 0.5), 2)));

    private static AnimatableProperty Max(PropertyId id, string name, Func<ComputedStyle, MaxSize> get, Func<ComputedStyle, MaxSize, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b));

    private static AnimatableProperty Length(PropertyId id, string name, Func<ComputedStyle, LengthPercentage> get,
        Func<ComputedStyle, LengthPercentage, ComputedStyle> set) =>
        new(id, name, false, (a, b, p, s) => set(s, Lerp(get(a), get(b), p)), (a, b) => get(a) == get(b),
            (a, b, s) => set(s, Lerp(new LengthPercentage(0, false), Lerp(get(a), get(b), 0.5), 2)));

    // Colours add channel by channel, clamped (CSS Color 4: addition of colours).
    private static Color Sum(Color a, Color b) =>
        new((byte)Math.Min(255, a.R + b.R), (byte)Math.Min(255, a.G + b.G), (byte)Math.Min(255, a.B + b.B), (byte)Math.Min(255, a.A + b.A));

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

    // Add: the underlying value plus the value (Web Animations 1, composite "add"); null for a property that only replaces.
    private sealed record AnimatableProperty(PropertyId Id, string Name, bool PaintOnly,
        Func<ComputedStyle, ComputedStyle, double, ComputedStyle, ComputedStyle> Blend, Func<ComputedStyle, ComputedStyle, bool> Equal,
        Func<ComputedStyle, ComputedStyle, ComputedStyle, ComputedStyle>? Add = null);
}
