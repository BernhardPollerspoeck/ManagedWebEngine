using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout;

/// <summary>A box of the box tree, built by the box tree builder before any formatting context runs.</summary>
public abstract class Box
{
    private readonly List<Box> _children = [];

    protected Box(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null)
    {
        ArgumentNullException.ThrowIfNull(style);
        Node = node;
        Style = style;
        Background = background ?? [];
    }

    /// <summary>Null for anonymous boxes.</summary>
    public Node? Node { get; }

    /// <remarks>
    /// Layout swaps it for the flow-relative style of a vertical writing mode while it lays the box out (ticket #1294), and
    /// back afterwards.
    /// </remarks>
    public ComputedStyle Style { get; internal set; }

    /// <summary>
    /// One entry per layer of Style.BackgroundLayers: its url image resolved through IImageLookup by the builder; null for
    /// none, a gradient, or an image still loading or broken. Empty when no layer has an image.
    /// </summary>
    public IReadOnlyList<BackgroundImage?> Background { get; }

    /// <summary>
    /// One entry per layer of Style.MaskLayers, resolved like <see cref="Background"/> (null for none, a gradient, or an
    /// image still loading or broken); empty when no mask layer has an image. Set by the box tree builder.
    /// </summary>
    public IReadOnlyList<BackgroundImage?> Mask { get; set; } = [];

    public Box? Parent { get; private set; }

    public IReadOnlyList<Box> Children => _children;

    /// <summary>Which formatting context lays out this box's contents; the dispatcher picks the context from it.</summary>
    public abstract FormattingContextKind ContentFormattingContext { get; }

    /// <summary>Used by the box tree builder and by tests; formatting contexts never call it.</summary>
    public void AppendChild(Box child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent is not null)
        {
            throw new InvalidOperationException("The box already has a parent.");
        }

        child.Parent = this;
        _children.Add(child);
    }

    /// <summary>
    /// Takes the box out of its parent for the box tree builder (#1478), which moves the kept boxes of an unchanged subtree into
    /// the new boxes of their changed ancestors. The old parent is dropped with the old tree, so it keeps its list as it is.
    /// </summary>
    internal void DetachFromParent() => Parent = null;

    /// <summary>
    /// The layout's cache of this box (#1479): its last layout results and intrinsic sizes, reused while the box (and so its
    /// subtree, which the box tree builder keeps only unchanged) is laid out again under the same constraints.
    /// </summary>
    internal object? LayoutCache { get; set; }

    /// <summary>
    /// The box this one replaces (#1479): the box of the same element with the same style that the last build made, for a box
    /// built again only because something below it changed. The layout takes the predecessor's last fragments where the
    /// changed descendants come out of their layout as before (a layout root); cleared after the layout.
    /// </summary>
    internal Box? Predecessor { get; set; }
}

public enum FormattingContextKind : byte
{
    /// <summary>Laid out by the block context of FormattingContextSet.</summary>
    Block,

    /// <summary>Laid out by the inline context.</summary>
    Inline,

    /// <summary>Laid out by the flex context.</summary>
    Flex,

    /// <summary>Laid out by the table context.</summary>
    Table,

    /// <summary>Laid out by the grid context.</summary>
    Grid,

    /// <summary>ReplacedBox, ListMarkerBox: laid out by the dispatcher itself.</summary>
    Atom,

    /// <summary>
    /// TextBox, LineBreakBox, InlineBox, table-internal boxes: laid out inside their parent's context,
    /// never passed to LayoutChild (doing so throws InvalidOperationException).
    /// </summary>
    Internal,
}

/// <summary>ContentFormattingContext = Inline if ChildrenAreInline, else Block.</summary>
public sealed class BlockContainerBox : Box
{
    public BlockContainerBox(Node? node, ComputedStyle style, bool childrenAreInline, bool establishesBfc, IReadOnlyList<BackgroundImage?>? background = null)
        : base(node, style, background)
    {
        ChildrenAreInline = childrenAreInline;
        EstablishesBfc = establishesBfc;
    }

    public bool ChildrenAreInline { get; }

    public bool EstablishesBfc { get; }

    public override FormattingContextKind ContentFormattingContext =>
        ChildrenAreInline ? FormattingContextKind.Inline : FormattingContextKind.Block;
}

/// <summary>Internal: &lt;span&gt;, &lt;a&gt;, ...; laid out by the inline context of its block container.</summary>
public sealed class InlineBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal; whitespace not yet collapsed.</summary>
public sealed class TextBox : Box
{
    public TextBox(Node? node, ComputedStyle style, string text) : base(node, style)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    public string Text { get; }

    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal: &lt;br&gt;.</summary>
public sealed class LineBreakBox(Node? node, ComputedStyle style) : Box(node, style)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>
/// Atom: &lt;img&gt;, resolved through IImageLookup by the builder. Image and NaturalSize are null while loading or broken;
/// NaturalSize is also null for an image without a natural size, whose NaturalRatio may still be known (an SVG with a viewBox).
/// An &lt;iframe&gt; is a replaced box without image and natural size (300×150 by default) whose <see cref="Frame"/> holds
/// its nested document, resolved through IFrameLookup by the builder.
/// </summary>
public sealed class ReplacedBox : Box
{
    public ReplacedBox(Node? node, ComputedStyle style, ImageId? image, Size? naturalSize, IReadOnlyList<BackgroundImage?>? background = null,
        float? naturalRatio = null)
        : base(node, style, background)
    {
        Image = image;
        NaturalSize = naturalSize;
        NaturalRatio = naturalRatio;
    }

    public ImageId? Image { get; }

    public Size? NaturalSize { get; }

    /// <summary>The natural aspect ratio (width / height) when NaturalSize is null; null if the image has none.</summary>
    public float? NaturalRatio { get; }

    /// <summary>The nested document of an iframe, placed into its content box as a <see cref="FrameFragment"/>; null otherwise.</summary>
    public FrameContent? Frame { get; init; }

    /// <summary>The media of a &lt;video&gt; or &lt;audio&gt; element (#1202), laid out into a <see cref="MediaFragment"/>; null otherwise.</summary>
    public MediaBoxContent? Media { get; init; }

    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Atom;
}

/// <summary>Flex.</summary>
public sealed class FlexContainerBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Flex;
}

/// <summary>Grid: its children are the grid items (CSS Grid 1 §6.1), text runs wrapped in anonymous block containers.</summary>
public sealed class GridContainerBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Grid;
}

/// <summary>Table: the whole table, i.e. the table box plus its captions.</summary>
public sealed class TableWrapperBox(Node? node, ComputedStyle style) : Box(node, style)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Table;
}

/// <summary>Internal: the grid, laid out by the table context as part of the wrapper.</summary>
public sealed class TableBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal.</summary>
public sealed class TableRowGroupBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal.</summary>
public sealed class TableRowBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal.</summary>
public sealed class TableColumnBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Internal.</summary>
public sealed class TableColumnGroupBox(Node? node, ComputedStyle style, IReadOnlyList<BackgroundImage?>? background = null) : Box(node, style, background)
{
    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Internal;
}

/// <summary>Block or Inline by its children, like a block container; the table context lays out its contents through LayoutChild.</summary>
public sealed class TableCellBox : Box
{
    public TableCellBox(Node? node, ComputedStyle style, bool childrenAreInline, IReadOnlyList<BackgroundImage?>? background = null)
        : base(node, style, background) => ChildrenAreInline = childrenAreInline;

    public bool ChildrenAreInline { get; }

    public override FormattingContextKind ContentFormattingContext =>
        ChildrenAreInline ? FormattingContextKind.Inline : FormattingContextKind.Block;
}

/// <summary>Block or Inline by its children; the table context lays it out through LayoutChild.</summary>
public sealed class TableCaptionBox : Box
{
    public TableCaptionBox(Node? node, ComputedStyle style, bool childrenAreInline, IReadOnlyList<BackgroundImage?>? background = null)
        : base(node, style, background) => ChildrenAreInline = childrenAreInline;

    public bool ChildrenAreInline { get; }

    public override FormattingContextKind ContentFormattingContext =>
        ChildrenAreInline ? FormattingContextKind.Inline : FormattingContextKind.Block;
}

/// <summary>Atom: outside marker ("•", "1.", or a list-style-image); inside markers are generated as TextBox (or an image as ReplacedBox).</summary>
public sealed class ListMarkerBox : Box
{
    public ListMarkerBox(Node? node, ComputedStyle style, string text, IReadOnlyList<BackgroundImage?>? background = null) : base(node, style, background)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    public string Text { get; }

    /// <summary>
    /// An image marker (list-style-image, #1237): its size; the image is the style's only background layer (a url() image
    /// resolved in <see cref="Box.Background"/>, or a gradient). Null for a text marker.
    /// </summary>
    public Size? ImageSize { get; init; }

    public override FormattingContextKind ContentFormattingContext => FormattingContextKind.Atom;
}
