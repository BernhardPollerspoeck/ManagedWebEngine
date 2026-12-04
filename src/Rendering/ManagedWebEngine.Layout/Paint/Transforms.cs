using ManagedWebEngine.Css;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>The used transform of a box (CSS Transforms 1, §6 and 2, §6), shared by paint, hit testing and the scrollable size.</summary>
internal static class Transforms
{
    /// <summary>
    /// The matrix that maps the box's untransformed coordinates to transformed ones, around transform-origin, for a box whose
    /// border box is <paramref name="borderBox"/>; null if the box is not transformed. Non-atomic inline boxes are not transformable.
    /// </summary>
    public static Matrix3D? Of(BoxFragment box, Rect borderBox) => box.Box is InlineBox ? null : Of(box.Style, borderBox);

    /// <summary>The matrix of <see cref="Of(BoxFragment, Rect)"/> for a transformable box with the style <paramref name="style"/>.</summary>
    public static Matrix3D? Of(ComputedStyle style, Rect borderBox) => TransformMatrices.Of(style, borderBox);

    /// <summary>
    /// True if <paramref name="box"/> keeps its children in its 3D space (transform-style: preserve-3d), which the grouping
    /// properties prevent (CSS Transforms 2, §5: overflow other than visible, opacity below 1, a filter, a backdrop-filter,
    /// a mix-blend-mode other than normal, isolation: isolate, a clip-path, a mask).
    /// </summary>
    public static bool Preserves3D(BoxFragment box) =>
        box.Style.TransformStyle == TransformStyle.Preserve3D && box.Box is not InlineBox && box.Style.Opacity >= 1
        && box.Style.OverflowX == Overflow.Visible && box.Style.OverflowY == Overflow.Visible && box.Style.Filter.Count == 0
        && box.Style.BackdropFilter.Count == 0 && box.Style.MixBlendMode == BlendMode.Normal && box.Style.Isolation != Isolation.Isolate
        && box.Style.ClipPath is null && !box.Style.HasMask;

    /// <summary>
    /// True if <paramref name="box"/> has backface-visibility: hidden and its back faces the viewer through
    /// <paramref name="matrix"/>, its accumulated 3D matrix (CSS Transforms 2, §11); a box without a matrix faces the viewer.
    /// </summary>
    public static bool HidesBackFace(BoxFragment box, Matrix3D? matrix) =>
        box.Style.BackfaceVisibility == BackfaceVisibility.Hidden && box.Box is not InlineBox && matrix is { IsBackFacing: true };

    /// <summary>True if <paramref name="child"/> is a child box of <paramref name="parent"/> (also inside its lines).</summary>
    public static bool IsChild(BoxFragment parent, BoxFragment child)
    {
        foreach (var fragment in parent.Children)
        {
            if (fragment == child || (fragment is LineFragment line && line.Children.Contains(child)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The point of the box's plane drawn at <paramref name="point"/> through <paramref name="matrix"/>; null if none.</summary>
    public static Point? Unproject(Matrix3D matrix, Point point) => matrix.TryUnproject(point, out var plane) ? plane : null;
}
