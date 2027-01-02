using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Multicol;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The <see cref="ILayoutContext"/> the formatting contexts get: picks the context of <see cref="FormattingContextSet"/>
/// by the child's kind and lays out atoms (replaced elements, list markers) itself (design section 4.5.2, "Atoms").
/// The extension point for further formatting contexts is <see cref="FormattingContextSet"/>: a flex or table context
/// is one entry there, picked by <see cref="Box.ContentFormattingContext"/>.
/// </summary>
public sealed class LayoutDispatcher : ILayoutContext
{
    private readonly FormattingContextSet _contexts;
    private readonly Dictionary<Box, float> _gutters = [];
    private readonly HashSet<Box> _logicalRoots = [];
    private MulticolFormattingContext? _multicol;

    public LayoutDispatcher(FormattingContextSet contexts, IFontSystem fonts, ITextShaper shaper, ILineBreaker lineBreaker,
        LayoutEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentNullException.ThrowIfNull(shaper);
        ArgumentNullException.ThrowIfNull(lineBreaker);
        _contexts = contexts;
        Fonts = fonts;
        Shaper = shaper;
        LineBreaker = lineBreaker;
        Environment = environment;
    }

    public IFontSystem Fonts { get; }

    public ITextShaper Shaper { get; }

    public ILineBreaker LineBreaker { get; }

    public IBidiResolver? BidiResolver { get; init; }

    public LayoutEnvironment Environment { get; }

    /// <summary>
    /// The boxes whose formatting context ran in this layout, in order; null (the default) records nothing. Set by tests of
    /// the layout cache (#1479), which count what a layout after a change lays out again.
    /// </summary>
    internal List<Box>? LaidOut { get; init; }

    public LayoutResult LayoutChild(Box child, in ConstraintSpace space)
    {
        ArgumentNullException.ThrowIfNull(child);
        var result = LayoutCore(child, space);
        _calls?.Add(new ChildCall(child, ChildCallKind.Layout, space, result, default));
        return result;
    }

    // The calls the formatting context of the box being laid out makes on its children (#1479), kept with its result in its
    // layout cache; null while nothing is recorded (no cache, or inside intrinsic sizing, whose results are compared as a
    // whole).
    private List<ChildCall>? _calls;

    // The results this layout took from a predecessor: their fragments are the old ones but for layout roots inside them.
    private readonly HashSet<LayoutResult> _taken = new(ReferenceEqualityComparer.Instance);

    private LayoutResult LayoutCore(Box child, in ConstraintSpace space)
    {
        if (VerticalFlow.IsOrthogonalRoot(child) && !_logicalRoots.Contains(child))
        {
            return LayoutOrthogonal(child, space);
        }

        switch (child)
        {
            case ReplacedBox replaced:
                return LayoutReplaced(replaced, space);
            case ListMarkerBox marker:
                return LayoutMarker(marker);
        }

        if (SizeContained(child, space) is { } contained)
        {
            return LayoutCore(child, contained);
        }

        var cache = CacheOf(child);
        if (cache?.Find(space) is { } cached)
        {
            return cached.Result;
        }

        var outer = _calls;
        // The calls are kept only for a box that may take its predecessor's result one day (TryTakePredecessor): they hold
        // a box's children's results alive, and a paragraph's text never has a predecessor.
        _calls = cache is not null && MayTakePredecessor(child) ? [] : null;
        try
        {
            if (_calls is not null && TryTakePredecessor(child, space) is { } taken)
            {
                _taken.Add(taken);
                cache!.Add(space, taken, _calls);
                return taken;
            }

            _calls?.Clear();
            LaidOut?.Add(child);
            // line-clamp and -webkit-line-clamp (#1291): the box ends after its Nth line.
            var result = LineClamp.Apply(child, IsScrollContainer(child) ? LayoutScrollContainer(child, space) : ContextOf(child).Layout(child, space, this),
                space, this);
            cache?.Add(space, result, _calls ?? (IReadOnlyList<ChildCall>)[]);
            return result;
        }
        finally
        {
            _calls = outer;
        }
    }

    // Layout roots (#1479). A box built again only because something below it changed (it has a predecessor: the old box of
    // its element, same style, same kind) is not laid out again where its children come out of their layout as before: its
    // predecessor's result under the same constraints is taken, with the fragments of the changed children swapped in. The
    // formatting context is a pure function of the box and its children's answers, so replaying the calls it made on its
    // children is enough: a kept child answers as before, and a changed child is laid out again (or its intrinsic sizes
    // computed) with the same constraints and must give the same size, baselines, collapsed margins and floats. A changed
    // child is either a layout root or took its own predecessor's result (around a layout root further down). A layout root
    // clips its overflow (overflow other than visible), so that nothing of its content reaches its ancestors but its border
    // box (scrollable overflow, document size), and holds no absolutely positioned or fixed box, which escapes the clip: a
    // box with a fixed size and overflow hidden or auto, or any clipping box whose size the change keeps. Only block, flex
    // and grid containers whose children are all boxes of elements take their predecessor's result; a multi-column or
    // line-clamped box reads its children's content and is laid out again.
    private static bool MayTakePredecessor(Box box) =>
        box is BlockContainerBox { ChildrenAreInline: false } or FlexContainerBox or GridContainerBox
        && box.Style.EffectiveLineClamp is null && !box.Style.IsMulticolContainer;

    private LayoutResult? TryTakePredecessor(Box box, in ConstraintSpace space)
    {
        if (box.Predecessor is not { } predecessor || !MayTakePredecessor(box)
            || box is BlockContainerBox block && predecessor is BlockContainerBox old
                && (block.ChildrenAreInline != old.ChildrenAreInline || block.EstablishesBfc != old.EstablishesBfc)
            || box.Children.Count != predecessor.Children.Count
            || !box.Background.SequenceEqual(predecessor.Background) || !box.Mask.SequenceEqual(predecessor.Mask)
            || predecessor.LayoutCache is not LayoutCache cache || !cache.Matches(box.Style, Environment, FontGeneration)
            || cache.Find(space) is not { } entry)
        {
            return null;
        }

        var changed = new Dictionary<Box, Box>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < box.Children.Count; i++)
        {
            var child = box.Children[i];
            if (ReferenceEquals(child, predecessor.Children[i]))
            {
                continue;
            }

            if (!ReferenceEquals(child.Predecessor, predecessor.Children[i]))
            {
                return null;
            }

            changed[predecessor.Children[i]] = child;
        }

        var replaced = new List<(BoxFragment Old, BoxFragment New)>();
        var verified = new HashSet<Box>(ReferenceEqualityComparer.Instance);
        foreach (var call in entry.Calls)
        {
            if (!changed.TryGetValue(call.Child, out var child))
            {
                // A kept child: the same box with the same subtree, so the same answer. A call on a box that is not a child
                // of the box (a formatting context that reaches deeper) cannot be replayed.
                if (!ReferenceEquals(call.Child.Parent, box))
                {
                    return null;
                }

                _calls!.Add(call);
                continue;
            }

            switch (call.Kind)
            {
                case ChildCallKind.Layout:
                    var result = LayoutChild(child, call.Space);
                    if (!SameOutside(call.Result!, result)
                        || !(_taken.Contains(result) || (LayoutHelpers.ClipsOverflow(child.Style) && !HoldsOutOfFlow(call.Result!.Fragment)
                            && !HoldsOutOfFlow(result.Fragment))))
                    {
                        return null;
                    }

                    replaced.Add((call.Result!.Fragment, result.Fragment));
                    verified.Add(child);
                    break;
                case ChildCallKind.IntrinsicSizes when GetIntrinsicSizes(child) != call.Sizes:
                case ChildCallKind.ContentIntrinsicSizes when GetContentIntrinsicSizes(child) != call.Sizes:
                    return null;
            }
        }

        // Every changed child must have answered a layout call as before. One the context never laid out (an inline box, laid
        // out inside its parent's context; an empty one has no fragment either) cannot be compared: the box is laid out again.
        if (verified.Count != changed.Count)
        {
            return null;
        }

        return Swap(entry.Result.Fragment, predecessor, box, changed, replaced) is { } fragment ? entry.Result with { Fragment = fragment } : null;
    }

    // What the parent sees of a changed child's layout: the same as before.
    private static bool SameOutside(LayoutResult old, LayoutResult result) =>
        old.Fragment.Size == result.Fragment.Size && old.FirstBaseline == result.FirstBaseline && old.LastBaseline == result.LastBaseline
        && old.CollapsedMarginBefore == result.CollapsedMarginBefore && old.CollapsedMarginAfter == result.CollapsedMarginAfter
        && LayoutCache.SameExclusions(old.Exclusions, result.Exclusions);

    private static bool HoldsOutOfFlow(Fragment fragment)
    {
        var children = fragment switch
        {
            BoxFragment box => box.Children,
            LineFragment line => line.Children,
            _ => [],
        };
        foreach (var child in children)
        {
            if (child is BoxFragment { Style.Position: Css.Position.Absolute or Css.Position.Fixed } || HoldsOutOfFlow(child))
            {
                return true;
            }
        }

        return false;
    }

    // The predecessor's fragment for the box: its own fragments (a box may have several) with the box instead of the
    // predecessor, and each fragment of a changed child replaced by the child's new fragment at the same place. Null where a
    // changed child's fragment is not one its layout gave (the context changed it).
    private static BoxFragment? Swap(BoxFragment fragment, Box predecessor, Box box, Dictionary<Box, Box> changed,
        List<(BoxFragment Old, BoxFragment New)> replaced)
    {
        if (SwapChildren(fragment.Children, predecessor, box, changed, replaced, out var children) is false)
        {
            return null;
        }

        return new BoxFragment(fragment.Offset, fragment.Size, ReferenceEquals(fragment.Box, predecessor) ? box : fragment.Box, fragment.Style,
            fragment.Border, fragment.Padding, children, fragment.ClipsOverflow, fragment.Background)
        {
            IsScrollContainer = fragment.IsScrollContainer,
            ScrollableOverflow = fragment.ScrollableOverflow,
            ColumnRules = fragment.ColumnRules,
            VerticalScrollbarWidth = fragment.VerticalScrollbarWidth,
            HorizontalScrollbarHeight = fragment.HorizontalScrollbarHeight,
        };
    }

    private static bool SwapChildren(IReadOnlyList<Fragment> children, Box predecessor, Box box, Dictionary<Box, Box> changed,
        List<(BoxFragment Old, BoxFragment New)> replaced, out IReadOnlyList<Fragment> swapped)
    {
        Fragment[]? result = null;
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            Fragment? replacement = null;
            switch (child)
            {
                case BoxFragment old when changed.ContainsKey(old.Box):
                    var match = replaced.FindLast(r => ReferenceEquals(r.Old.Box, old.Box) && ReferenceEquals(r.Old.Children, old.Children)
                        && r.Old.Size == old.Size && ReferenceEquals(r.Old.Style, old.Style) && r.Old.ScrollableOverflow == old.ScrollableOverflow);
                    if (match.New is null)
                    {
                        swapped = children;
                        return false;
                    }

                    replacement = LayoutHelpers.MoveTo(match.New, old.Offset);
                    break;
                case BoxFragment own when ReferenceEquals(own.Box, predecessor):
                    replacement = Swap(own, predecessor, box, changed, replaced);
                    if (replacement is null)
                    {
                        swapped = children;
                        return false;
                    }

                    break;
                case LineFragment line:
                    if (!SwapChildren(line.Children, predecessor, box, changed, replaced, out var lineChildren))
                    {
                        swapped = children;
                        return false;
                    }

                    if (!ReferenceEquals(lineChildren, line.Children))
                    {
                        replacement = new LineFragment(line.Offset, line.Size, lineChildren, line.Baseline) { EndsWithForcedBreak = line.EndsWithForcedBreak };
                    }

                    break;
            }

            if (replacement is not null)
            {
                result ??= [.. children];
                result[i] = replacement;
            }
        }

        swapped = result ?? children;
        return true;
    }

    // The layout cache of a box (#1479). Layout is a pure function of the box's subtree, its style and the constraints
    // (IFormattingContext.Layout), and the box tree builder keeps a box only while its subtree has not changed (#1478); so a
    // kept box laid out again under the same constraints gets its last result, fragments included (they are immutable). The
    // cache also holds for the viewport and device pixel ratio, the page's web fonts (their generation) and the box's style
    // object. While a vertical writing mode lays its subtree out in swapped, flow-relative styles nothing is cached or reused.
    // Pages lay out with their own IPageFontSystem, whose generation changes with their web fonts. A plain IFontSystem (tests,
    // the benchmarks) has no web fonts: its faces do not change, so its results stay valid (generation 0).
    internal int FontGeneration => (Fonts as IPageFontSystem)?.Generation ?? 0;

    private LayoutCache? CacheOf(Box box)
    {
        if (_logicalRoots.Count > 0)
        {
            return null;
        }

        var fonts = FontGeneration;
        if (box.LayoutCache is LayoutCache cache && cache.Matches(box.Style, Environment, fonts))
        {
            return cache;
        }

        cache = new LayoutCache(box.Style, Environment, fonts);
        box.LayoutCache = cache;
        return cache;
    }

    // container-type: size applies size containment (CSS Containment 2, 3.2): a box with an auto height is sized as if it
    // were empty, whatever its formatting context (block, flex, grid, table): its height is fixed to its borders and padding,
    // within min-height and max-height. Null when the box is not size-contained or its parent already fixes its height.
    private static ConstraintSpace? SizeContained(Box box, in ConstraintSpace space)
    {
        if (box.Style is not { ContainerType: ContainerType.Size, Height.Kind: LengthKind.Auto } style || space.IsFixedBlockSize)
        {
            return null;
        }

        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var height = BoxModel.ResolveBlockSize(style, edges, 0, space.PercentageResolutionBlockSize);
        return space with { AvailableBlockSize = height, IsFixedBlockSize = true, IsContentBlockSize = false };
    }

    // A vertical block container in a horizontal parent (CSS Writing Modes 4, §7.3): laid out in its logical coordinates,
    // then mapped onto the page. Its inline size (the height) is fit-content in the containing block's height where that is
    // definite, else in the viewport's; its block size (the width) follows its lines unless the parent fixes it.
    private LayoutResult LayoutOrthogonal(Box root, in ConstraintSpace space)
    {
        var physical = root.Style;
        var available = space.PercentageResolutionBlockSize ?? Environment.ViewportCssPx.Height;
        var edges = BoxModel.ResolveEdges(physical, space.PercentageResolutionInlineSize);
        var inlineSpace = Math.Max(0, available - edges.Margin.Top - edges.Margin.Bottom);
        var logicalSpace = new ConstraintSpace(inlineSpace, space.IsFixedInlineSize ? space.AvailableInlineSize : null, available,
            space.PercentageResolutionInlineSize)
        {
            IsFixedBlockSize = space.IsFixedInlineSize,
        };

        var swapped = VerticalFlow.SwapToLogical(root);
        _logicalRoots.Add(root);
        var outer = _calls;
        _calls = null;
        LayoutResult result;
        try
        {
            result = LayoutCore(root, logicalSpace);
        }
        finally
        {
            _calls = outer;
            _logicalRoots.Remove(root);
            VerticalFlow.Restore(swapped);
        }

        // A vertical root establishes a block formatting context: no margins of its content escape it.
        return new LayoutResult(VerticalFlow.ToPhysical(result.Fragment, physical.WritingMode));
    }

    /// <summary>The vertical scrollbar gutter of <paramref name="box"/> while the dispatcher lays it out (0 for none).</summary>
    internal float GutterOf(Box box) => _gutters.TryGetValue(box, out var gutter) ? gutter : 0;

    /// <summary>
    /// A scroll container: overflow hidden, scroll or auto, except on the root element and on a body whose overflow the
    /// viewport takes over (CSS Overflow 3 §3.3); the viewport scrolls those.
    /// </summary>
    internal static bool IsScrollContainer(Box box)
    {
        if (!LayoutHelpers.IsScrollContainer(box.Style) || box.Node is not Element element)
        {
            return false;
        }

        var root = element.OwnerDocument?.DocumentElement;
        if (root == element)
        {
            return false;
        }

        return !(element.IsHtml && element.LocalName == HtmlNames.Body && element.ParentElement == root
            && box.Parent is { } parent && !LayoutHelpers.ClipsOverflow(parent.Style));
    }

    // A scroll container: the vertical scrollbar takes its gutter from the content width, always for overflow-y: scroll and
    // for auto in a second layout pass when the content overflows the box's height. The horizontal scrollbar takes its height
    // below the content: a box whose height follows its content grows by it; a box with a given height keeps it, and its
    // content is laid out again in the height above the bar (a percentage height or a grid row of 100% then fits the
    // scrollport, as the bar's height comes out of the content box).
    private LayoutResult LayoutScrollContainer(Box box, in ConstraintSpace space)
    {
        var style = box.Style;
        var context = ContextOf(box);
        var reservesGutter = box.ContentFormattingContext is FormattingContextKind.Block or FormattingContextKind.Inline
            or FormattingContextKind.Flex or FormattingContextKind.Grid;
        var vertical = style.OverflowY == Overflow.Scroll ? Scrollbars.Thickness : 0;
        var horizontal = style.OverflowX == Overflow.Scroll ? Scrollbars.Thickness : 0;
        var (result, fragment) = LayoutWithScrollbars(context, box, space, reservesGutter, vertical, horizontal);
        if (style.OverflowX == Overflow.Auto && fragment.MaxScrollOffset.X > 0)
        {
            horizontal = Scrollbars.Thickness;
            (result, fragment) = LayoutWithScrollbars(context, box, space, reservesGutter, vertical, horizontal);
        }

        if (style.OverflowY == Overflow.Auto && fragment.MaxScrollOffset.Y > 0)
        {
            vertical = Scrollbars.Thickness;
            (result, fragment) = LayoutWithScrollbars(context, box, space, reservesGutter, vertical, horizontal);
            if (style.OverflowX == Overflow.Auto && horizontal == 0 && fragment.MaxScrollOffset.X > 0)
            {
                horizontal = Scrollbars.Thickness;
                (result, fragment) = LayoutWithScrollbars(context, box, space, reservesGutter, vertical, horizontal);
            }
        }

        return result with { Fragment = fragment };
    }

    // One layout of a scroll container with the given scrollbars. Where the horizontal scrollbar does not grow the box, the
    // content is laid out again with the box's height less the bar as a fixed height, and the fragment gets its height back.
    private (LayoutResult Result, BoxFragment Fragment) LayoutWithScrollbars(IFormattingContext context, Box box,
        in ConstraintSpace space, bool reservesGutter, float vertical, float horizontal)
    {
        var gutter = reservesGutter ? vertical : 0;
        var result = LayoutWithGutter(context, box, space, gutter);
        var fragment = Finish(result.Fragment, space, gutter, vertical, horizontal);
        var height = fragment.Size.Height;
        if (fragment.HorizontalScrollbarHeight is > 0 and var bar && !space.IsContentBlockSize
            && Math.Abs(height - result.Fragment.Size.Height) < 0.01f && height - bar > fragment.Border.Top + fragment.Border.Bottom)
        {
            var reduced = space with { AvailableBlockSize = height - bar, IsFixedBlockSize = true };
            result = LayoutWithGutter(context, box, reduced, gutter);
            fragment = Finish(result.Fragment, reduced, gutter, vertical, horizontal, height);
        }

        return (result, fragment);
    }

    private LayoutResult LayoutWithGutter(IFormattingContext context, Box box, in ConstraintSpace space, float gutter)
    {
        if (gutter <= 0)
        {
            return context.Layout(box, space, this);
        }

        _gutters[box] = gutter;
        try
        {
            return context.Layout(box, space, this);
        }
        finally
        {
            _gutters.Remove(box);
        }
    }

    // The fragment of a scroll container: the gutter taken back out of the padding, the scrollbars, the height of the
    // horizontal scrollbar added below the content where the box's height follows its content, and the scrollable overflow.
    private static BoxFragment Finish(BoxFragment laidOut, in ConstraintSpace space, float reservedGutter, float vertical, float horizontal,
        float? borderHeight = null)
    {
        var style = laidOut.Style;
        var bar = style.OverflowX == Overflow.Hidden ? 0 : horizontal;
        var height = laidOut.Size.Height;
        if (bar > 0 && space.IsContentBlockSize)
        {
            height += bar;
        }
        else if (bar > 0 && !space.IsFixedBlockSize)
        {
            // Only where the content sets the height: a given height or a min-height that wins keeps the box's size.
            var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
            var extras = laidOut.Border.Top + laidOut.Border.Bottom + laidOut.Padding.Top + laidOut.Padding.Bottom;
            var withoutContent = BoxModel.ResolveBlockSize(style, edges, 0, space.PercentageResolutionBlockSize);
            if (height > withoutContent + 0.01f)
            {
                height = BoxModel.ResolveBlockSize(style, edges, Math.Max(0, height - extras) + bar, space.PercentageResolutionBlockSize);
            }
        }

        if (borderHeight is { } given)
        {
            height = given;
        }

        var padding = laidOut.Padding with { Right = laidOut.Padding.Right - reservedGutter };
        var fragment = new BoxFragment(laidOut.Offset, new Size(laidOut.Size.Width, Math.Max(laidOut.Size.Height, height)),
            laidOut.Box, style, laidOut.Border, padding, laidOut.Children, laidOut.ClipsOverflow, laidOut.Background)
        {
            IsScrollContainer = true,
            ColumnRules = laidOut.ColumnRules,
            VerticalScrollbarWidth = style.OverflowY == Overflow.Hidden ? 0 : vertical,
            HorizontalScrollbarHeight = bar,
            ScrollableOverflow = laidOut.ScrollableOverflow,
        };
        return LayoutHelpers.WithScrollableOverflow(fragment);
    }

    public IntrinsicSizes GetIntrinsicSizes(Box child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var outer = _calls;
        _calls = null;
        IntrinsicSizes sizes;
        try
        {
            sizes = child is ReplacedBox or ListMarkerBox || CacheOf(child) is not { } cache
                ? ComputeIntrinsicSizes(child)
                : cache.IntrinsicSizes ??= ComputeIntrinsicSizes(child);
        }
        finally
        {
            _calls = outer;
        }

        _calls?.Add(new ChildCall(child, ChildCallKind.IntrinsicSizes, default, null, sizes));
        return sizes;
    }

    private IntrinsicSizes ComputeIntrinsicSizes(Box child)
    {
        if (VerticalFlow.IsOrthogonalRoot(child) && !_logicalRoots.Contains(child))
        {
            // The width of a vertical box in a horizontal parent is its block size: the extent of its lines.
            var width = Environment.ViewportCssPx.Width;
            var laidOut = LayoutOrthogonal(child, new ConstraintSpace(width, null, width, null)).Fragment.Size.Width;
            return new IntrinsicSizes(laidOut, laidOut);
        }

        switch (child)
        {
            case ReplacedBox replaced:
                return ReplacedIntrinsicSizes(replaced);
            case ListMarkerBox marker:
                var markerWidth = LayoutMarker(marker).Fragment.Size.Width;
                return new IntrinsicSizes(markerWidth, markerWidth);
            case { Style: { ContainerType: not ContainerType.Normal, Width.Kind: LengthKind.Auto } }:
                return ContainedIntrinsicSizes(child);
            default:
                var sizes = ContextOf(child).ComputeIntrinsicSizes(child, this);
                // overflow-y: scroll always has its vertical scrollbar, which adds to the box's width.
                return child.Style.OverflowY == Overflow.Scroll && IsScrollContainer(child)
                    ? new IntrinsicSizes(sizes.MinContent + Scrollbars.Thickness, sizes.MaxContent + Scrollbars.Thickness)
                    : sizes;
        }
    }

    public IntrinsicSizes GetContentIntrinsicSizes(Box child)
    {
        ArgumentNullException.ThrowIfNull(child);
        var outer = _calls;
        _calls = null;
        IntrinsicSizes sizes;
        try
        {
            sizes = child is ReplacedBox or ListMarkerBox || CacheOf(child) is not { } cache
                ? ComputeContentIntrinsicSizes(child)
                : cache.ContentIntrinsicSizes ??= ComputeContentIntrinsicSizes(child);
        }
        finally
        {
            _calls = outer;
        }

        _calls?.Add(new ChildCall(child, ChildCallKind.ContentIntrinsicSizes, default, null, sizes));
        return sizes;
    }

    private IntrinsicSizes ComputeContentIntrinsicSizes(Box child)
    {
        switch (child)
        {
            case ReplacedBox replaced:
                // The natural size (through the ratio from a definite height), without width, min-width and max-width.
                var sizing = replaced.Style with { Width = default, MinWidth = default, MaxWidth = new MaxSize(0, LengthKind.None) };
                var probe = new ReplacedBox(replaced.Node, sizing, replaced.Image, replaced.NaturalSize, null, replaced.NaturalRatio);
                var width = LayoutReplaced(probe, new ConstraintSpace(0, null, 0, null)).Fragment.Size.Width;
                return new IntrinsicSizes(width, width);
            case ListMarkerBox:
                return GetIntrinsicSizes(child);
            case { Style.ContainerType: not ContainerType.Normal }:
                return new IntrinsicSizes(0, 0);
            default:
                return ContextOf(child).ComputeContentIntrinsicSizes(child, this);
        }
    }

    // A query container (container-type size or inline-size) has inline-size containment (CSS Containment 2, 3.3): its
    // content contributes nothing to its min- and max-content widths, only its padding and border do.
    private static IntrinsicSizes ContainedIntrinsicSizes(Box box)
    {
        var edges = BoxModel.ResolveEdges(box.Style, 0);
        var width = edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;
        return new IntrinsicSizes(width, width);
    }

    // CSS Sizing 3 §5.2.2: a percentage width or max-width of a replaced element behaves as auto/none for the
    // max-content contribution, and makes the min-content contribution zero (the content box is compressible).
    private static IntrinsicSizes ReplacedIntrinsicSizes(ReplacedBox box)
    {
        var style = box.Style;
        var percentageWidth = style.Width.Kind == LengthKind.Percentage;
        var percentageMaxWidth = style.MaxWidth.Kind == LengthKind.Percentage;
        var sizing = style with
        {
            Width = percentageWidth ? default : style.Width,
            MaxWidth = percentageMaxWidth ? new MaxSize(0, LengthKind.None) : style.MaxWidth,
            MinWidth = style.MinWidth.Kind == LengthKind.Percentage ? default : style.MinWidth,
        };
        var probe = new ReplacedBox(box.Node, sizing, box.Image, box.NaturalSize, null, box.NaturalRatio);
        var max = LayoutReplaced(probe, new ConstraintSpace(0, null, 0, null)).Fragment.Size.Width;
        var min = percentageWidth || percentageMaxWidth ? LayoutHelpers.FixedInlineExtras(style) : max;
        return new IntrinsicSizes(min, max);
    }

    private IFormattingContext ContextOf(Box child) => child.ContentFormattingContext switch
    {
        // A block container with column-count or column-width is a multi-column container (CSS Multicol 1, 2); the multicol
        // context lays its contents out with the block or inline context and splits them into columns.
        FormattingContextKind.Block or FormattingContextKind.Inline when child is BlockContainerBox { Style.IsMulticolContainer: true }
            => _multicol ??= new MulticolFormattingContext(_contexts),
        FormattingContextKind.Block => _contexts.Block,
        FormattingContextKind.Inline => _contexts.Inline,
        FormattingContextKind.Flex => _contexts.Flex,
        FormattingContextKind.Table => _contexts.Table,
        FormattingContextKind.Grid => _contexts.Grid,
        _ => throw new InvalidOperationException($"A {child.GetType().Name} is laid out by its parent's formatting context."),
    };

    // Replaced element sizing, CSS 2.2 §10.3.2, §10.4, §10.6.2, §10.7: natural size and ratio combined with width, height,
    // aspect-ratio, min/max and box-sizing; 300×150 without a natural size. The width and height attributes reach this as
    // presentational hints in the cascade (HTML rendering 15.4.3), so an author's width, height or auto wins over them.
    private static LayoutResult LayoutReplaced(ReplacedBox box, in ConstraintSpace space)
    {
        if (space.IsContentBlockSize && !space.IsFixedBlockSize)
        {
            // The content height: as if height, min-height and max-height were auto.
            var sizing = box.Style with { Height = default, MinHeight = default, MaxHeight = new MaxSize(0, LengthKind.None) };
            box = new ReplacedBox(box.Node, sizing, box.Image, box.NaturalSize, box.Background, box.NaturalRatio) { Frame = box.Frame, Media = box.Media };
        }

        var style = box.Style;
        var edges = BoxModel.ResolveEdges(style, space.PercentageResolutionInlineSize);
        var extrasW = edges.Border.Left + edges.Border.Right + edges.Padding.Left + edges.Padding.Right;
        var extrasH = edges.Border.Top + edges.Border.Bottom + edges.Padding.Top + edges.Padding.Bottom;
        var natural = box.NaturalSize;
        float? naturalRatio = natural is { Width: > 0, Height: > 0 } n ? n.Width / n.Height : box.NaturalRatio;

        // aspect-ratio: a ratio replaces the natural one, "auto <ratio>" only stands in when there is none.
        var preferred = style.AspectRatio;
        float? ratio = preferred.Ratio > 0 && !(preferred.PreferNatural && naturalRatio is not null) ? preferred.Ratio : naturalRatio;

        var cssWidth = BoxModel.ResolveInlineSize(style, edges, space.PercentageResolutionInlineSize);
        var cssHeightDefinite = style.Height.Kind == LengthKind.Length
            || (style.Height.Kind == LengthKind.Percentage && space.PercentageResolutionBlockSize is not null);
        var hasWidth = space.IsFixedInlineSize || cssWidth is not null;
        var hasHeight = (space.IsFixedBlockSize && space.AvailableBlockSize is not null) || cssHeightDefinite;

        float borderWidth;
        float contentHeight;
        if (hasWidth)
        {
            borderWidth = space.IsFixedInlineSize ? space.AvailableInlineSize : cssWidth!.Value;
            contentHeight = ratio is { } r ? (borderWidth - extrasW) / r : natural?.Height ?? 150;
        }
        else
        {
            contentHeight = natural?.Height ?? 150;
            var contentWidth = hasHeight && ratio is { } r && !cssHeightDefinite ? contentHeight * r
                : natural?.Width ?? StretchWidth(box, edges, extrasW, space);
            if (cssHeightDefinite && ratio is { } r2)
            {
                contentWidth = (BoxModel.ResolveBlockSize(style, edges, 0, space.PercentageResolutionBlockSize) - extrasH) * r2;
            }

            borderWidth = BoxModel.ClampInlineSize(style, edges, contentWidth + extrasW, space.PercentageResolutionInlineSize);
            if (ratio is { } r3 && !hasHeight)
            {
                contentHeight = (borderWidth - extrasW) / r3;
            }
        }

        var borderHeight = LayoutHelpers.ResolveOwnBlockSize(box, edges, space, contentHeight);
        if (!hasWidth && ratio is { } r4 && !hasHeight && Math.Abs(borderHeight - extrasH - contentHeight) > 0.001f)
        {
            // max-height/min-height changed the height: keep the ratio.
            borderWidth = BoxModel.ClampInlineSize(style, edges, (borderHeight - extrasH) * r4 + extrasW, space.PercentageResolutionInlineSize);
        }

        var content = new Rect(edges.Border.Left + edges.Padding.Left, edges.Border.Top + edges.Padding.Top,
            Math.Max(0, borderWidth - extrasW), Math.Max(0, borderHeight - extrasH));
        IReadOnlyList<Fragment> children = box.Media is { } media
            ? MediaChildren(box, media, style, natural, content)
            : box.Image is { } image
            ? [new ImageFragment(new Point(content.X, content.Y), new Size(content.Width, content.Height), box.Node, style, image,
                ObjectFit(style, natural, content.Width, content.Height))]
            : box.Frame is { } frame
                ? [new FrameFragment(new Point(content.X, content.Y), new Size(content.Width, content.Height), box.Node, style, frame)]
                : [];
        var fragment = new BoxFragment(default, new Size(borderWidth, borderHeight), box, style, edges.Border, edges.Padding,
            children, LayoutHelpers.ClipsOverflow(style), box.Background);
        return new LayoutResult(fragment) { FirstBaseline = borderHeight, LastBaseline = borderHeight };
    }

    // A media element (#1202): the poster (while no frame shows) and the media fragment over the content box, which draws
    // the video's surface into the object-fit rectangle and the controls.
    private static IReadOnlyList<Fragment> MediaChildren(ReplacedBox box, MediaBoxContent media, ComputedStyle style, Size? natural, Rect content)
    {
        var origin = new Point(content.X, content.Y);
        var size = new Size(content.Width, content.Height);
        var fit = ObjectFit(style, natural, content.Width, content.Height);
        var fragment = new MediaFragment(origin, size, box.Node, style, media.Content, fit)
        {
            IsVideo = media.IsVideo,
            ShowsVideo = media.ShowsVideo,
            HasControls = media.HasControls,
            TimeLabel = media.TimeLabel,
            TimeLabelAscent = media.TimeLabelAscent,
            NoticeLines = media.NoticeLines,
        };
        return box.Image is { } poster ? [new ImageFragment(origin, size, box.Node, style, poster, fit), fragment] : [fragment];
    }

    // CSS 2.2 §10.3.2: a ratio but no natural size makes width the containing block's width less margins (as for a
    // block in normal flow); 300 without a ratio or while the containing block's width is unknown (intrinsic sizing).
    private static float StretchWidth(ReplacedBox box, in BoxEdges edges, float extrasW, in ConstraintSpace space)
    {
        var stretch = space.PercentageResolutionInlineSize - edges.Margin.Left - edges.Margin.Right - extrasW;
        return box.NaturalSize is null && box.NaturalRatio is not null && stretch > 0 ? stretch : 300;
    }

    // The rectangle the image is drawn into, relative to the content box: sized by object-fit, placed by object-position
    // (a percentage of the free space, which is negative when the image overflows; a length from the left/top edge).
    private static Rect ObjectFit(ComputedStyle style, Size? natural, float width, float height)
    {
        var fit = style.ObjectFit;
        if (fit == Css.ObjectFit.Fill || natural is not { Width: > 0, Height: > 0 } n)
        {
            return new Rect(0, 0, width, height);
        }

        var contain = Math.Min(width / n.Width, height / n.Height);
        var scale = fit switch
        {
            Css.ObjectFit.Contain => contain,
            Css.ObjectFit.Cover => Math.Max(width / n.Width, height / n.Height),
            Css.ObjectFit.ScaleDown => Math.Min(1, contain),
            _ => 1,
        };
        var w = n.Width * scale;
        var h = n.Height * scale;
        return new Rect(Position(style.ObjectPositionX, width - w), Position(style.ObjectPositionY, height - h), w, h);
    }

    private static float Position(LengthPercentage position, float free) => position.Resolve(free);

    // An outside list marker: the shaped marker text in a box of its content-area height.
    private LayoutResult LayoutMarker(ListMarkerBox box)
    {
        var style = box.Style;
        if (box.ImageSize is { } image)
        {
            // An image marker sits on the baseline, a space's width before the content.
            var gap = Shaper.Shape(" ", LayoutHelpers.ShapeOptionsOf(style)).Width;
            var imageFragment = new BoxFragment(default, new Size(image.Width + gap, image.Height), box, style, default, default, [], false, box.Background);
            return new LayoutResult(imageFragment) { FirstBaseline = image.Height, LastBaseline = image.Height };
        }

        var shaped = Shaper.Shape(box.Text, LayoutHelpers.ShapeOptionsOf(style));
        var metrics = LayoutHelpers.MetricsOf(style, Fonts);
        var height = metrics.Ascent + metrics.Descent;
        var children = new List<Fragment>();
        var x = 0f;
        foreach (var run in shaped.Runs)
        {
            children.Add(new TextFragment(new Point(x, 0), new Size(run.Width, height), null, style, run, metrics.Ascent));
            x += run.Width;
        }

        var fragment = new BoxFragment(default, new Size(shaped.Width, height), box, style, default, default, children, false, null);
        return new LayoutResult(fragment) { FirstBaseline = metrics.Ascent, LastBaseline = metrics.Ascent };
    }
}
