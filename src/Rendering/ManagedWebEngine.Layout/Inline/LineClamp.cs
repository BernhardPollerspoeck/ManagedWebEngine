using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Inline;

/// <summary>
/// Line clamping (CSS Overflow 4 §4.3 line-clamp, and -webkit-line-clamp on a vertical -webkit-box as browsers implement
/// it): a block container with more lines than its clamp ends after the Nth line, counted in block order through its
/// in-flow block descendants that do not establish a formatting context of their own (as Chrome does). That line ends
/// with an ellipsis; the content after it stays laid out below the clamp point, so overflow: hidden hides it. A box
/// whose content has no more lines than the clamp is left as it is.
/// </summary>
internal static class LineClamp
{
    public static LayoutResult Apply(Box box, LayoutResult result, in ConstraintSpace space, ILayoutContext context)
    {
        if (box.Style.EffectiveLineClamp is not { } count || box is not BlockContainerBox)
        {
            return result;
        }

        var fragment = result.Fragment;
        if (CountLines(fragment) <= count)
        {
            return result;
        }

        var remaining = count;
        var bottom = 0f;
        var clamped = Clamp(fragment, 0, ref remaining, ref bottom, context);
        var edges = BoxModel.ResolveEdges(box.Style, space.PercentageResolutionInlineSize);
        var contentTop = fragment.Border.Top + fragment.Padding.Top;
        var height = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, Math.Max(0, bottom - contentTop));
        return result with { Fragment = Copy(clamped, new Size(fragment.Size.Width, height), clamped.Children) };
    }

    private static int CountLines(BoxFragment fragment)
    {
        var lines = 0;
        foreach (var child in fragment.Children)
        {
            lines += child switch
            {
                LineFragment => 1,
                BoxFragment nested when ContinuesTheClamp(nested) => CountLines(nested),
                _ => 0,
            };
        }

        return lines;
    }

    // The fragment with its line number remaining (counted from 1) ellipsized; bottom becomes that line's bottom edge,
    // relative to the clamped box (originY is the fragment's top there).
    private static BoxFragment Clamp(BoxFragment fragment, float originY, ref int remaining, ref float bottom, ILayoutContext context)
    {
        var children = new List<Fragment>(fragment.Children.Count);
        var changed = false;
        foreach (var child in fragment.Children)
        {
            if (remaining > 0 && child is LineFragment line && --remaining == 0)
            {
                bottom = originY + line.Offset.Y + line.Size.Height;
                children.Add(InlineFormattingContext.EllipsizeClampedLine(line, fragment.Style, context));
                changed = true;
            }
            else if (remaining > 0 && child is BoxFragment nested && ContinuesTheClamp(nested))
            {
                var clamped = Clamp(nested, originY + nested.Offset.Y, ref remaining, ref bottom, context);
                changed |= !ReferenceEquals(clamped, nested);
                children.Add(clamped);
            }
            else
            {
                children.Add(child);
            }
        }

        return changed ? Copy(fragment, fragment.Size, children) : fragment;
    }

    // An in-flow block container in the clamped box's formatting context: its lines count on.
    private static bool ContinuesTheClamp(BoxFragment fragment) =>
        fragment.Box is BlockContainerBox { EstablishesBfc: false } box
        && box.Style.Position is not (Position.Absolute or Position.Fixed)
        && box.Style.Float == Float.None;

    private static BoxFragment Copy(BoxFragment fragment, Size size, IReadOnlyList<Fragment> children) =>
        new(fragment.Offset, size, fragment.Box, fragment.Style, fragment.Border, fragment.Padding, children, fragment.ClipsOverflow,
            fragment.Background)
        {
            IsScrollContainer = fragment.IsScrollContainer,
            ScrollableOverflow = fragment.ScrollableOverflow,
            ColumnRules = fragment.ColumnRules,
            VerticalScrollbarWidth = fragment.VerticalScrollbarWidth,
            HorizontalScrollbarHeight = fragment.HorizontalScrollbarHeight,
        };
}
