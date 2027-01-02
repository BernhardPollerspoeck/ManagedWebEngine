using System.Diagnostics;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Layout.Positioned;
using ManagedWebEngine.Paint;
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

    /// <summary>
    /// Where set, every layout appends the boxes whose formatting context ran (the boxes not taken from the layout cache,
    /// #1479), for the tests that count them.
    /// </summary>
    internal List<Box>? LaidOut { get; set; }

    public TimeSpan LastBoxTreeTime { get; private set; }

    public FragmentTree Layout(Document document, in LayoutEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(document);
        var builder = new BoxTreeBuilder(_services.Images, _services.Fonts, _services.Shaper, _services.Frames, _services.Media);
        var boxTreeStart = Stopwatch.GetTimestamp();
        var root = builder.Build(document);
        LastBoxTreeTime = Stopwatch.GetElapsedTime(boxTreeStart);
        var dispatcher = new LayoutDispatcher(_services.FormattingContexts, _services.Fonts, _services.Shaper, _services.LineBreaker,
            environment) { BidiResolver = _services.BidiResolver, LaidOut = LaidOut };
        var viewport = environment.ViewportCssPx;
        var space = new ConstraintSpace(viewport.Width, viewport.Height, viewport.Width, viewport.Height)
        {
            IsFixedInlineSize = true,
            IsFixedBlockSize = true,
        };
        BoxFragment fragment;
        try
        {
            fragment = PositionedLayout.Place(dispatcher.LayoutChild(root, space).Fragment, dispatcher, viewport);
        }
        finally
        {
            // The old boxes are needed only while their successors are laid out.
            foreach (var box in builder.LinkedBoxes)
            {
                box.Predecessor = null;
            }
        }

        var extent = new Size(viewport.Width, viewport.Height);
        foreach (var child in fragment.Children)
        {
            extent = Extend(extent, child, 0, 0, Matrix3D.Identity);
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

    public Node? HitTest(FragmentTree fragments, Point pointCssPx, Point scrollCssPx, IReadOnlyDictionary<Node, Point>? scrollOffsets)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        return StackingContexts.HitTest(fragments, pointCssPx, scrollCssPx, scrollOffsets);
    }

    public TextPosition? HitTestText(FragmentTree fragments, Point pointCssPx)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        return SelectionGeometry.HitTest(fragments, pointCssPx);
    }

    public IReadOnlyList<Rect> GetSelectionRects(FragmentTree fragments, TextRange range)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        ArgumentNullException.ThrowIfNull(range);
        return SelectionGeometry.Rects(fragments, range);
    }

    public IReadOnlyList<float> Paginate(FragmentTree fragments, Func<int, float> pageHeight)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        ArgumentNullException.ThrowIfNull(pageHeight);

        // The fragmentation of multi-column layout, with page breaks: the whole document is one flow.
        var end = fragments.DocumentSize.Height;
        var breaks = new List<Fragmentation.Break>();
        Fragmentation.CollectBreaks([fragments.Root], 0, false, breaks, pages: true);
        breaks.RemoveAll(b => b.Y <= 0.01f || b.Y >= end - 0.01f);
        breaks.Sort((a, b) => a.Y.CompareTo(b.Y));
        // A monolithic box taller than its page is cut where the page ends; each page keeps its own height.
        return Fragmentation.Fill(breaks, 0, end, pageHeight, out _, cutAtLimit: true);
    }

    // The scrollable size: the viewport grown to the right and bottom edges of every fragment, not into clipped content
    // and not by fixed boxes, which stay in the viewport. An absolute box escapes the clips between it and its containing
    // block (CSS 2.2 §11.1.1): clipped is whether the current content is clipped away, containingBlockClipped whether the
    // content of the nearest positioned (or transformed) ancestor is. Transformed fragments count with their transformed
    // bounds; toDocument maps untransformed to document coordinates. Inside a transformed box a fixed box behaves like an
    // absolute one (the transformed box is its containing block, CSS Transforms 1, §6).
    // insideTransform is whether a transformed ancestor fragment holds the fragment. A subtree without out-of-flow and
    // transformed boxes counts with its cached extent (#1620, LocalExtent), so after a small change only the new fragments
    // and the paths to the out-of-flow and transformed boxes are walked.
    private static Size Extend(Size extent, Fragment fragment, float originX, float originY, Matrix3D toDocument, bool clipped = false,
        bool containingBlockClipped = false, bool insideTransform = false)
    {
        if (!fragment.ContainsOutOfFlow)
        {
            if (clipped)
            {
                // Nothing below escapes the clip.
                return extent;
            }

            if (toDocument.IsIdentity && !fragment.ContainsTransform)
            {
                var local = LocalExtent(fragment);
                return new Size(Math.Max(extent.Width, originX + fragment.Offset.X + local.X),
                    Math.Max(extent.Height, originY + fragment.Offset.Y + local.Y));
            }
        }

        var position = fragment is BoxFragment box ? box.Style.Position : Position.Static;
        if (position == Position.Fixed && !insideTransform)
        {
            return extent;
        }

        if (position is Position.Absolute or Position.Fixed)
        {
            clipped = containingBlockClipped;
        }

        var x = originX + fragment.Offset.X;
        var y = originY + fragment.Offset.Y;
        var borderBox = new Rect(x, y, fragment.Size.Width, fragment.Size.Height);
        var transformed = false;
        if (fragment is BoxFragment transformedBox && Transforms.Of(transformedBox, borderBox) is { } matrix)
        {
            // Flattened as painted: the 3D transform projects into the plane around it.
            toDocument = Matrix3D.Then(matrix.Flatten(), toDocument);
            transformed = true;
        }

        if (!clipped)
        {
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
                    if (!float.IsFinite(mapped.X) || !float.IsFinite(mapped.Y))
                    {
                        continue;
                    }

                    extent = new Size(Math.Max(extent.Width, mapped.X), Math.Max(extent.Height, mapped.Y));
                }
            }
        }

        var childClipped = clipped || fragment is BoxFragment { ClipsOverflow: true };
        var childContainingBlockClipped = position == Position.Static && !transformed ? containingBlockClipped : childClipped;
        var children = fragment switch
        {
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        var childInsideTransform = insideTransform || fragment is BoxFragment { Style.HasTransform: true } and not { Box: InlineBox };
        foreach (var child in children)
        {
            extent = Extend(extent, child, x, y, toDocument, childClipped, childContainingBlockClipped, childInsideTransform);
        }

        return extent;
    }

    // The right and bottom edges of a fragment without out-of-flow and transformed boxes below it, and of its descendants
    // outside clips, relative to its parent's border box less its offset; cached on the fragment, which is immutable.
    private static Point LocalExtent(Fragment fragment)
    {
        if (fragment.HasExtent)
        {
            return fragment.Extent;
        }

        var right = fragment.Size.Width;
        var bottom = fragment.Size.Height;
        var children = fragment switch
        {
            BoxFragment { ClipsOverflow: true } => [],
            BoxFragment parent => parent.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            var local = LocalExtent(child);
            right = Math.Max(right, child.Offset.X + local.X);
            bottom = Math.Max(bottom, child.Offset.Y + local.Y);
        }

        fragment.Extent = new Point(right, bottom);
        fragment.HasExtent = true;
        return fragment.Extent;
    }
}
