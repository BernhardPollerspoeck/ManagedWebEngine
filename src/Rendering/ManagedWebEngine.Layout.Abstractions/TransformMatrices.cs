using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The matrices of CSS transforms (CSS Transforms 1, §6 and 2, §6 and §13): a box's own transform around its
/// transform-origin, and the perspective a box gives its children. Shared by paint, hit testing and the element geometry
/// script sees (getBoundingClientRect).
/// </summary>
public static class TransformMatrices
{
    /// <summary>
    /// The matrix that maps the box's untransformed coordinates to transformed ones, around transform-origin, for a box with
    /// the style <paramref name="style"/> whose border box is <paramref name="borderBox"/>; null if the box is not transformed.
    /// </summary>
    public static Matrix3D? Of(ComputedStyle style, Rect borderBox)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (!style.HasTransform)
        {
            return null;
        }

        // translate, rotate, scale, then transform, each multiplied in from the right (CSS Transforms 2, §6.1).
        var size = new Size(borderBox.Width, borderBox.Height);
        var matrix = Matrix3D.Identity;
        if (style.Translate is { } translate)
        {
            matrix = Matrix3D.Then(MatrixOf(translate, size), matrix);
        }

        if (style.Rotate is { } rotate)
        {
            matrix = Matrix3D.Then(MatrixOf(rotate, size), matrix);
        }

        if (style.Scale is { } scale)
        {
            matrix = Matrix3D.Then(MatrixOf(scale, size), matrix);
        }

        foreach (var function in style.Transform)
        {
            matrix = Matrix3D.Then(MatrixOf(function, size), matrix);
        }

        var originX = borderBox.X + style.TransformOriginX.Resolve(borderBox.Width);
        var originY = borderBox.Y + style.TransformOriginY.Resolve(borderBox.Height);
        var originZ = style.TransformOriginZ;
        return Matrix3D.Then(Matrix3D.Then(Matrix3D.Translation(-originX, -originY, -originZ), matrix),
            Matrix3D.Translation(originX, originY, originZ));
    }

    /// <summary>
    /// The perspective matrix the box with the style <paramref name="style"/> and the border box <paramref name="borderBox"/>
    /// gives its children, around perspective-origin; null if its perspective is none.
    /// </summary>
    public static Matrix3D? PerspectiveOf(ComputedStyle style, Rect borderBox)
    {
        ArgumentNullException.ThrowIfNull(style);
        if (style.Perspective is not { } distance)
        {
            return null;
        }

        var originX = borderBox.X + style.PerspectiveOriginX.Resolve(borderBox.Width);
        var originY = borderBox.Y + style.PerspectiveOriginY.Resolve(borderBox.Height);
        return Matrix3D.Then(Matrix3D.Then(Matrix3D.Translation(-originX, -originY, 0), Matrix3D.Perspective(distance)),
            Matrix3D.Translation(originX, originY, 0));
    }

    /// <summary>The matrix of one transform function; percentages resolve against <paramref name="size"/>.</summary>
    public static Matrix3D MatrixOf(TransformFunction function, Size size) => function switch
    {
        TranslateTransform t => Matrix3D.Translation(t.X.Resolve(size.Width), t.Y.Resolve(size.Height), t.Z),
        ScaleTransform s => Matrix3D.Identity with { M11 = s.X, M22 = s.Y, M33 = s.Z },
        RotateTransform r => Rotation(r.Degrees, r.AxisX, r.AxisY, r.AxisZ),
        SkewTransform k => Matrix3D.From(new Matrix2D(1, MathF.Tan(Radians(k.YDegrees)), MathF.Tan(Radians(k.XDegrees)), 1, 0, 0)),
        MatrixTransform m => Matrix3D.From(new Matrix2D(m.A, m.B, m.C, m.D, m.E, m.F)),
        PerspectiveTransform { Distance: { } distance } => Matrix3D.Perspective(distance),
        Matrix3DTransform { Values.Count: 16 } m => Matrix3D.FromSpan([.. m.Values]),
        _ => Matrix3D.Identity,
    };

    /// <summary>rotate3d(x, y, z, angle) (CSS Transforms 2, §12): around the normalised axis; a zero axis does not rotate.</summary>
    public static Matrix3D Rotation(float degrees, float axisX, float axisY, float axisZ)
    {
        var length = MathF.Sqrt(axisX * axisX + axisY * axisY + axisZ * axisZ);
        if (length == 0 || !float.IsFinite(length))
        {
            return Matrix3D.Identity;
        }

        float x = axisX / length, y = axisY / length, z = axisZ / length;
        var half = Radians(degrees) / 2;
        var sc = MathF.Sin(half) * MathF.Cos(half);
        var sq = MathF.Sin(half) * MathF.Sin(half);
        return new Matrix3D(
            1 - 2 * (y * y + z * z) * sq, 2 * (x * y * sq + z * sc), 2 * (x * z * sq - y * sc), 0,
            2 * (x * y * sq - z * sc), 1 - 2 * (x * x + z * z) * sq, 2 * (y * z * sq + x * sc), 0,
            2 * (x * z * sq + y * sc), 2 * (y * z * sq - x * sc), 1 - 2 * (x * x + y * y) * sq, 0,
            0, 0, 0, 1);
    }

    private static float Radians(float degrees) => degrees * MathF.PI / 180;
}
