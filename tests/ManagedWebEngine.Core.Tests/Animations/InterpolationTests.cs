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
    public void Transforms_3D_interpolate_through_decomposed_matrices()
    {
        // rotateY(0) to rotateY(90deg) through a list of other kinds: the quaternion halfway is a 45 degree turn about y.
        var a = ComputedStyle.Initial with { Transform = [new TranslateTransform(default, default, 10)] };
        var b = ComputedStyle.Initial with { Transform = [new RotateTransform(90, 0, 1, 0)] };

        var half = Assert.IsType<Matrix3DTransform>(Assert.Single(Interpolation.Blend(PropertyId.Transform, a, b, 0.5, a).Transform));

        var (sin, cos) = MathF.SinCos(MathF.PI / 4);
        Assert.Equal(cos, half.Values[0], 4);
        Assert.Equal(-sin, half.Values[2], 4);
        Assert.Equal(sin, half.Values[8], 4);
        Assert.Equal(5, half.Values[14], 4);
    }

    [Fact]
    public void Rotations_about_one_axis_interpolate_the_angle_and_others_the_quaternion()
    {
        var a = ComputedStyle.Initial with { Rotate = new RotateTransform(0, 1, 0, 0) };
        var b = ComputedStyle.Initial with { Rotate = new RotateTransform(180, 1, 0, 0) };
        Assert.Equal(new RotateTransform(90, 1, 0, 0), Interpolation.Blend(PropertyId.Rotate, a, b, 0.5, a).Rotate);

        var x = ComputedStyle.Initial with { Rotate = new RotateTransform(90, 1, 0, 0) };
        var y = ComputedStyle.Initial with { Rotate = new RotateTransform(90, 0, 1, 0) };
        var mid = Interpolation.Blend(PropertyId.Rotate, x, y, 0.5, x).Rotate!;
        Assert.Equal(mid.AxisX, mid.AxisY, 4);
        Assert.Equal(0, mid.AxisZ, 4);
        // Halfway between the quaternions of the two quarter turns: 2·acos(cos 45° / cos 30°).
        Assert.Equal(70.53f, mid.Degrees, 1);

        var z = ComputedStyle.Initial with { Transform = [new TranslateTransform(default, default, 0)] };
        var far = ComputedStyle.Initial with { Transform = [new TranslateTransform(default, default, 100)] };
        Assert.Equal([new TranslateTransform(default, default, 25)], Interpolation.Blend(PropertyId.Transform, z, far, 0.25, z).Transform);
    }
}
