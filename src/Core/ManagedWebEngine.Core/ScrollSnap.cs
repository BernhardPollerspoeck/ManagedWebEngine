using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>A snap area (CSS Scroll Snap 1, §6): its border box grown by scroll-margin, relative to its scroller's origin at scroll offset 0.</summary>
internal sealed record SnapArea(Element Element, Rect Area, ScrollSnapAlign AlignX, ScrollSnapAlign AlignY, bool Always);

/// <summary>
/// A scroll snap container (CSS Scroll Snap 1): the axes it snaps in, whether mandatory, its snapport (the scrollport
/// shrunk by scroll-padding) in the coordinates of its areas, its largest scroll offset and its snap areas.
/// </summary>
internal sealed record SnapContainer(bool SnapX, bool SnapY, bool Mandatory, Rect Snapport, Point MaxOffset, IReadOnlyList<SnapArea> Areas)
{
    /// <summary>
    /// The snap container of a scroller with <paramref name="style"/> (the root element's for the viewport) and the
    /// scrollport <paramref name="scrollport"/>; null if its scroll-snap-type is none or it has no snap areas.
    /// </summary>
    public static SnapContainer? Of(ComputedStyle style, Rect scrollport, Point maxOffset, IReadOnlyList<SnapArea> areas)
    {
        if (style.ScrollSnapAxis == ScrollSnapAxis.None || areas.Count == 0)
        {
            return null;
        }

        var snapX = style.ScrollSnapAxis is ScrollSnapAxis.X or ScrollSnapAxis.Inline or ScrollSnapAxis.Both;
        var snapY = style.ScrollSnapAxis is ScrollSnapAxis.Y or ScrollSnapAxis.Block or ScrollSnapAxis.Both;
        var left = style.ScrollPaddingLeft.Resolve(scrollport.Width);
        var right = style.ScrollPaddingRight.Resolve(scrollport.Width);
        var top = style.ScrollPaddingTop.Resolve(scrollport.Height);
        var bottom = style.ScrollPaddingBottom.Resolve(scrollport.Height);
        var snapport = new Rect(scrollport.X + left, scrollport.Y + top, Math.Max(0, scrollport.Width - left - right),
            Math.Max(0, scrollport.Height - top - bottom));
        return new SnapContainer(snapX, snapY, style.ScrollSnapStrictness == ScrollSnapStrictness.Mandatory, snapport, maxOffset, areas);
    }
}

/// <summary>
/// The choice of a snap position (CSS Scroll Snap 1, §7), per axis. A scroll with a direction (wheel, keys, scrollbar
/// paging, scrollBy) takes the snap position nearest to its end among those past its start in that direction, so a
/// short wheel step still moves to the next item; one without (scrollTo, the end of a scrollbar drag, a resize) the
/// nearest to its end. An area with scroll-snap-stop: always that lies between the start and that position stops the
/// scroll there. Mandatory always snaps; proximity only within a third of the snapport (Chrome's range).
/// </summary>
internal static class ScrollSnap
{
    /// <summary>The share of the snapport's size within which a proximity container snaps.</summary>
    internal const float ProximityShare = 1 / 3f;

    /// <summary>
    /// The snapped offset of a scroll of <paramref name="container"/> from <paramref name="start"/> to
    /// <paramref name="end"/> (clamped), with the snap area chosen on each axis (null where it did not snap).
    /// <paramref name="direction"/> is the scroll's sign per axis (0 for none).
    /// </summary>
    public static (Point Offset, Element? AreaX, Element? AreaY) Snap(SnapContainer container, Point start, Point end, Point direction)
    {
        var (x, areaX) = container.SnapX
            ? Axis(container, horizontal: true, start.X, end.X, Math.Sign(direction.X))
            : (end.X, null);
        var (y, areaY) = container.SnapY
            ? Axis(container, horizontal: false, start.Y, end.Y, Math.Sign(direction.Y))
            : (end.Y, null);
        return (new Point(Math.Clamp(x, 0, container.MaxOffset.X), Math.Clamp(y, 0, container.MaxOffset.Y)), areaX, areaY);
    }

    /// <summary>The offset at which <paramref name="area"/> is snapped on each axis the container snaps it in (else <paramref name="current"/>).</summary>
    public static Point PositionOf(SnapContainer container, SnapArea area, Point current)
    {
        var x = container.SnapX && Position(container, area, horizontal: true) is { } px ? px : current.X;
        var y = container.SnapY && Position(container, area, horizontal: false) is { } py ? py : current.Y;
        return new Point(x, y);
    }

    /// <summary>
    /// Where a scroller that snapped to <paramref name="areaX"/> and <paramref name="areaY"/> at <paramref name="snappedAt"/>
    /// goes after a layout: their snap positions now (an axis whose area is gone keeps its offset), or null when they did
    /// not move, so the layout leaves the scroller where it is.
    /// </summary>
    public static Point? Resnap(SnapContainer container, Element? areaX, Element? areaY, Point snappedAt)
    {
        var target = snappedAt;
        if (areaX is not null && container.Areas.FirstOrDefault(area => area.Element == areaX) is { } x)
        {
            target = target with { X = PositionOf(container, x, snappedAt).X };
        }

        if (areaY is not null && container.Areas.FirstOrDefault(area => area.Element == areaY) is { } y)
        {
            target = target with { Y = PositionOf(container, y, snappedAt).Y };
        }

        return Math.Abs(target.X - snappedAt.X) < 0.5f && Math.Abs(target.Y - snappedAt.Y) < 0.5f ? null : target;
    }

    private static (float Offset, Element? Area) Axis(SnapContainer container, bool horizontal, float start, float end, int direction)
    {
        var max = horizontal ? container.MaxOffset.X : container.MaxOffset.Y;
        end = Math.Clamp(end, 0, max);
        var candidates = new List<(float Position, SnapArea Area)>();
        foreach (var area in container.Areas)
        {
            if (Position(container, area, horizontal) is { } position)
            {
                candidates.Add((position, area));
            }
        }

        if (candidates.Count == 0)
        {
            return (end, null);
        }

        var ahead = direction == 0 ? candidates : candidates.Where(c => (c.Position - start) * direction > 0.5f).ToList();
        if (ahead.Count == 0)
        {
            // Nothing further that way (the end of the range): the nearest one, which may be where the scroll started.
            ahead = candidates;
        }

        var chosen = ahead.MinBy(c => Math.Abs(c.Position - end));
        if (direction != 0)
        {
            // scroll-snap-stop: always (§6.2.3): a scroll does not pass over such an area.
            foreach (var stop in ahead.Where(c => c.Area.Always && (c.Position - start) * direction > 0.5f
                         && (chosen.Position - c.Position) * direction > 0.5f).OrderBy(c => Math.Abs(c.Position - start)))
            {
                chosen = stop;
                break;
            }
        }

        var snapportSize = horizontal ? container.Snapport.Width : container.Snapport.Height;
        if (!container.Mandatory && Math.Abs(chosen.Position - end) > snapportSize * ProximityShare)
        {
            return (end, null);
        }

        return (chosen.Position, chosen.Area.Element);
    }

    // The scroll offset that aligns the area in the snapport (§6.1), clamped to the scroll range; null if it does not snap on that axis.
    private static float? Position(SnapContainer container, SnapArea snapArea, bool horizontal)
    {
        var align = horizontal ? snapArea.AlignX : snapArea.AlignY;
        var (areaStart, areaSize) = horizontal ? (snapArea.Area.X, snapArea.Area.Width) : (snapArea.Area.Y, snapArea.Area.Height);
        var (portStart, portSize) = horizontal ? (container.Snapport.X, container.Snapport.Width) : (container.Snapport.Y, container.Snapport.Height);
        float? position = align switch
        {
            ScrollSnapAlign.Start => areaStart - portStart,
            ScrollSnapAlign.End => areaStart + areaSize - (portStart + portSize),
            ScrollSnapAlign.Center => areaStart + areaSize / 2 - (portStart + portSize / 2),
            _ => null,
        };
        var max = horizontal ? container.MaxOffset.X : container.MaxOffset.Y;
        return position is { } p ? Math.Clamp(p, 0, max) : null;
    }

    /// <summary>
    /// The snap areas of the scroller whose box is <paramref name="scroller"/> (the root fragment for the viewport): the
    /// boxes inside it with a scroll-snap-align, not those of a scroll container inside it (they belong to that one), nor
    /// fixed boxes; relative to the scroller's border box (the document origin for the viewport), grown by scroll-margin.
    /// </summary>
    public static List<SnapArea> AreasOf(Fragment scroller, bool viewport)
    {
        var areas = new List<SnapArea>();
        Collect(scroller, viewport ? scroller.Offset : default, areas, isScroller: !viewport);
        return areas;
    }

    private static void Collect(Fragment fragment, Point origin, List<SnapArea> areas, bool isScroller)
    {
        IReadOnlyList<Fragment> children;
        switch (fragment)
        {
            case BoxFragment box:
                if (!isScroller && box.Style.Position == Css.Position.Fixed)
                {
                    return;
                }

                var style = box.Style;
                if (!isScroller && box.Node is Element element
                    && (style.ScrollSnapAlignBlock != ScrollSnapAlign.None || style.ScrollSnapAlignInline != ScrollSnapAlign.None)
                    && !areas.Exists(area => area.Element == element))
                {
                    var rect = new Rect(origin.X - style.ScrollMarginLeft, origin.Y - style.ScrollMarginTop,
                        box.Size.Width + style.ScrollMarginLeft + style.ScrollMarginRight,
                        box.Size.Height + style.ScrollMarginTop + style.ScrollMarginBottom);
                    areas.Add(new SnapArea(element, rect, style.ScrollSnapAlignInline, style.ScrollSnapAlignBlock,
                        style.ScrollSnapStop == ScrollSnapStop.Always));
                }

                if (!isScroller && box.IsScrollContainer)
                {
                    return;
                }

                children = box.Children;
                break;
            case LineFragment line:
                children = line.Children;
                break;
            default:
                return;
        }

        foreach (var child in children)
        {
            Collect(child, new Point(origin.X + child.Offset.X, origin.Y + child.Offset.Y), areas, isScroller: false);
        }
    }
}
