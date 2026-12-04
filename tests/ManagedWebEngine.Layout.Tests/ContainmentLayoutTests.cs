using ManagedWebEngine.Css;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>The size containment of query containers (#1242): container-type size and inline-size.</summary>
public sealed class ContainmentLayoutTests
{
    [Theory]
    [InlineData(DisplayInside.Flow)]
    [InlineData(DisplayInside.Flex)]
    [InlineData(DisplayInside.Grid)]
    public void Size_container_with_auto_height_is_sized_as_if_empty(DisplayInside inside)
    {
        var page = new LayoutHarness();
        var container = page.Add(page.Body, "div", BlockStyle with
        {
            Display = new(DisplayOutside.Block, inside, false),
            ContainerType = ContainerType.Size,
            PaddingTop = new LengthPercentage(5, false),
            PaddingBottom = new LengthPercentage(5, false),
        });
        page.Add(container, "div", BlockStyle with { Width = Px(100), Height = Px(80) });
        var normal = page.Add(page.Body, "div", BlockStyle with { Display = new(DisplayOutside.Block, inside, false), ContainerType = ContainerType.InlineSize });
        page.Add(normal, "div", BlockStyle with { Width = Px(100), Height = Px(80) });

        var tree = page.Layout();

        Assert.Equal(10, tree.BoxOf(container).Height);
        Assert.Equal(80, tree.BoxOf(normal).Height);
    }

    [Fact]
    public void Size_container_keeps_its_min_height_and_an_explicit_height()
    {
        var page = new LayoutHarness();
        var withMin = page.Add(page.Body, "div", BlockStyle with { ContainerType = ContainerType.Size, MinHeight = Px(30) });
        page.Add(withMin, "div", BlockStyle with { Height = Px(80) });
        var withHeight = page.Add(page.Body, "div", BlockStyle with { ContainerType = ContainerType.Size, Height = Px(50) });
        page.Add(withHeight, "div", BlockStyle with { Height = Px(80) });

        var tree = page.Layout();

        Assert.Equal(30, tree.BoxOf(withMin).Height);
        Assert.Equal(50, tree.BoxOf(withHeight).Height);
    }

    [Fact]
    public void Inline_size_container_contributes_no_content_width()
    {
        var page = new LayoutHarness();
        var shrink = page.Add(page.Body, "div", InlineBlockStyle);
        var container = page.Add(shrink, "div", BlockStyle with { ContainerType = ContainerType.InlineSize });
        page.Add(container, "div", BlockStyle with { Width = Px(200), Height = Px(10) });

        var tree = page.Layout();

        Assert.Equal(0, tree.BoxOf(shrink).Width);
    }
}
