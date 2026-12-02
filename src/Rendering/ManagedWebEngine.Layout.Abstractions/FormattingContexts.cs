using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The formatting contexts the dispatcher may use, one per kind. The host's composition root fills it with the real
/// contexts; a test fills the kinds it does not test with stubs.
/// </summary>
public sealed record FormattingContextSet(IFormattingContext Block, IFormattingContext Inline, IFormattingContext Flex, IFormattingContext Table,
    IFormattingContext Grid);

public interface IFormattingContext
{
    /// <summary>
    /// Lays out the box's contents under the given constraints. Pure function of box, constraints and the
    /// results of child layouts; it does not keep state between calls.
    /// </summary>
    LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context);

    /// <summary>Min-content and max-content inline size, for shrink-to-fit, flex basis and table column widths.</summary>
    IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context);

    /// <summary>
    /// The min-content and max-content inline size of the box's contents plus its borders and padding, ignoring the box's
    /// own width, min-width and max-width: the content size of a flex item (automatic minimum size, flex-basis: content).
    /// A context that does not distinguish the two falls back to <see cref="ComputeIntrinsicSizes"/>.
    /// </summary>
    IntrinsicSizes ComputeContentIntrinsicSizes(Box box, ILayoutContext context) => ComputeIntrinsicSizes(box, context);
}

/// <param name="AvailableInlineSize">Definite width the box may use; with IsFixedInlineSize: the box's border-box width.</param>
/// <param name="AvailableBlockSize">Null = indefinite height; with IsFixedBlockSize: the box's border-box height.</param>
/// <param name="PercentageResolutionInlineSize">The containing block's width.</param>
/// <param name="PercentageResolutionBlockSize">The containing block's height, null if indefinite.</param>
public readonly record struct ConstraintSpace(
    float AvailableInlineSize,
    float? AvailableBlockSize,
    float PercentageResolutionInlineSize,
    float? PercentageResolutionBlockSize)
{
    /// <summary>The parent dictates the width (block in flow, flex item, table cell).</summary>
    public bool IsFixedInlineSize { get; init; }

    /// <summary>The parent dictates the height (stretched flex item, table cell height).</summary>
    public bool IsFixedBlockSize { get; init; }

    /// <summary>
    /// The parent measures the content height: the box's height, min-height and max-height are ignored and its border-box
    /// height is its content height plus borders and padding (a column flex item's content size). Not with IsFixedBlockSize.
    /// </summary>
    public bool IsContentBlockSize { get; init; }

    /// <summary>
    /// The floats of the enclosing block formatting context that this box's line boxes and children avoid, in the frame of
    /// the box's border box (origin at its top left corner). Null or empty for a box that establishes a new block formatting
    /// context or has no floats around it.
    /// </summary>
    public ExclusionSpace? Exclusions { get; init; }
}

public readonly record struct IntrinsicSizes(float MinContent, float MaxContent);

public sealed record LayoutResult(BoxFragment Fragment)
{
    /// <summary>For inline-block, flex and table baseline alignment.</summary>
    public float? FirstBaseline { get; init; }

    public float? LastBaseline { get; init; }

    /// <summary>
    /// Block margin collapsing through the boundary: the margins of the contents that collapse through the box's top edge,
    /// without the box's own margins (the parent resolves those).
    /// </summary>
    public CollapsedMargins CollapsedMarginBefore { get; init; }

    /// <summary>The same through the box's bottom edge; an empty box reports the same set as before.</summary>
    public CollapsedMargins CollapsedMarginAfter { get; init; }

    /// <summary>
    /// For a box that does not establish a block formatting context: the floats of the enclosing context after this box,
    /// the incoming ones plus those placed inside it, in the frame of the box's border box. Null if there are none.
    /// </summary>
    public ExclusionSpace? Exclusions { get; init; }
}

/// <summary>
/// A set of adjoining margins (CSS 2.2 §8.3.1), kept as its largest positive and its most negative margin, so that
/// collapsing stays exact however many margins meet and in whatever order.
/// </summary>
public readonly record struct CollapsedMargins(float Positive, float Negative)
{
    /// <summary>The collapsed margin: largest positive plus most negative.</summary>
    public float Value => Positive + Negative;

    /// <summary>The set with one more margin.</summary>
    public CollapsedMargins With(float margin) => new(Math.Max(Positive, margin), Math.Min(Negative, margin));

    /// <summary>The union of two sets.</summary>
    public CollapsedMargins With(CollapsedMargins other) =>
        new(Math.Max(Positive, other.Positive), Math.Min(Negative, other.Negative));
}

/// <summary>What a formatting context gets from the dispatcher.</summary>
public interface ILayoutContext
{
    /// <summary>Lays out a child box with the context from FormattingContextSet that matches child.ContentFormattingContext.</summary>
    LayoutResult LayoutChild(Box child, in ConstraintSpace space);

    IntrinsicSizes GetIntrinsicSizes(Box child);

    /// <summary>The child's content-only intrinsic sizes (see <see cref="IFormattingContext.ComputeContentIntrinsicSizes"/>).</summary>
    IntrinsicSizes GetContentIntrinsicSizes(Box child);

    IFontSystem Fonts { get; }

    ITextShaper Shaper { get; }

    ILineBreaker LineBreaker { get; }

    /// <summary>The UAX #9 resolver; null lays text out without bidi reordering, every paragraph in one direction.</summary>
    IBidiResolver? BidiResolver => null;

    LayoutEnvironment Environment { get; }
}
