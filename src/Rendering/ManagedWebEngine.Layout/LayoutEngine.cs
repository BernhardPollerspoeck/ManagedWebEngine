using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Positioned;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The own <see cref="ILayoutEngine"/>: builds the box tree, lays out the initial containing block (the viewport)
/// through the dispatcher, places the absolutely positioned and fixed boxes and measures the document's scrollable size.
/// </summary>
public sealed class LayoutEngine : ILayoutEngine
{
    private readonly LayoutServices _services;

    public LayoutEngine(LayoutServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    public FragmentTree Layout(Document document, in LayoutEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(document);
        var root = new BoxTreeBuilder(_services.Images).Build(document);
        var dispatcher = new LayoutDispatcher(_services.FormattingContexts, _services.Fonts, _services.Shaper, _services.LineBreaker,
            environment);
        var viewport = environment.ViewportCssPx;
        var space = new ConstraintSpace(viewport.Width, viewport.Height, viewport.Width, viewport.Height)
        {
            IsFixedInlineSize = true,
            IsFixedBlockSize = true,
        };
        var fragment = PositionedLayout.Place(dispatcher.LayoutChild(root, space).Fragment, dispatcher, viewport);
        var extent = new Size(viewport.Width, viewport.Height);
        foreach (var child in fragment.Children)
        {
            extent = Extend(extent, child, 0, 0);
        }

        return new FragmentTree(fragment, extent);
    }

    public Node? HitTest(FragmentTree fragments, Point pointCssPx) => HitTest(fragments, pointCssPx, default);

    public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        return Hit(fragments.Root, pointCssPx.X, pointCssPx.Y, 0, 0, scrollCssPx, false);
    }

    // A fragment with its descendants, in reverse painting order: its positioned descendants first (painted last, CSS 2.2
    // Appendix E step 8; later ones over earlier ones), then its in-flow content. Fixed boxes move with the scroll position.
    private static Node? Hit(Fragment fragment, float x, float y, float originX, float originY, Point scroll, bool insideFixed)
    {
        var positioned = new List<(BoxFragment Box, float X, float Y, bool InsideFixed)>();
        CollectPositioned(fragment, x, y, originX + fragment.Offset.X, originY + fragment.Offset.Y, scroll, insideFixed, positioned);
        for (var i = positioned.Count - 1; i >= 0; i--)
        {
            var (box, boxX, boxY, boxInsideFixed) = positioned[i];
            if (Hit(box, x, y, boxX, boxY, scroll, boxInsideFixed) is { } node)
            {
                return node;
            }
        }

        return HitInFlow(fragment, x, y, originX, originY);
    }

    // The positioned descendants of a fragment in tree order, not those inside another positioned descendant.
    private static void CollectPositioned(Fragment fragment, float x, float y, float left, float top, Point scroll, bool insideFixed,
        List<(BoxFragment, float, float, bool)> output)
    {
        foreach (var child in ChildrenToSearch(fragment, x, y, left, top))
        {
            if (child is BoxFragment box && box.Style.Position != Position.Static)
            {
                var moves = box.Style.Position == Position.Fixed && !insideFixed;
                output.Add((box, left + (moves ? scroll.X : 0), top + (moves ? scroll.Y : 0),
                    insideFixed || box.Style.Position == Position.Fixed));
                continue;
            }

            CollectPositioned(child, x, y, left + child.Offset.X, top + child.Offset.Y, scroll, insideFixed, output);
        }
    }

    // In-flow content: later children paint over earlier ones, so they are tried first; the deepest hit wins.
    private static Node? HitInFlow(Fragment fragment, float x, float y, float originX, float originY)
    {
        var left = originX + fragment.Offset.X;
        var top = originY + fragment.Offset.Y;
        var children = ChildrenToSearch(fragment, x, y, left, top);
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (children[i] is BoxFragment { Style.Position: not Position.Static })
            {
                continue;
            }

            if (HitInFlow(children[i], x, y, left, top) is { } node)
            {
                return node;
            }
        }

        return Contains(fragment, x, y, left, top) ? fragment.Node : null;
    }

    // Content clipped away by an overflow-clipping box is not searched.
    private static IReadOnlyList<Fragment> ChildrenToSearch(Fragment fragment, float x, float y, float left, float top) => fragment switch
    {
        BoxFragment box when !box.ClipsOverflow || Contains(fragment, x, y, left, top) => box.Children,
        LineFragment line => line.Children,
        _ => [],
    };

    private static bool Contains(Fragment fragment, float x, float y, float left, float top) =>
        x >= left && y >= top && x < left + fragment.Size.Width && y < top + fragment.Size.Height;

    // The scrollable size: the viewport grown to the right and bottom edges of every fragment, not into clipped content
    // and not by fixed boxes, which stay in the viewport.
    private static Size Extend(Size extent, Fragment fragment, float originX, float originY)
    {
        if (fragment is BoxFragment { Style.Position: Position.Fixed })
        {
            return extent;
        }

        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        extent = new Size(Math.Max(extent.Width, x + fragment.Size.Width), Math.Max(extent.Height, y + fragment.Size.Height));
        var children = fragment switch
        {
            BoxFragment { ClipsOverflow: false } box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            extent = Extend(extent, child, x, y);
        }

        return extent;
    }
}
