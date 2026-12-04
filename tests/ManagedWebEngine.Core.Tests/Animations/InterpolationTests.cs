using ManagedWebEngine.Core.Animations;
using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests.Animations;

public sealed class InterpolationTests
{
    [Fact]
    public void Opacity_and_numbers_interpolate_linearly()
    {
        var a = ComputedStyle.Initial with { Opacity = 0, FontSize = 10 };
        var b = ComputedStyle.Initial with { Opacity = 1, FontSize = 30 };

        Assert.Equal(0.25f, Interpolation.Blend(PropertyId.Opacity, a, b, 0.25, a).Opacity, 4);
        Assert.Equal(20, Interpolation.Blend(PropertyId.FontSize, a, b, 0.5, a).FontSize, 4);
        Assert.True(Interpolation.IsPaintOnly(PropertyId.Opacity));
        Assert.False(Interpolation.IsPaintOnly(PropertyId.Width));
    }

    [Fact]
    public void Lengths_of_one_kind_interpolate_and_mixed_ones_become_calc()
    {
        var px = new LengthPercentageAuto(100, LengthKind.Length);
        var percent = new LengthPercentageAuto(50, LengthKind.Percentage);

        Assert.Equal(new LengthPercentageAuto(150, LengthKind.Length), Interpolation.Lerp(px, new LengthPercentageAuto(200, LengthKind.Length), 0.5));
        var mixed = Interpolation.Lerp(px, percent, 0.5);
        Assert.NotNull(mixed.Calc);
        // 50 px plus 25 % of a 400 px basis.
        Assert.Equal(150, mixed.Calc.Resolve(400), 3);

        var auto = new LengthPercentageAuto(0, LengthKind.Auto);
        Assert.Equal(auto, Interpolation.Lerp(auto, px, 0.4));
        Assert.Equal(px, Interpolation.Lerp(auto, px, 0.6));
    }

    [Fact]
    public void Calc_interpolates_with_a_length()
    {
        var calc = new LengthPercentage(0, true) { Calc = new CalcSum(new CalcPercentage(10), new CalcLength(5, LengthUnit.Px)) };

        var half = Interpolation.Lerp(calc, new LengthPercentage(25, false), 0.5);

        // (10 % of 200 + 5) / 2 + 25 / 2 = 12.5 + 12.5.
        Assert.Equal(25, half.Calc!.Resolve(200), 3);
    }

    [Fact]
    public void Colours_interpolate_premultiplied()
    {
        Assert.Equal(new Color(128, 64, 0, 255), Interpolation.Lerp(new Color(255, 0, 0, 255), new Color(0, 128, 0, 255), 0.5));

        // A fade from red to transparent keeps the red hue instead of going through black.
        var faded = Interpolation.Lerp(new Color(255, 0, 0, 255), new Color(0, 0, 0, 0), 0.5);
        Assert.Equal(new Color(255, 0, 0, 128), faded);
    }

    [Fact]
    public void Transform_lists_interpolate_per_function_and_none_as_identity()
    {
        IReadOnlyList<TransformFunction> from = [new RotateTransform(0), new TranslateTransform(new(0, false), new(0, false))];
        IReadOnlyList<TransformFunction> to = [new RotateTransform(90), new TranslateTransform(new(100, false), new(50, true))];

        var half = Interpolation.Transforms(from, to, 0.5);
        Assert.Equal(new RotateTransform(45), half[0]);
        var translate = Assert.IsType<TranslateTransform>(half[1]);
        Assert.Equal(new LengthPercentage(50, false), translate.X);
        Assert.Equal(50, translate.Y.Calc!.Resolve(200), 3);

        Assert.Equal([new ScaleTransform(1.5f, 1.5f)], Interpolation.Transforms([], [new ScaleTransform(2, 2)], 0.5));
    }

    [Fact]
    public void Different_transform_lists_interpolate_as_decomposed_matrices()
    {
        var half = Interpolation.Transforms([new RotateTransform(90)], [new ScaleTransform(2, 2), new RotateTransform(0)], 0.5);

        var matrix = Assert.IsType<MatrixTransform>(Assert.Single(half));
        // Half way: rotated 45° and scaled 1.5.
        Assert.Equal(1.5 * Math.Cos(Math.PI / 4), matrix.A, 3);
        Assert.Equal(1.5 * Math.Sin(Math.PI / 4), matrix.B, 3);
    }

    [Fact]
    public void Shadow_lists_are_padded_with_transparent_shadows()
    {
        IReadOnlyList<Shadow> one = [new Shadow(10, 10, 4, 0, new Color(0, 0, 0, 255), false)];

        var half = Interpolation.Shadows(one, [], 0.5);

        Assert.Equal(new Shadow(5, 5, 2, 0, new Color(0, 0, 0, 128), false), Assert.Single(half));
    }

    [Fact]
    public void Filter_lists_interpolate_per_function_and_none_as_initial_values()
    {
        IReadOnlyList<FilterFunction> from = [new FilterFunction(FilterKind.Blur, 0), new FilterFunction(FilterKind.Brightness, 1)];
        IReadOnlyList<FilterFunction> to = [new FilterFunction(FilterKind.Blur, 10), new FilterFunction(FilterKind.Brightness, 2)];

        Assert.Equal([new FilterFunction(FilterKind.Blur, 5), new FilterFunction(FilterKind.Brightness, 1.5f)],
            Interpolation.Filters(from, to, 0.5));

        // none against grayscale(1) and opacity(0): the initial values grayscale(0) and opacity(1).
        Assert.Equal([new FilterFunction(FilterKind.Grayscale, 0.25f), new FilterFunction(FilterKind.Opacity, 0.75f)],
            Interpolation.Filters([], [new FilterFunction(FilterKind.Grayscale, 1), new FilterFunction(FilterKind.Opacity, 0)], 0.25));

        // Different kinds change at the midpoint.
        IReadOnlyList<FilterFunction> sepia = [new FilterFunction(FilterKind.Sepia, 1)];
        Assert.Same(from, Interpolation.Filters(from, sepia, 0.4));
        Assert.Same(sepia, Interpolation.Filters(from, sepia, 0.6));
        Assert.True(Interpolation.IsPaintOnly(PropertyId.Filter));
    }

    [Fact]
    public void Clip_path_shapes_of_one_kind_interpolate_and_others_are_discrete()
    {
        LengthPercentage Px(float v) => new(v, false);
        LengthPercentage Percent(float v) => new(v, true);
        var small = new ClipPath(new CircleShape(new ShapeRadius(ShapeRadiusKind.Length, Px(10)), Percent(50), Percent(50)), ShapeBox.BorderBox);
        var large = new ClipPath(new CircleShape(new ShapeRadius(ShapeRadiusKind.Length, Px(30)), Percent(50), Percent(0)), ShapeBox.BorderBox);
        var a = ComputedStyle.Initial with { ClipPath = small };
        var b = ComputedStyle.Initial with { ClipPath = large };

        var half = Interpolation.Blend(PropertyId.ClipPath, a, b, 0.5, a).ClipPath!;
        Assert.Equal(new CircleShape(new ShapeRadius(ShapeRadiusKind.Length, Px(20)), Percent(50), Percent(25)), half.Shape);
        Assert.True(Interpolation.IsAnimatable(PropertyId.ClipPath));

        // Polygons with the same number of vertices move vertex by vertex.
        var from = new ClipPath(new PolygonShape(ShapeFillRule.NonZero, [new(Px(0), Px(0)), new(Px(100), Px(0)), new(Px(0), Px(100))]), ShapeBox.BorderBox);
        var to = new ClipPath(new PolygonShape(ShapeFillRule.NonZero, [new(Px(50), Px(0)), new(Px(100), Px(50)), new(Px(0), Px(50))]), ShapeBox.BorderBox);
        var polygon = Assert.IsType<PolygonShape>(Interpolation.ClipPaths(from, to, 0.5)!.Shape);
        Assert.Equal([new(Px(25), Px(0)), new(Px(100), Px(25)), new(Px(0), Px(75))], polygon.Points);

        // Different kinds (and none) switch half way.
        var inset = new ClipPath(new InsetShape(Px(1), Px(1), Px(1), Px(1)), ShapeBox.BorderBox);
        Assert.Same(small, Interpolation.ClipPaths(small, inset, 0.4));
        Assert.Same(inset, Interpolation.ClipPaths(small, inset, 0.6));
        Assert.Null(Interpolation.ClipPaths(null, inset, 0.2));
    }
}
