using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Positioned;

/// <summary>
/// The offset of a stickily positioned box (CSS Positioned Layout 3, §3.4): layout places it like a static box; the paint
/// phase and hit testing move it by this offset, so it follows the scroll offsets without a relayout.
/// </summary>
/// <remarks>
/// The sticky view rectangle is the scrollport of the box's nearest scroll container (the viewport, if there is none), shrunk
/// by the box's non-auto insets (percentages against the scrollport's size). Where the box's border box leaves that rectangle
/// on an inset's side, the box is moved back into it, but never so far that its margin box leaves its containing block. If
/// top and bottom both apply, top wins; if left and right both apply, left wins (left-to-right).
/// </remarks>
internal static class StickyPosition
{
    /// <summary>
    /// The offset of the sticky box <paramref name="style"/> at <paramref name="borderBox"/>, inside the content box
    /// <paramref name="containingBlock"/> of its containing block and the <paramref name="scrollport"/> of its nearest scroll
    /// container, all in one coordinate space (with the scroll offsets applied).
    /// </summary>
    public static Point Offset(ComputedStyle style, Rect borderBox, Rect containingBlock, Rect scrollport)
    {
        ArgumentNullException.ThrowIfNull(style);
        var margin = BoxModel.ResolveEdges(style, containingBlock.Width).Margin;
        var x = Axis(Inset(style.Left, scrollport.Width), Inset(style.Right, scrollport.Width), borderBox.X, borderBox.Width,
            margin.Left, margin.Right, containingBlock.X, containingBlock.Width, scrollport.X, scrollport.Width);
        var y = Axis(Inset(style.Top, scrollport.Height), Inset(style.Bottom, scrollport.Height), borderBox.Y, borderBox.Height,
            margin.Top, margin.Bottom, containingBlock.Y, containingBlock.Height, scrollport.Y, scrollport.Height);
        return new Point(x, y);
    }

    // One axis: start/end are the insets (left/top, right/bottom), null for auto.
    private static float Axis(float? start, float? end, float boxStart, float boxSize, float marginStart, float marginEnd,
        float blockStart, float blockSize, float portStart, float portSize)
    {
        var boxEnd = boxStart + boxSize;
        if (start is { } s)
        {
            // Down (right) to the view's start edge, at most until the margin box reaches the containing block's end.
            var shift = Math.Min(portStart + s - boxStart, blockStart + blockSize - (boxEnd + marginEnd));
            if (shift > 0)
            {
                return shift;
            }
        }

        if (end is { } e)
        {
            // Up (left) to the view's end edge, at most until the margin box reaches the containing block's start.
            var shift = Math.Max(portStart + portSize - e - boxEnd, blockStart - (boxStart - marginStart));
            if (shift < 0)
            {
                return shift;
            }
        }

        return 0;
    }

    private static float? Inset(LengthPercentageAuto value, float basis) =>
        value.Kind is LengthKind.Length or LengthKind.Percentage ? value.Resolve(basis) : null;
}
