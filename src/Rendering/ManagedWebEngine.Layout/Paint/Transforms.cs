using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>The used 2D transform of a box (CSS Transforms 1, §6 and 2, §6), shared by paint, hit testing and the scrollable size.</summary>
internal static class Transforms
{
    /// <summary>
    /// The matrix that maps the box's untransformed coordinates to transformed ones, around transform-origin, for a box whose
    /// border box is <paramref name="borderBox"/>; null if the box is not transformed. Non-atomic inline boxes are not transformable.
    /// </summary>
    public static Matrix2D? Of(BoxFragment box, Rect borderBox) => box.Box is InlineBox ? null : Of(box.Style, borderBox);

    /// <summary>The matrix of <see cref="Of(BoxFragment, Rect)"/> for a transformable box with the style <paramref name="style"/>.</summary>
    public static Matrix2D? Of(ComputedStyle style, Rect borderBox)
    {
        if (!style.HasTransform)
        {
            return null;
        }

        // translate, rotate, scale, then transform, each multiplied in from the right (CSS Transforms 2, §6.1).
        var size = new Size(borderBox.Width, borderBox.Height);
        var matrix = Matrix2D.Identity;
        if (style.Translate is { } translate)
        {
            matrix = Matrix2D.Then(MatrixOf(translate, size), matrix);
        }

        if (style.Rotate is { } rotate)
        {
            matrix = Matrix2D.Then(MatrixOf(rotate, size), matrix);
        }

        if (style.Scale is { } scale)
        {
            matrix = Matrix2D.Then(MatrixOf(scale, size), matrix);
        }

        foreach (var function in style.Transform)
        {
            matrix = Matrix2D.Then(MatrixOf(function, size), matrix);
        }

        var originX = borderBox.X + Resolve(style.TransformOriginX, borderBox.Width);
        var originY = borderBox.Y + Resolve(style.TransformOriginY, borderBox.Height);
        return Matrix2D.Then(Matrix2D.Then(Matrix2D.Translation(-originX, -originY), matrix), Matrix2D.Translation(originX, originY));
    }

    private static Matrix2D MatrixOf(TransformFunction function, Size size) => function switch
    {
        TranslateTransform t => Matrix2D.Translation(Resolve(t.X, size.Width), Resolve(t.Y, size.Height)),
        ScaleTransform s => new Matrix2D(s.X, 0, 0, s.Y, 0, 0),
        RotateTransform r => Rotation(r.Degrees),
        SkewTransform k => new Matrix2D(1, MathF.Tan(Radians(k.YDegrees)), MathF.Tan(Radians(k.XDegrees)), 1, 0, 0),
        MatrixTransform m => new Matrix2D(m.A, m.B, m.C, m.D, m.E, m.F),
        _ => Matrix2D.Identity,
    };

    private static Matrix2D Rotation(float degrees)
    {
        var (sin, cos) = MathF.SinCos(Radians(degrees));
        return new Matrix2D(cos, sin, -sin, cos, 0, 0);
    }

    private static float Radians(float degrees) => degrees * MathF.PI / 180;

    private static float Resolve(LengthPercentage value, float basis) => value.IsPercentage ? value.Value / 100 * basis : value.Value;
}
