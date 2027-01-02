using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// A scroll container of the last frame: its element, its fragment and its border box origin in document coordinates (CSS
/// px; for a container inside a fixed box in viewport coordinates, <see cref="InFixed"/>), already moved by the scroll offsets
/// of the containers around it.
/// </summary>
internal sealed record ScrollContainer(Element Element, BoxFragment Fragment, Point Origin, bool InFixed)
{
    /// <summary>Whether the user may scroll it along an axis: overflow auto or scroll (hidden scrolls only by script).</summary>
    public bool UserScrollableX => Fragment.Style.OverflowX is Overflow.Auto or Overflow.Scroll && Fragment.MaxScrollOffset.X > 0;

    public bool UserScrollableY => Fragment.Style.OverflowY is Overflow.Auto or Overflow.Scroll && Fragment.MaxScrollOffset.Y > 0;

    /// <summary>The offset kept inside the container's scroll range.</summary>
    public Point Clamp(Point offset) => new(Math.Clamp(offset.X, 0, Fragment.MaxScrollOffset.X),
        Math.Clamp(offset.Y, 0, Fragment.MaxScrollOffset.Y));
}

/// <summary>
/// The scroll offsets of the scroll containers live here per element (fragments are rebuilt on every layout): collected from
/// the fragment tree after each layout, offsets of elements that are no longer scroll containers are dropped, the others
/// clamped to the (maybe smaller) content.
/// </summary>
internal static class ScrollContainers
{
    /// <summary>The scroll containers of <paramref name="fragments"/> in tree order (outer before inner).</summary>
    public static List<ScrollContainer> Collect(FragmentTree fragments, IReadOnlyDictionary<Node, Point> offsets)
    {
        var found = new List<ScrollContainer>();
        var root = fragments.Root;
        Walk(root, root.Offset, false, offsets, found);
        return found;
    }

    /// <summary>
    /// Drops the offsets of elements without a scroll container and clamps the others to their scroll range. Returns true if
    /// an offset changed.
    /// </summary>
    public static bool Clamp(Dictionary<Node, Point> offsets, IReadOnlyList<ScrollContainer> containers)
    {
        if (offsets.Count == 0)
        {
            return false;
        }

        var changed = false;

        var byElement = new Dictionary<Node, ScrollContainer>();
        foreach (var container in containers)
        {
            byElement[container.Element] = container;
        }

        foreach (var node in offsets.Keys.ToList())
        {
            if (byElement.TryGetValue(node, out var container))
            {
                var offset = offsets[node];
                var clamped = container.Clamp(offset);
                changed |= clamped != offset;
                if (clamped == default)
                {
                    offsets.Remove(node);
                }
                else
                {
                    offsets[node] = clamped;
                }
            }
            else
            {
                offsets.Remove(node);
                changed = true;
            }
        }

        return changed;
    }

    private static void Walk(Fragment fragment, Point origin, bool inFixed, IReadOnlyDictionary<Node, Point> offsets,
        List<ScrollContainer> found)
    {
        IReadOnlyList<Fragment> children;
        var childOrigin = origin;
        switch (fragment)
        {
            case BoxFragment box:
                inFixed |= box.Style.Position == Position.Fixed;
                if (box.IsScrollContainer && box.Node is Element element)
                {
                    found.Add(new ScrollContainer(element, box, origin, inFixed));
                    if (offsets.TryGetValue(element, out var offset))
                    {
                        childOrigin = new Point(origin.X - offset.X, origin.Y - offset.Y);
                    }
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
            if (!child.ContainsScrollContainer)
            {
                // No scroll container below (#1620).
                continue;
            }

            Walk(child, new Point(childOrigin.X + child.Offset.X, childOrigin.Y + child.Offset.Y), inFixed, offsets, found);
        }
    }
}
