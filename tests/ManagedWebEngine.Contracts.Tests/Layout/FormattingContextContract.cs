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

    private static ConstraintSpace Fixed(float width) => new(width, null, width, null) { IsFixedInlineSize = true };
}

public sealed class BlockFormattingContextContract : FormattingContextContract
{
    protected override IFormattingContext CreateContext() => new BlockFormattingContext();

    protected override Box CreateBox(ComputedStyle style)
    {
        var box = new BlockContainerBox(null, style, childrenAreInline: false, establishesBfc: true);
        box.AppendChild(new BlockContainerBox(null, Boxed, childrenAreInline: true, establishesBfc: false));
        return box;
    }
}

public sealed class InlineFormattingContextContract : FormattingContextContract
{
    protected override IFormattingContext CreateContext() => new InlineFormattingContext();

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
