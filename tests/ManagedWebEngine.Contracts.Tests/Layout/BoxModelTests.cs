using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>BoxModel is shared code in Layout.Abstractions; every formatting context relies on it.</summary>
public sealed class BoxModelTests
{
    private static readonly ComputedStyle Boxed = ComputedStyle.Initial with
    {
        MarginTop = new LengthPercentageAuto(10, LengthKind.Length),
        MarginRight = new LengthPercentageAuto(0, LengthKind.Auto),
        MarginBottom = new LengthPercentageAuto(10, LengthKind.Percentage),
        MarginLeft = new LengthPercentageAuto(0, LengthKind.Auto),
        PaddingLeft = new LengthPercentage(5, false),
        PaddingRight = new LengthPercentage(5, true),
        BorderLeftWidth = 2,
        BorderRightWidth = 3,
        BorderTopWidth = 1,
    };

    [Fact]
    public void ResolveEdges_resolves_percentages_against_the_inline_size_and_flags_auto_margins()
    {
        var edges = BoxModel.ResolveEdges(Boxed, percentageBaseInlineSize: 200);

        Assert.Equal(new Edges(10, 0, 20, 0), edges.Margin);
        Assert.Equal(new Edges(0, 10, 0, 5), edges.Padding);
        Assert.Equal(new Edges(1, 3, 0, 2), edges.Border);
        Assert.Equal(AutoMargins.Left | AutoMargins.Right, edges.AutoMargins);
    }

    [Fact]
    public void ResolveInlineSize_is_null_for_auto_and_adds_borders_and_padding_for_content_box()
    {
        var edges = BoxModel.ResolveEdges(Boxed, 200);

        Assert.Null(BoxModel.ResolveInlineSize(Boxed, edges, 200));
        Assert.Equal(100 + 20, BoxModel.ResolveInlineSize(Boxed with { Width = new(100, LengthKind.Length) }, edges, 200));
        Assert.Equal(100, BoxModel.ResolveInlineSize(Boxed with { Width = new(50, LengthKind.Percentage), BoxSizing = BoxSizing.BorderBox }, edges, 200));
    }

    [Fact]
    public void ClampInlineSize_applies_max_then_min()
    {
        var style = Boxed with { MinWidth = new(150, LengthKind.Length), MaxWidth = new(100, LengthKind.Length) };
        var edges = BoxModel.ResolveEdges(style, 200);

        Assert.Equal(150 + 20, BoxModel.ClampInlineSize(style, edges, 500, 200));
        Assert.Equal(60 + 20, BoxModel.ClampInlineSize(Boxed with { MaxWidth = new(30, LengthKind.Percentage) }, edges, 500, 200));
    }

    [Fact]
    public void ResolveBlockSize_uses_content_height_for_auto_and_ignores_percentages_without_a_base()
    {
        var edges = BoxModel.ResolveEdges(Boxed, 200);

        Assert.Equal(40 + 1, BoxModel.ResolveBlockSize(Boxed, edges, contentBlockSize: 40, percentageBaseBlockSize: null));
        Assert.Equal(40 + 1, BoxModel.ResolveBlockSize(Boxed with { Height = new(50, LengthKind.Percentage) }, edges, 40, null));
        Assert.Equal(150 + 1, BoxModel.ResolveBlockSize(Boxed with { Height = new(50, LengthKind.Percentage) }, edges, 40, 300));
        Assert.Equal(60 + 1, BoxModel.ResolveBlockSize(Boxed with { MinHeight = new(60, LengthKind.Length) }, edges, 40, null));
    }
}
