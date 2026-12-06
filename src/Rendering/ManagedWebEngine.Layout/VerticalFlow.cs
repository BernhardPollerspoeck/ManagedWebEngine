using System.Runtime.CompilerServices;
using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>
/// Vertical writing modes (CSS Writing Modes 4, ticket #1294) on top of the horizontal formatting contexts. A block container
/// in vertical-rl or vertical-lr whose parent is horizontal (an orthogonal flow, §7.3) is laid out in its flow-relative
/// coordinates: every box of its subtree gets its logical style for the time of the layout (inline-size as width, block-start
/// as top, inline-start as left), the block and inline contexts lay it out as horizontal-tb, and the fragments are then
/// mapped to the physical page: the logical x becomes the physical y, the logical y the physical x, counted from the right in
/// vertical-rl. Inside a line the runs are turned clockwise in both modes, so the over side of a line is on the right.
/// </summary>
internal static class VerticalFlow
{
    private static readonly ConditionalWeakTable<ComputedStyle, ComputedStyle> LogicalStyles = new();
    private static readonly ConditionalWeakTable<ComputedStyle, ComputedStyle> PhysicalStyles = new();

    /// <summary>
    /// True for a block container in a vertical writing mode whose parent is horizontal (or which is the root): the box where
    /// a vertical flow starts. Flex, grid and table containers keep laying out as horizontal-tb.
    /// </summary>
    public static bool IsOrthogonalRoot(Box box) =>
        box is BlockContainerBox && box.Style.IsVerticalWritingMode && box.Parent?.Style.IsVerticalWritingMode != true;

    /// <summary>True when block-start is on the right (vertical-rl, sideways-rl): blocks stack from right to left.</summary>
    public static bool IsRightToLeft(WritingMode mode) => mode is WritingMode.VerticalRl or WritingMode.SidewaysRl;

    /// <summary>
    /// The style a box of a vertical flow is laid out with: its physical sides and sizes moved to their flow-relative places
    /// (top = block-start, bottom = block-end, left = top, right = bottom; width = height). A horizontal style stays as it is.
    /// </summary>
    public static ComputedStyle ToLogical(ComputedStyle style) =>
        style.IsVerticalWritingMode ? LogicalStyles.GetValue(style, CreateLogical) : style;

    /// <summary>The physical style a logical one of <see cref="ToLogical"/> came from; any other style as it is.</summary>
    public static ComputedStyle ToPhysical(ComputedStyle style) =>
        PhysicalStyles.TryGetValue(style, out var physical) ? physical : style;

    private static ComputedStyle CreateLogical(ComputedStyle s)
    {
        var rl = IsRightToLeft(s.WritingMode);
        var logical = s with
        {
            Width = s.Height,
            Height = s.Width,
            MinWidth = s.MinHeight,
            MinHeight = s.MinWidth,
            MaxWidth = s.MaxHeight,
            MaxHeight = s.MaxWidth,
            OverflowX = s.OverflowY,
            OverflowY = s.OverflowX,
            MarginTop = rl ? s.MarginRight : s.MarginLeft,
            MarginBottom = rl ? s.MarginLeft : s.MarginRight,
            MarginLeft = s.MarginTop,
            MarginRight = s.MarginBottom,
            PaddingTop = rl ? s.PaddingRight : s.PaddingLeft,
            PaddingBottom = rl ? s.PaddingLeft : s.PaddingRight,
            PaddingLeft = s.PaddingTop,
            PaddingRight = s.PaddingBottom,
            BorderTopWidth = rl ? s.BorderRightWidth : s.BorderLeftWidth,
            BorderBottomWidth = rl ? s.BorderLeftWidth : s.BorderRightWidth,
            BorderLeftWidth = s.BorderTopWidth,
            BorderRightWidth = s.BorderBottomWidth,
            BorderTopStyle = rl ? s.BorderRightStyle : s.BorderLeftStyle,
            BorderBottomStyle = rl ? s.BorderLeftStyle : s.BorderRightStyle,
            BorderLeftStyle = s.BorderTopStyle,
            BorderRightStyle = s.BorderBottomStyle,
            BorderTopColor = rl ? s.BorderRightColor : s.BorderLeftColor,
            BorderBottomColor = rl ? s.BorderLeftColor : s.BorderRightColor,
            BorderLeftColor = s.BorderTopColor,
            BorderRightColor = s.BorderBottomColor,
            Top = rl ? s.Right : s.Left,
            Bottom = rl ? s.Left : s.Right,
            Left = s.Top,
            Right = s.Bottom,
        };
        PhysicalStyles.AddOrUpdate(logical, s);
        return logical;
    }

    /// <summary>Gives every vertical box of the subtree its logical style; returns what <see cref="Restore"/> puts back.</summary>
    public static List<(Box Box, ComputedStyle Style)> SwapToLogical(Box root)
    {
        var swapped = new List<(Box, ComputedStyle)>();
        var pending = new Stack<Box>();
        pending.Push(root);
        while (pending.TryPop(out var box))
        {
            if (box.Style.IsVerticalWritingMode)
            {
                swapped.Add((box, box.Style));
                box.Style = ToLogical(box.Style);
            }

            foreach (var child in box.Children)
            {
                pending.Push(child);
            }
        }

        return swapped;
    }

    public static void Restore(List<(Box Box, ComputedStyle Style)> swapped)
    {
        foreach (var (box, style) in swapped)
        {
            box.Style = style;
        }
    }

    /// <summary>
    /// The physical fragment of a box laid out in its flow-relative coordinates: sizes transposed, offsets mapped against
    /// the parent's logical height (<paramref name="parentBlockSize"/>), styles, borders and padding back on their physical sides.
    /// </summary>
    public static BoxFragment ToPhysical(BoxFragment logical, WritingMode mode)
    {
        var kind = !IsRightToLeft(mode) ? MapKind.LeftToRight : MapKind.RightToLeft;
        return (BoxFragment)Map(logical, logical.Size.Height, kind, kind);
    }

    private enum MapKind : byte
    {
        /// <summary>vertical-lr between blocks: logical y is physical x.</summary>
        LeftToRight,

        /// <summary>vertical-rl, and inside every line: logical y counts from the right (a clockwise turn).</summary>
        RightToLeft,
    }

    // The fragment's own logical height is the extent its children's logical y is mapped against. kind maps the fragment's
    // own place; flowKind is the writing mode's, which the content of a box follows, also of a box inside a line.
    private static Fragment Map(Fragment fragment, float parentBlockSize, MapKind kind, MapKind flowKind)
    {
        var offset = MapOffset(fragment.Offset, fragment.Size, parentBlockSize, kind);
        var size = new Size(fragment.Size.Height, fragment.Size.Width);
        switch (fragment)
        {
            case BoxFragment box:
            {
                var children = MapChildren(box.Children, box.Size.Height, flowKind, flowKind);
                return new BoxFragment(offset, size, box.Box, ToPhysical(box.Style), MapEdges(box.Border, flowKind), MapEdges(box.Padding, flowKind),
                    children, box.ClipsOverflow, box.Background)
                {
                    IsScrollContainer = box.IsScrollContainer,
                    ScrollableOverflow = box.IsScrollContainer ? MapRect(box.ScrollableOverflow, box.Size.Height, flowKind) : box.ScrollableOverflow,
                    VerticalScrollbarWidth = box.HorizontalScrollbarHeight,
                    HorizontalScrollbarHeight = box.VerticalScrollbarWidth,
                };
            }

            case LineFragment line:
                // Inside a line the runs turn clockwise in both vertical modes: the over side of a line is on the right.
                return new LineFragment(offset, size, MapChildren(line.Children, line.Size.Height, MapKind.RightToLeft, flowKind), line.Baseline)
                {
                    EndsWithForcedBreak = line.EndsWithForcedBreak,
                };
            case TextFragment text:
                return new TextFragment(offset, size, text.Node, ToPhysical(text.Style), text.Glyphs, text.Baseline)
                {
                    Text = text.Text,
                    SourceOffsets = text.SourceOffsets,
                    IsInVerticalLine = true,
                };
            case ImageFragment image:
                return new ImageFragment(offset, size, image.Node, ToPhysical(image.Style), image.Image,
                    MapRect(image.ContentRect, image.Size.Height, flowKind));
            default:
                // Frames and media keep their size; only their place follows the writing mode.
                return fragment switch
                {
                    FrameFragment frame => new FrameFragment(MapOffset(frame.Offset, frame.Size, parentBlockSize, kind), frame.Size, frame.Node,
                        ToPhysical(frame.Style), frame.Content),
                    _ => fragment,
                };
        }
    }

    private static List<Fragment> MapChildren(IReadOnlyList<Fragment> children, float blockSize, MapKind kind, MapKind flowKind)
    {
        var mapped = new List<Fragment>(children.Count);
        foreach (var child in children)
        {
            mapped.Add(Map(child, blockSize, kind, flowKind));
        }

        return mapped;
    }

    private static Point MapOffset(Point offset, Size size, float parentBlockSize, MapKind kind) =>
        kind == MapKind.RightToLeft ? new Point(parentBlockSize - offset.Y - size.Height, offset.X) : new Point(offset.Y, offset.X);

    private static Rect MapRect(Rect rect, float blockSize, MapKind kind)
    {
        var offset = MapOffset(new Point(rect.X, rect.Y), new Size(rect.Width, rect.Height), blockSize, kind);
        return new Rect(offset.X, offset.Y, rect.Height, rect.Width);
    }

    // Logical top and bottom are block-start and block-end, left and right inline-start and inline-end (top and bottom).
    private static Edges MapEdges(Edges logical, MapKind kind) => kind == MapKind.RightToLeft
        ? new Edges(logical.Left, logical.Top, logical.Right, logical.Bottom)
        : new Edges(logical.Left, logical.Bottom, logical.Right, logical.Top);
}
