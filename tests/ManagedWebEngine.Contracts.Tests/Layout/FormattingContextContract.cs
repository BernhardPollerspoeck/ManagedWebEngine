using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Flex;
using ManagedWebEngine.Layout.Grid;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>
/// The contract of <see cref="IFormattingContext"/> (design section 4.5.2, "Who sizes what"), for the flow, flex and grid contexts:
/// one derived class per context, each with a box tree it lays out.
/// </summary>
public abstract class FormattingContextContract
{
    protected static readonly ComputedStyle Boxed = ComputedStyle.Initial with
    {
        Display = new Display(DisplayOutside.Block, DisplayInside.Flow, false),
        BorderTopWidth = 1, BorderLeftWidth = 2, PaddingTop = new LengthPercentage(3, false), PaddingRight = new LengthPercentage(10, true),
        BackgroundColor = new Color(255, 0, 0, 255),
    };

    protected abstract IFormattingContext CreateContext();

    /// <summary>A box with the given style (based on <see cref="Boxed"/>) whose contents the context lays out.</summary>
    protected abstract Box CreateBox(ComputedStyle style);

    private Box CreateBox() => CreateBox(Boxed);

    [Fact]
    public void Returns_the_fragment_of_the_box_with_resolved_borders_and_padding()
    {
        var box = CreateBox();

        var fragment = CreateContext().Layout(box, Fixed(200), new TestLayoutContext()).Fragment;

        Assert.Same(box, fragment.Box);
        Assert.Same(box.Style, fragment.Style);
        Assert.Equal(new Edges(1, 0, 0, 2), fragment.Border);
        Assert.Equal(new Edges(3, 20, 0, 0), fragment.Padding);
    }

    [Fact]
    public void A_fixed_inline_size_is_the_border_box_width()
    {
        var fragment = CreateContext().Layout(CreateBox(), Fixed(200), new TestLayoutContext()).Fragment;

        Assert.Equal(200, fragment.Size.Width);
    }

    [Fact]
    public void A_fixed_block_size_is_the_border_box_height()
    {
        var space = Fixed(200) with { AvailableBlockSize = 77, IsFixedBlockSize = true };

        var fragment = CreateContext().Layout(CreateBox(), space, new TestLayoutContext()).Fragment;

        Assert.Equal(77, fragment.Size.Height);
    }

    [Fact]
    public void Layout_is_a_pure_function_of_box_and_constraints()
    {
        var box = CreateBox();
        var context = CreateContext();

        var first = context.Layout(box, Fixed(200), new TestLayoutContext()).Fragment;
        var second = context.Layout(box, Fixed(200), new TestLayoutContext()).Fragment;

        Assert.Equal(first.Size, second.Size);
        Assert.Equal(first.Children.Count, second.Children.Count);
    }

    [Fact]
    public void Max_content_is_not_smaller_than_min_content()
    {
        var sizes = CreateContext().ComputeIntrinsicSizes(CreateBox(), new TestLayoutContext());

        Assert.True(sizes.MaxContent >= sizes.MinContent);
        Assert.True(sizes.MinContent >= 2);
    }

    [Fact]
    public void Content_intrinsic_sizes_ignore_the_own_width()
    {
        var context = CreateContext();
        var layout = new TestLayoutContext();

        var withWidth = context.ComputeContentIntrinsicSizes(CreateBox(Boxed with { Width = new(1000, LengthKind.Length) }), layout);
        var intrinsic = context.ComputeIntrinsicSizes(CreateBox(Boxed with { Width = new(1000, LengthKind.Length) }), layout);

        Assert.Equal(context.ComputeIntrinsicSizes(CreateBox(), layout), withWidth);
        Assert.Equal(new IntrinsicSizes(1000 + 2, 1000 + 2), intrinsic);
    }

    [Fact]
    public void Measuring_the_content_block_size_ignores_height_and_min_height()
    {
        var context = CreateContext();
        var tall = CreateBox(Boxed with { Height = new(500, LengthKind.Length), MinHeight = new(400, LengthKind.Length) });

        var measured = context.Layout(tall, Fixed(200) with { IsContentBlockSize = true }, new TestLayoutContext()).Fragment;
        var auto = context.Layout(CreateBox(), Fixed(200), new TestLayoutContext()).Fragment;

        Assert.Equal(auto.Size.Height, measured.Size.Height);
        Assert.True(measured.Size.Height < 400);
    }

    [Fact]
    public void A_box_that_establishes_a_block_formatting_context_ignores_incoming_floats_and_reports_none()
    {
        var context = CreateContext();
        var withFloats = Fixed(200) with { Exclusions = ExclusionSpace.Empty.Add(new Exclusion(new Rect(0, 0, 150, 500), Float.Left)) };

        var plain = context.Layout(CreateBox(), Fixed(200), new TestLayoutContext());
        var result = context.Layout(CreateBox(), withFloats, new TestLayoutContext());

        Assert.Null(result.Exclusions);
        Assert.Equal(plain.Fragment.Size, result.Fragment.Size);
        Assert.Equal(plain.Fragment.Children.Select(c => c.Offset), result.Fragment.Children.Select(c => c.Offset));
    }

    protected static ConstraintSpace Fixed(float width) => new(width, null, width, null) { IsFixedInlineSize = true };
}

/// <summary>
/// The float part of the contract for the flow contexts (block and inline), whose boxes may or may not establish a block
/// formatting context: <see cref="ConstraintSpace.Exclusions"/> and <see cref="LayoutResult.Exclusions"/> in the frame of the
/// box's border box. A flex container always establishes an independent formatting context, so only the base tests apply to it.
/// </summary>
public abstract class FlowFormattingContextContract : FormattingContextContract
{
    protected static readonly ComputedStyle Floated = ComputedStyle.Initial with
    {
        Display = new Display(DisplayOutside.Block, DisplayInside.Flow, false),
        Float = Float.Left,
    };

    /// <summary>A box with the <see cref="Boxed"/> style holding the given float child (and in-flow content if the context needs it).</summary>
    protected abstract Box CreateBoxWithFloat(Box floatChild, bool establishesBfc);

    private (Box Box, TestLayoutContext Layout) BoxWithFloat(bool establishesBfc)
    {
        var floatChild = new BlockContainerBox(null, Floated, childrenAreInline: true, establishesBfc: true);
        var layout = new TestLayoutContext();
        layout.SetSize(floatChild, new Size(30, 40));
        return (CreateBoxWithFloat(floatChild, establishesBfc), layout);
    }

    [Fact]
    public void A_block_formatting_context_root_contains_its_floats_in_its_height()
    {
        var (box, layout) = BoxWithFloat(establishesBfc: true);

        var result = CreateContext().Layout(box, Fixed(200), layout);

        Assert.Null(result.Exclusions);
        Assert.True(result.Fragment.Size.Height >= 1 + 3 + 40);
    }

    [Fact]
    public void A_box_without_its_own_block_formatting_context_reports_its_floats_in_its_border_box_frame()
    {
        var (box, layout) = BoxWithFloat(establishesBfc: false);

        var result = CreateContext().Layout(box, Fixed(200), layout);

        var exclusion = Assert.Single(result.Exclusions!.Exclusions);
        // Inside the left border (2) and below the top border and padding (1 + 3).
        Assert.Equal(new Exclusion(new Rect(2, 4, 30, 40), Float.Left), exclusion);
    }

    [Fact]
    public void A_box_without_its_own_block_formatting_context_passes_incoming_floats_on_and_avoids_them()
    {
        var (box, layout) = BoxWithFloat(establishesBfc: false);
        var incoming = new Exclusion(new Rect(0, 0, 50, 100), Float.Left);
        var space = Fixed(200) with { Exclusions = ExclusionSpace.Empty.Add(incoming) };

        var result = CreateContext().Layout(box, space, layout);

        Assert.Equal([incoming, new Exclusion(new Rect(50, 4, 30, 40), Float.Left)], result.Exclusions!.Exclusions);
    }
}

public sealed class BlockFormattingContextContract : FlowFormattingContextContract
{
    protected override IFormattingContext CreateContext() => new BlockFormattingContext();

    protected override Box CreateBoxWithFloat(Box floatChild, bool establishesBfc)
    {
        var box = new BlockContainerBox(null, Boxed, childrenAreInline: false, establishesBfc);
        box.AppendChild(floatChild);
        return box;
    }

    protected override Box CreateBox(ComputedStyle style)
    {
        var box = new BlockContainerBox(null, style, childrenAreInline: false, establishesBfc: true);
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: false));
        return box;
    }
}

public sealed class InlineFormattingContextContract : FlowFormattingContextContract
{
    protected override IFormattingContext CreateContext() => new InlineFormattingContext();

    protected override Box CreateBoxWithFloat(Box floatChild, bool establishesBfc)
    {
        var box = new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc);
        box.AppendChild(floatChild);
        box.AppendChild(new TextBox(null, ComputedStyle.InheritFrom(Boxed), "words"));
        return box;
    }

    protected override Box CreateBox(ComputedStyle style)
    {
        var box = new BlockContainerBox(null, style, childrenAreInline: true, establishesBfc: true);
        box.AppendChild(new TextBox(null, ComputedStyle.InheritFrom(Boxed), "some words to lay out"));
        return box;
    }
}

public sealed class FlexFormattingContextContract : FormattingContextContract
{
    protected override IFormattingContext CreateContext() => new FlexFormattingContext();

    protected override Box CreateBox(ComputedStyle style)
    {
        var box = new FlexContainerBox(null, style with { Display = new Display(DisplayOutside.Block, DisplayInside.Flex, false) });
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: true));
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: true));
        return box;
    }
}

public sealed class GridFormattingContextContract : FormattingContextContract
{
    protected override IFormattingContext CreateContext() => new GridFormattingContext();

    protected override Box CreateBox(ComputedStyle style)
    {
        var columns = GridTrackList.Of(GridTrackSize.Auto, new GridTrackSize(GridBreadth.Auto, new GridBreadth(GridBreadthKind.Flex, 1)));
        var box = new GridContainerBox(null, style with { Display = new Display(DisplayOutside.Block, DisplayInside.Grid, false), GridTemplateColumns = columns });
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: true));
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: true));
        return box;
    }
}
