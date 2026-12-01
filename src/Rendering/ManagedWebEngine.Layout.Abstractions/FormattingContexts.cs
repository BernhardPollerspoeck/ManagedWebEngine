using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The formatting contexts the dispatcher may use, one per kind. The host's composition root fills it with the real
/// contexts; a test fills the kinds it does not test with stubs.
/// </summary>
public sealed record FormattingContextSet(IFormattingContext Block, IFormattingContext Inline, IFormattingContext Flex, IFormattingContext Table);

public interface IFormattingContext
{
    /// <summary>
    /// Lays out the box's contents under the given constraints. Pure function of box, constraints and the
    /// results of child layouts; it does not keep state between calls.
    /// </summary>
    LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context);

    /// <summary>Min-content and max-content inline size, for shrink-to-fit, flex basis and table column widths.</summary>
    IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context);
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

    IFontSystem Fonts { get; }

    ITextShaper Shaper { get; }

    ILineBreaker LineBreaker { get; }

    LayoutEnvironment Environment { get; }
}
