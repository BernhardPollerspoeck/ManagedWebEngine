using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// Smooth scrolling and scroll snap of the context's scrollers (#1292): the viewport (keyed by the document, its style the
/// root element's) and the scroll containers. User scrolls (wheel, keys, scrollbar paging) of a snap container animate to
/// the snap position in their direction; the end of a scrollbar drag snaps to the nearest one. Script scrolls snap too and
/// animate when asked to (behavior: 'smooth', or 'auto' on a scroller with scroll-behavior: smooth). The snap areas chosen
/// last are kept per scroller with the offset they were snapped at, so a layout that moves them (a resize) re-snaps to
/// them; a scroll outside these paths (a thumb drag, the host's scrollbar) forgets them (<see cref="ForgetSnap"/>).
/// </summary>
internal sealed partial class BrowsingContext
{
    /// <summary>The smooth scrolls of the context's scrollers, on the page's clock.</summary>
    public ScrollAnimations ScrollAnimations { get; } = new(() => Stopwatch.GetElapsedTime(0).TotalMilliseconds);

    /// <summary>The snap areas each scroller snapped to last, per axis (null where it did not snap), and the offset it snapped to.</summary>
    public Dictionary<Node, (Element? X, Element? Y, Point At)> SnapTargets { get; } = [];

    /// <summary>
    /// A scroll that does not snap moved <paramref name="scroller"/> (the document for the viewport): it rests where it was
    /// put and no layout re-snaps it to the areas of an earlier snap.
    /// </summary>
    public void ForgetSnap(Node? scroller)
    {
        if (scroller is not null)
        {
            SnapTargets.Remove(scroller);
        }
    }

    /// <summary>The scroll container of the last layout for <paramref name="element"/>; null if it is none.</summary>
    public ScrollContainer? ScrollContainerOf(Node element)
    {
        foreach (var container in ScrollContainers)
        {
            if (container.Element == element)
            {
                return container;
            }
        }

        return null;
    }

    /// <summary>
    /// A user scroll by <paramref name="delta"/> (CSS px) of a scroll container, or of the viewport for null. A snap
    /// container animates to the snap position in that direction (from the target of a running animation, so wheel
    /// steps add up); others move at once, or with <paramref name="smooth"/> (a wheel click, #1459) in a short ease-out from
    /// the target of a running animation, so quick clicks add up without jumping. False if the scroller cannot move that
    /// way, so the scroll chains on.
    /// </summary>
    public bool UserScrollBy(ScrollContainer? container, Point delta, bool smooth = false)
    {
        // Nothing to move this way (a vertical wheel over a carousel): the scroll chains on, the carousel does not snap.
        if (Document is null || delta == default)
        {
            return false;
        }

        var key = ScrollerKey(container);
        var current = OffsetOf(container);
        if (SnapContainerOf(container) is { } snap)
        {
            var start = ScrollAnimations.TargetOf(key) ?? current;
            var (target, areaX, areaY) = ScrollSnap.Snap(snap, start, new Point(start.X + delta.X, start.Y + delta.Y), delta);
            if (Near(target, start))
            {
                return false;
            }

            SnapTargets[key] = (areaX, areaY, target);
            ScrollAnimations.Start(key, current, target);
            _page.RequestFrame();
            return true;
        }

        SnapTargets.Remove(key);
        if (smooth)
        {
            var from = ScrollAnimations.TargetOf(key) ?? current;
            var to = Clamp(container, new Point(from.X + delta.X, from.Y + delta.Y));
            if (Near(to, from))
            {
                return false;
            }

            ScrollAnimations.StartWheel(key, current, to);
            _page.RequestFrame();
            return true;
        }

        ScrollAnimations.Cancel(key);
        return SetOffset(container, new Point(current.X + delta.X, current.Y + delta.Y));
    }

    /// <summary>A user scroll of a snap container ended where it is (a scrollbar drag): it snaps to the nearest snap position.</summary>
    public void SnapAfterUserScroll(ScrollContainer? container)
    {
        if (Document is null || SnapContainerOf(container) is not { } snap)
        {
            return;
        }

        var key = ScrollerKey(container);
        var current = OffsetOf(container);
        var (target, areaX, areaY) = ScrollSnap.Snap(snap, current, current, default);
        SnapTargets[key] = (areaX, areaY, target);
        ScrollAnimations.Start(key, current, target);
        _page.RequestFrame();
    }

    /// <summary>
    /// A script scroll of a scroll container, or of the viewport for null, to <paramref name="target"/>: snapped in a snap
    /// container (in the direction of <paramref name="direction"/>, 0 for none), smooth for <paramref name="behavior"/>
    /// smooth, or auto with scroll-behavior: smooth on the scroller; instant otherwise.
    /// </summary>
    public void ScriptScroll(ScrollContainer? container, Point target, ScriptScrollBehavior behavior, Point direction = default)
    {
        if (Document is null)
        {
            return;
        }

        var key = ScrollerKey(container);
        var current = OffsetOf(container);
        if (SnapContainerOf(container) is { } snap)
        {
            (target, var areaX, var areaY) = ScrollSnap.Snap(snap, current, target, direction);
            SnapTargets[key] = (areaX, areaY, target);
        }
        else
        {
            SnapTargets.Remove(key);
        }

        var smooth = behavior == ScriptScrollBehavior.Smooth
                     || (behavior == ScriptScrollBehavior.Auto && ScrollerStyle(container)?.ScrollBehavior == ScrollBehavior.Smooth);
        if (smooth)
        {
            ScrollAnimations.Start(key, current, Clamp(container, target));
            _page.RequestFrame();
            return;
        }

        ScrollAnimations.Cancel(key);
        SetOffset(container, target);
    }

    /// <summary>Moves the animating scrollers to their positions of this frame (before the frame's scroll events).</summary>
    public void TickScrollAnimations()
    {
        foreach (var (scroller, position, _) in ScrollAnimations.Tick())
        {
            if (scroller == Document)
            {
                SetOffset(null, position);
            }
            else if (ScrollContainerOf(scroller) is { } container)
            {
                SetOffset(container, position);
            }
            else
            {
                ScrollAnimations.Cancel(scroller);
            }
        }
    }

    /// <summary>
    /// After a layout: each scroller that snapped and does not animate follows its snap areas when the layout moved their
    /// snap positions (a resize, a layout change); a layout that leaves them where they were changes nothing, so the
    /// scroller keeps any offset it was given since. Scrollers that are gone, or no longer snap, are forgotten.
    /// </summary>
    public void Resnap()
    {
        foreach (var (key, (areaX, areaY, at)) in SnapTargets.ToList())
        {
            var container = key == Document ? null : ScrollContainerOf(key);
            if ((key != Document && container is null) || SnapContainerOf(container) is not { } snap)
            {
                SnapTargets.Remove(key);
                continue;
            }

            if (ScrollAnimations.IsAnimating(key) || ScrollSnap.Resnap(snap, areaX, areaY, at) is not { } position)
            {
                continue;
            }

            SnapTargets[key] = (areaX, areaY, position);
            SetOffset(container, position);
        }
    }

    /// <summary>The snap container of a scroll container, or of the viewport for null; null if it does not snap.</summary>
    internal SnapContainer? SnapContainerOf(ScrollContainer? container)
    {
        if (ScrollerStyle(container) is not { ScrollSnapAxis: not ScrollSnapAxis.None } style)
        {
            return null;
        }

        if (container is not null)
        {
            return SnapContainer.Of(style, container.Fragment.Scrollport, container.Fragment.MaxScrollOffset,
                ScrollSnap.AreasOf(container.Fragment, viewport: false));
        }

        return Fragments is { } fragments
            ? SnapContainer.Of(style, new Rect(0, 0, Viewport.Width, Viewport.Height), MaxViewportScroll(),
                ScrollSnap.AreasOf(fragments.Root, viewport: true))
            : null;
    }

    private Node ScrollerKey(ScrollContainer? container) => container?.Element ?? (Node)Document!;

    private Point OffsetOf(ScrollContainer? container) =>
        container is null ? Scroll : ElementScroll.GetValueOrDefault(container.Element);

    // The viewport's scrolling box is the root element's (CSSOM View): its scroll-behavior and scroll snap properties.
    private ComputedStyle? ScrollerStyle(ScrollContainer? container) =>
        container?.Fragment.Style ?? (Document?.DocumentElement is { } root ? ElementStyle.Of(root)?.Style : null);

    private Point MaxViewportScroll() => RenderingPipeline.ClampScroll(new Point(float.MaxValue, float.MaxValue), DocumentSize, Viewport);

    private Point Clamp(ScrollContainer? container, Point offset) =>
        container?.Clamp(offset) ?? RenderingPipeline.ClampScroll(offset, DocumentSize, Viewport);

    /// <summary>Sets a scroller's offset at once, clamped; false if that did not change it.</summary>
    private bool SetOffset(ScrollContainer? container, Point offset)
    {
        if (container is null)
        {
            return ScrollTo(offset);
        }

        var clamped = container.Clamp(offset);
        if (ElementScroll.GetValueOrDefault(container.Element) == clamped)
        {
            return false;
        }

        ElementScroll[container.Element] = clamped;
        _page.RequestFrame();
        return true;
    }

    /// <summary>
    /// HTML "scroll to the fragment" of a document that finished parsing (#1332): the viewport scrolls so the top of the
    /// element the URL's fragment names (<see cref="TargetElement"/>) is at its top, and its left edge to the viewport's
    /// left where it lies outside horizontally, as a fragment navigation in the document does. A fragment that names no
    /// element, "top" and an element inside fixed positioning leave the viewport at the top.
    /// </summary>
    public void ScrollToFragment(Document document)
    {
        var id = Uri.UnescapeDataString(document.Url.Fragment);
        if (id.Length == 0 || Document != document || TargetElement.Find(document, id) is not { } element)
        {
            return;
        }

        _page.UpdateLayoutNow();
        if (Fragments is not { } fragments || FindBorderBox(fragments.Root, default, element) is not { } box)
        {
            return;
        }

        var x = box.X < Scroll.X || box.X + box.Width > Scroll.X + Viewport.Width ? box.X : Scroll.X;
        ScriptScroll(null, new Point(x, box.Y), ScriptScrollBehavior.Auto);
    }

    // The document position of the first border box of the element, outside fixed positioning; null if it has none.
    private static Rect? FindBorderBox(Fragment fragment, Point origin, Element element)
    {
        var position = new Point(origin.X + fragment.Offset.X, origin.Y + fragment.Offset.Y);
        IReadOnlyList<Fragment> children;
        switch (fragment)
        {
            case BoxFragment box when box.Style.Position == Position.Fixed:
                return null;
            case BoxFragment box when box.Node == element:
                return new Rect(position.X, position.Y, box.Size.Width, box.Size.Height);
            case BoxFragment box:
                children = box.Children;
                break;
            case LineFragment line:
                children = line.Children;
                break;
            default:
                return null;
        }

        foreach (var child in children)
        {
            if (FindBorderBox(child, position, element) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static bool Near(Point a, Point b) => Math.Abs(a.X - b.X) < 0.5f && Math.Abs(a.Y - b.Y) < 0.5f;
}
