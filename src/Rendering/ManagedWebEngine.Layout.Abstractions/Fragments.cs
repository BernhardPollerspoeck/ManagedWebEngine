using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>The output of layout. Immutable; rebuilt on every layout in M1.</summary>
public sealed class FragmentTree
{
    public FragmentTree(BoxFragment root, Size documentSize)
    {
        ArgumentNullException.ThrowIfNull(root);
        Root = root;
        DocumentSize = documentSize;
    }

    /// <summary>The initial containing block.</summary>
    public BoxFragment Root { get; }

    /// <summary>Scrollable size.</summary>
    public Size DocumentSize { get; }
}

public abstract class Fragment
{
    private protected Fragment(Point offset, Size size, Node? node)
    {
        Offset = offset;
        Size = size;
        Node = node;
    }

    /// <summary>Relative to the parent fragment's border box.</summary>
    public Point Offset { get; }

    public Size Size { get; }

    /// <summary>For hit testing and later DevTools; never read by paint.</summary>
    public Node? Node { get; }

    // What the fragment and its descendants hold (#1620), found on the first question: fragments are immutable and a layout
    // reuses the fragments of unchanged subtrees, so after a small change only the new fragments are looked at.
    private Contents _contents;

    /// <summary>Whether this fragment or one below it is the fragment of an absolutely positioned or fixed box.</summary>
    public bool ContainsOutOfFlow => (Find() & Contents.OutOfFlow) != 0;

    /// <summary>Whether this fragment or one below it is a scroll container.</summary>
    public bool ContainsScrollContainer => (Find() & Contents.ScrollContainer) != 0;

    /// <summary>Whether this fragment or one below it is the fragment of a query container (container-type other than normal).</summary>
    public bool ContainsQueryContainer => (Find() & Contents.QueryContainer) != 0;

    /// <summary>Whether this fragment or one below it is the fragment of a transformed box (not an inline box).</summary>
    public bool ContainsTransform => (Find() & Contents.Transform) != 0;

    /// <summary>
    /// The layout's cache of the fragment's extent (#1620): the right and bottom edges of the fragment and its descendants that
    /// count for the document's scrollable size, relative to the fragment's border box. Valid where <see cref="HasExtent"/>.
    /// </summary>
    internal Point Extent { get; set; }

    internal bool HasExtent { get; set; }

    /// <summary>The layout's cache of an out-of-flow box placed for this placeholder fragment (#1620).</summary>
    internal object? Placed { get; set; }

    private Contents Find()
    {
        if (_contents != Contents.None)
        {
            return _contents;
        }

        var found = Contents.Known;
        IReadOnlyList<Fragment> children = [];
        switch (this)
        {
            case BoxFragment box:
                if (box.Style.Position is Position.Absolute or Position.Fixed)
                {
                    found |= Contents.OutOfFlow;
                }

                if (box.IsScrollContainer)
                {
                    found |= Contents.ScrollContainer;
                }

                if (box.Style.ContainerType != ContainerType.Normal)
                {
                    found |= Contents.QueryContainer;
                }

                if (box.Style.HasTransform && box.Box is not InlineBox)
                {
                    found |= Contents.Transform;
                }

                children = box.Children;
                break;
            case LineFragment line:
                children = line.Children;
                break;
        }

        foreach (var child in children)
        {
            found |= child.Find();
        }

        _contents = found;
        return found;
    }

    [Flags]
    private enum Contents : byte
    {
        None = 0,
        Known = 1,
        OutOfFlow = 2,
        ScrollContainer = 4,
        QueryContainer = 8,
        Transform = 16,
    }
}

public sealed class BoxFragment : Fragment
{
    public BoxFragment(Point offset, Size size, Box box, ComputedStyle style, Edges border, Edges padding,
        IReadOnlyList<Fragment> children, bool clipsOverflow, IReadOnlyList<BackgroundImage?>? background)
        : base(offset, size, box?.Node)
    {
        ArgumentNullException.ThrowIfNull(box);
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(children);
        Box = box;
        Style = style;
        Border = border;
        Padding = padding;
        Children = children;
        ClipsOverflow = clipsOverflow;
        Background = background ?? [];
    }

    public Box Box { get; }

    public ComputedStyle Style { get; }

    public Edges Border { get; }

    public Edges Padding { get; }

    public IReadOnlyList<Fragment> Children { get; }

    public bool ClipsOverflow { get; }

    /// <summary>Copied from Box.Background by the context that builds the fragment.</summary>
    public IReadOnlyList<BackgroundImage?> Background { get; }

    /// <summary>
    /// True for a scroll container (overflow auto, scroll or hidden in either axis): its content can be scrolled by an
    /// offset that Core keeps per element; with hidden only by script, without scrollbars.
    /// </summary>
    public bool IsScrollContainer { get; init; }

    /// <summary>
    /// The scrollable overflow rectangle of a scroll container, relative to its border box: the scrollport grown to every
    /// descendant's border box (and the end padding). Empty if the box is no scroll container.
    /// </summary>
    public Rect ScrollableOverflow { get; init; }

    /// <summary>The width of the vertical scrollbar of a scroll container, between its right border and padding (0 for none).</summary>
    public float VerticalScrollbarWidth { get; init; }

    /// <summary>The height of the horizontal scrollbar of a scroll container, above its bottom border (0 for none).</summary>
    public float HorizontalScrollbarHeight { get; init; }

    /// <summary>
    /// The column rules of a multi-column container (CSS Multicol 1, 4.2), relative to its border box: one rectangle per rule,
    /// as wide as column-rule-width, painted with the box's column-rule-style and column-rule-color above its border and
    /// below its content. Empty for other boxes.
    /// </summary>
    public IReadOnlyList<Rect> ColumnRules { get; init; } = [];

    /// <summary>The scrollport, relative to the border box: the padding box without the scrollbars.</summary>
    public Rect Scrollport => new(Border.Left, Border.Top,
        Math.Max(0, Size.Width - Border.Left - Border.Right - VerticalScrollbarWidth),
        Math.Max(0, Size.Height - Border.Top - Border.Bottom - HorizontalScrollbarHeight));

    /// <summary>The largest scroll offset of a scroll container in each axis (0 if its content fits).</summary>
    public Point MaxScrollOffset
    {
        get
        {
            if (!IsScrollContainer)
            {
                return default;
            }

            var port = Scrollport;
            return new Point(Math.Max(0, ScrollableOverflow.X + ScrollableOverflow.Width - port.X - port.Width),
                Math.Max(0, ScrollableOverflow.Y + ScrollableOverflow.Height - port.Y - port.Height));
        }
    }
}

/// <summary>
/// The image of one background layer; position, size and repeat come from the layer in Style; the paint phase computes the
/// tiles. An image without a complete natural size (an SVG) has 0 for the missing dimensions and may have a NaturalRatio
/// (width / height).
/// </summary>
public sealed record BackgroundImage(ImageId Image, Size NaturalSize, float? NaturalRatio = null);

public sealed class LineFragment : Fragment
{
    public LineFragment(Point offset, Size size, IReadOnlyList<Fragment> children, float baseline)
        : base(offset, size, null)
    {
        ArgumentNullException.ThrowIfNull(children);
        Children = children;
        Baseline = baseline;
    }

    public IReadOnlyList<Fragment> Children { get; }

    public float Baseline { get; }

    /// <summary>True if the line ends with a forced break (&lt;br&gt; or a preserved line feed), false for a soft wrap.</summary>
    public bool EndsWithForcedBreak { get; init; }

    /// <summary>
    /// The whole line before text-overflow: ellipsis cut it (#1607), null for a line that was not cut: its extent counts in
    /// the scrollable overflow, and the paint phase cuts it again at the end of its scrolled container's visible part.
    /// </summary>
    public LineFragment? Unellipsized { get; init; }

    /// <summary>The "…" of a line cut by text-overflow: ellipsis, as text fragments from x 0 of the line.</summary>
    public IReadOnlyList<TextFragment>? Ellipsis { get; init; }
}

public sealed class TextFragment : Fragment
{
    public TextFragment(Point offset, Size size, Node? node, ComputedStyle style, GlyphRun glyphs, float baseline)
        : base(offset, size, node)
    {
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(glyphs);
        Style = style;
        Glyphs = glyphs;
        Baseline = baseline;
    }

    public ComputedStyle Style { get; }

    /// <summary>Already shaped; slice of the run for this line.</summary>
    public GlyphRun Glyphs { get; }

    public float Baseline { get; }

    /// <summary>
    /// True for a run in a vertical line (writing-mode vertical-rl or vertical-lr, ticket #1294): layout shaped and placed it
    /// in the line's own horizontal coordinates, where <see cref="Baseline"/> is measured from the line's over side and the
    /// run's length is <see cref="Fragment.Size"/>'s height. The paint phase turns it clockwise into the fragment and sets the
    /// characters that text-orientation keeps upright back upright.
    /// </summary>
    public bool IsInVerticalLine { get; init; }

    /// <summary>
    /// The rendered text (white space collapsed, transformed) the glyph run was shaped from: GlyphRun.TextStart, TextLength
    /// and Clusters index into it. Empty if not known (generated text such as list markers).
    /// </summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>
    /// Where the rendered text comes from in the data of <see cref="Fragment.Node"/> (a DOM text node): entry i is the
    /// offset of the character that produced Text[i], the extra last entry the end of the source text. Empty if Text is.
    /// </summary>
    public IReadOnlyList<int> SourceOffsets { get; init; } = [];

    /// <summary>
    /// The rendered characters of this fragment inside <paramref name="range"/>, as indices into <see cref="Text"/>
    /// (<paramref name="to"/> exclusive): a character is selected when the offset it comes from lies inside the range.
    /// False if none is, or the fragment has no source offsets.
    /// </summary>
    public bool TryGetSelectedCharacters(TextRange range, out int from, out int to)
    {
        ArgumentNullException.ThrowIfNull(range);
        from = to = 0;
        if (Node is null || Text.Length == 0 || SourceOffsets.Count != Text.Length + 1
            || !range.TryGetSpan(Node, out var start, out var end))
        {
            return false;
        }

        var first = Math.Clamp(Glyphs.TextStart, 0, Text.Length);
        var last = Math.Clamp(Glyphs.TextStart + Glyphs.TextLength, first, Text.Length);
        from = first;
        while (from < last && SourceOffsets[from] < start)
        {
            from++;
        }

        to = from;
        while (to < last && SourceOffsets[to] < end)
        {
            to++;
        }

        return from < to;
    }
}

public sealed class ImageFragment : Fragment
{
    public ImageFragment(Point offset, Size size, Node? node, ComputedStyle style, ImageId image, Rect contentRect)
        : base(offset, size, node)
    {
        ArgumentNullException.ThrowIfNull(style);
        Style = style;
        Image = image;
        ContentRect = contentRect;
    }

    public ComputedStyle Style { get; }

    public ImageId Image { get; }

    public Rect ContentRect { get; }
}

/// <summary>
/// The content box of an &lt;iframe&gt; with its nested document: the paint phase paints the nested fragments clipped to
/// this fragment, scrolled by <see cref="FrameContent.Scroll"/>; the hit test stops here (Core routes into the nested document).
/// </summary>
public sealed class FrameFragment : Fragment
{
    public FrameFragment(Point offset, Size size, Node? node, ComputedStyle style, FrameContent content)
        : base(offset, size, node)
    {
        ArgumentNullException.ThrowIfNull(style);
        ArgumentNullException.ThrowIfNull(content);
        Style = style;
        Content = content;
    }

    public ComputedStyle Style { get; }

    public FrameContent Content { get; }
}
