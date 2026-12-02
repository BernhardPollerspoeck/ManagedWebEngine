using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Paint;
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
        // The painting order walked back to front: positioned boxes and stacking contexts above in-flow content, fixed boxes
        // moved by the scroll position (where they are painted).
        return StackingContexts.HitTest(fragments, pointCssPx, scrollCssPx);
    }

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
