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
