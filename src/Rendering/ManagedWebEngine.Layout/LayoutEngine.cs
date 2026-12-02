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
            environment) { BidiResolver = _services.BidiResolver };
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
        var left = originX + fragment.Offset.X;
        var top = originY + fragment.Offset.Y;
        var clippedOut = fragment is BoxFragment { ClipsOverflow: true } && !Contains(fragment, x, y, left, top);
        CollectPositioned(fragment, x, y, left, top, scroll, insideFixed, clippedOut, false, positioned);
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

    // The positioned descendants of a layer's fragment in tree order, not those inside another positioned descendant, that
    // can be hit at the point (CSS 2.2 §11.1.1): an overflow clip that the point is outside of hides relative boxes inside it;
    // absolute boxes only when it is the layer's own clip (the layer is their containing block); fixed boxes never.
    private static void CollectPositioned(Fragment fragment, float x, float y, float left, float top, Point scroll, bool insideFixed,
        bool layerClippedOut, bool clippedOut, List<(BoxFragment, float, float, bool)> output)
    {
        var children = fragment switch
        {
            BoxFragment box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (child is BoxFragment box && box.Style.Position != Position.Static)
            {
                var hittable = box.Style.Position switch
                {
                    Position.Fixed => true,
                    Position.Absolute => !layerClippedOut,
                    _ => !layerClippedOut && !clippedOut,
                };
                if (hittable)
                {
                    var moves = box.Style.Position == Position.Fixed && !insideFixed;
                    output.Add((box, left + (moves ? scroll.X : 0), top + (moves ? scroll.Y : 0),
                        insideFixed || box.Style.Position == Position.Fixed));
                }

                continue;
            }

            var childLeft = left + child.Offset.X;
            var childTop = top + child.Offset.Y;
            var childClippedOut = clippedOut || (child is BoxFragment { ClipsOverflow: true } && !Contains(child, x, y, childLeft, childTop));
            CollectPositioned(child, x, y, childLeft, childTop, scroll, insideFixed, layerClippedOut, childClippedOut, output);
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
    // and not by fixed boxes, which stay in the viewport. An absolute box escapes the clips between it and its containing
    // block (CSS 2.2 §11.1.1): clipped is whether the current content is clipped away, containingBlockClipped whether the
    // content of the nearest positioned ancestor is.
    private static Size Extend(Size extent, Fragment fragment, float originX, float originY, bool clipped = false,
        bool containingBlockClipped = false)
    {
        var position = fragment is BoxFragment box ? box.Style.Position : Position.Static;
        if (position == Position.Fixed)
        {
            return extent;
        }

        if (position == Position.Absolute)
        {
            clipped = containingBlockClipped;
        }

        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        if (!clipped)
        {
            extent = new Size(Math.Max(extent.Width, x + fragment.Size.Width), Math.Max(extent.Height, y + fragment.Size.Height));
        }

        var childClipped = clipped || fragment is BoxFragment { ClipsOverflow: true };
        var childContainingBlockClipped = position == Position.Static ? containingBlockClipped : childClipped;
        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            extent = Extend(extent, child, x, y, childClipped, childContainingBlockClipped);
        }

        return extent;
    }
}
