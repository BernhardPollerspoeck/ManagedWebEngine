using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Tests.LayoutHarness;

namespace ManagedWebEngine.Layout.Tests;

/// <summary>An outer &lt;svg&gt; in HTML is a replaced box (#1267): CSS size first, then its attributes and viewBox, 300×150 by default.</summary>
public sealed class InlineSvgSizingTests
{
    [Theory]
    [InlineData(null, null, null, 300, 150)]
    [InlineData("24", "16", null, 24, 16)]
    [InlineData("24px", "2em", null, 24, 32)]
    [InlineData("48", null, "0 0 24 12", 48, 24)]
    [InlineData(null, "30", "0 0 160 48", 100, 30)]
    [InlineData("60", null, null, 60, 150)]
    [InlineData("100%", "20", null, 300, 20)]
    public void Size_comes_from_the_attributes_and_the_view_box(string? width, string? height, string? viewBox, float expectedWidth,
        float expectedHeight)
    {
        var page = new LayoutHarness();
        var svg = AddSvg(page, page.Body, InlineStyle with { FontSize = 16 }, ("width", width), ("height", height), ("viewBox", viewBox));

        var box = page.Layout().BoxOf(svg).Fragment;

        Assert.Equal(new Size(expectedWidth, expectedHeight), box.Size);
    }

    [Fact]
    public void Css_size_wins_and_the_view_box_gives_the_missing_dimension()
    {
        var page = new LayoutHarness();
        var both = AddSvg(page, page.Body, BlockStyle with { Width = Px(20), Height = Px(10) }, ("width", "500"), ("height", "500"));
        var byWidth = AddSvg(page, page.Body, BlockStyle with { Width = Px(240) }, ("viewBox", "0 0 160 48"));

        var tree = page.Layout();

        Assert.Equal(new Size(20, 10), tree.BoxOf(both).Fragment.Size);
        Assert.Equal(new Size(240, 72), tree.BoxOf(byWidth).Fragment.Size);
    }

    [Fact]
    public void Only_the_outer_svg_makes_a_box_and_its_content_none()
    {
        var page = new LayoutHarness();
        var svg = AddSvg(page, page.Body, InlineStyle);
        var circle = page.Document.CreateElementNS(Namespaces.Svg, "circle");
        circle.StyleData = new ElementStyle(BlockStyle);
        svg.AppendChild(circle);

        var root = page.BuildBoxes();

        var replaced = Assert.Single(Descendants(root).OfType<ReplacedBox>());
        Assert.Same(svg, replaced.Node);
        Assert.Empty(replaced.Children);
        Assert.True(BoxTreeBuilder.IsOuterSvg(svg));
        Assert.False(BoxTreeBuilder.IsOuterSvg(circle));
    }

    private static Element AddSvg(LayoutHarness page, Node parent, ComputedStyle style, params (string Name, string? Value)[] attributes)
    {
        var svg = page.Document.CreateElementNS(Namespaces.Svg, "svg");
        svg.StyleData = new ElementStyle(style);
        foreach (var (name, value) in attributes)
        {
            if (value is not null)
            {
                svg.SetAttribute(name, value);
            }
        }

        parent.AppendChild(svg);
        return svg;
    }

    private static IEnumerable<Box> Descendants(Box box) => box.Children.SelectMany(child => (IEnumerable<Box>)[child, .. Descendants(child)]);
}
