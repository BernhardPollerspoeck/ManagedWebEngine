using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Fragmentation of a laid-out flow (CSS Fragmentation 3): the break opportunities between its block-level boxes and lines,
/// and the fill of fragmentainers of a given height. Multi-column layout fills columns with it, pagination (#1301) pages.
/// </summary>
internal static class Fragmentation
{
    private const float Epsilon = 0.01f;

    /// <summary>A break opportunity in the one-column flow: its position (the top of what follows), forced or to avoid.</summary>
    public readonly record struct Break(float Y, bool Forced, bool Avoid);

    /// <summary>
    /// The break opportunities between the children of a fragmentable box (whose border box starts at originY), for columns
    /// or, with <paramref name="pages"/>, for pages (#1301): the break-* values of the other fragmentation type are ignored.
    /// </summary>
    public static void CollectBreaks(IReadOnlyList<Fragment> children, float originY, bool avoidInside, List<Break> breaks, bool pages)
    {
        Fragment? previous = null;
        foreach (var fragment in children)
        {
            var box = fragment as BoxFragment;
            if (box is not null && (BoxTreeBuilder.IsOutOfFlow(box.Style) || BoxTreeBuilder.IsFloat(box.Box)))
            {
                continue;
            }

            var top = originY + fragment.Offset.Y;
            if (previous is not null)
            {
                var before = box?.Style.BreakBefore ?? BreakBetween.Auto;
                var after = (previous as BoxFragment)?.Style.BreakAfter ?? BreakBetween.Auto;
                breaks.Add(new Break(top, IsForced(before, pages) || IsForced(after, pages), avoidInside || IsAvoid(before, pages) || IsAvoid(after, pages)));
            }

            if (box is not null && IsFragmentable(box))
            {
                CollectBreaks(box.Children, top, avoidInside || AvoidsInside(box.Style.BreakInside, pages), breaks, pages);
            }

            previous = fragment;
        }
    }

    // A page break also breaks a column (CSS Fragmentation 3, 3.1); a column break does not break a page.
    private static bool IsForced(BreakBetween value, bool pages) => value is BreakBetween.Page or BreakBetween.Left
        or BreakBetween.Right or BreakBetween.Recto or BreakBetween.Verso || !pages && value == BreakBetween.Column;

    private static bool IsAvoid(BreakBetween value, bool pages) =>
        value == BreakBetween.Avoid || value == (pages ? BreakBetween.AvoidPage : BreakBetween.AvoidColumn);

    private static bool AvoidsInside(BreakInside value, bool pages) =>
        value == BreakInside.Avoid || value == (pages ? BreakInside.AvoidPage : BreakInside.AvoidColumn);

    // Block containers and tables break between their children; everything else (lines, replaced elements, table rows, flex
    // and grid containers, scroll containers, nested multi-column containers) is monolithic.
    public static bool IsFragmentable(BoxFragment box) =>
        box.Children.Count > 0 && !box.IsScrollContainer && !box.Style.IsMulticolContainer
        && box.Box is BlockContainerBox or TableWrapperBox or TableBox or TableRowGroupBox;

    // The column (or page) starts that fill columns of the given height (by column index) one after the other; with cutAtLimit
    // (pages) no fragmentainer is taller than its height: each column ends at the last break that
    // fits (one to avoid only if no other fits), at a forced break, or, when nothing fits, at the first break after it.
    public static List<float> Fill(List<Break> breaks, float start, float end, Func<int, float> height, out float used,
        bool cutAtLimit = false)
    {
        var starts = new List<float> { start };
        used = 0;
        var columnStart = start;
        var index = 0;
        while (true)
        {
            while (index < breaks.Count && breaks[index].Y <= columnStart + Epsilon)
            {
                index++;
            }

            var limit = columnStart + Math.Max(height(starts.Count - 1), Epsilon);
            int? forced = null, fitting = null, avoided = null;
            for (var i = index; i < breaks.Count; i++)
            {
                var candidate = breaks[i];
                if (candidate.Forced)
                {
                    forced = i;
                    break;
                }

                if (candidate.Y > limit + Epsilon)
                {
                    break;
                }

                if (candidate.Avoid)
                {
                    avoided = i;
                }
                else
                {
                    fitting = i;
                }
            }

            int? chosen;
            if (forced is { } f && breaks[f].Y <= limit + Epsilon)
            {
                chosen = f;
            }
            else if (end <= limit + Epsilon && forced is null)
            {
                used = Math.Max(used, end - columnStart);
                return starts;
            }
            else
            {
                chosen = fitting ?? avoided ?? (index < breaks.Count ? index : null);
            }

            float nextStart;
            if (chosen is { } next)
            {
                nextStart = breaks[next].Y;
            }
            else if (cutAtLimit && end > limit + Epsilon)
            {
                nextStart = limit;
            }
            else
            {
                used = Math.Max(used, end - columnStart);
                return starts;
            }

            // Pages (cutAtLimit): a monolithic box taller than its page is cut where the page ends, so no page is taller than
            // its own height and the next page starts with the rest.
            if (cutAtLimit && nextStart > limit + Epsilon)
            {
                nextStart = limit;
            }

            used = Math.Max(used, nextStart - columnStart);
            columnStart = nextStart;
            starts.Add(columnStart);
        }
    }
}
