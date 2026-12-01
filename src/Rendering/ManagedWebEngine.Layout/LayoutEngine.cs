using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The own <see cref="ILayoutEngine"/>: builds the box tree, lays out the initial containing block (the viewport)
/// through the dispatcher and measures the document's scrollable size.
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
        var fragment = dispatcher.LayoutChild(root, space).Fragment;
        var extent = new Size(viewport.Width, viewport.Height);
        foreach (var child in fragment.Children)
        {
            extent = Extend(extent, child, 0, 0, Matrix2D.Identity);
        }

        return new FragmentTree(fragment, extent);
    }

    public Node? HitTest(FragmentTree fragments, Point pointCssPx)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        return Hit(fragments.Root, pointCssPx.X, pointCssPx.Y, 0, 0);
    }

    // Later children paint over earlier ones, so they are tried first; the deepest hit wins. A transformed box and its
    // descendants are tested with the point mapped through the inverse of its transform.
    private static Node? Hit(Fragment fragment, float x, float y, float originX, float originY)
    {
        var left = originX + fragment.Offset.X;
        var top = originY + fragment.Offset.Y;
        if (fragment is BoxFragment transformed
            && Transforms.Of(transformed, new Rect(left, top, fragment.Size.Width, fragment.Size.Height)) is { } matrix)
        {
            if (!matrix.TryInvert(out var inverse))
            {
                return null;
            }

            var mapped = inverse.Map(new Point(x, y));
            (x, y) = (mapped.X, mapped.Y);
        }

        var inside = x >= left && y >= top && x < left + fragment.Size.Width && y < top + fragment.Size.Height;
        var children = fragment switch
        {
            BoxFragment box when inside || !box.ClipsOverflow => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        for (var i = children.Count - 1; i >= 0; i--)
        {
            if (Hit(children[i], x, y, left, top) is { } node)
            {
                return node;
            }
        }

        return inside ? fragment.Node : null;
    }

    // The scrollable size: the viewport grown to the right and bottom edges of every fragment, not into clipped content.
    // Transformed fragments count with their transformed bounds; toDocument maps untransformed to document coordinates.
    private static Size Extend(Size extent, Fragment fragment, float originX, float originY, Matrix2D toDocument)
    {
        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        var borderBox = new Rect(x, y, fragment.Size.Width, fragment.Size.Height);
        if (fragment is BoxFragment transformed && Transforms.Of(transformed, borderBox) is { } matrix)
        {
            toDocument = Matrix2D.Then(matrix, toDocument);
        }

        if (toDocument.IsIdentity)
        {
            extent = new Size(Math.Max(extent.Width, x + fragment.Size.Width), Math.Max(extent.Height, y + fragment.Size.Height));
        }
        else
        {
            foreach (var corner in (Point[])[new(x, y), new(x + borderBox.Width, y), new(x, y + borderBox.Height),
                new(x + borderBox.Width, y + borderBox.Height)])
            {
                var mapped = toDocument.Map(corner);
                extent = new Size(Math.Max(extent.Width, mapped.X), Math.Max(extent.Height, mapped.Y));
            }
        }

        var children = fragment switch
        {
            BoxFragment { ClipsOverflow: false } box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            extent = Extend(extent, child, x, y, toDocument);
        }

        return extent;
    }
}
