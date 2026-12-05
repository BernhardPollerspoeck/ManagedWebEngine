using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>The SVG presentation properties of inline SVG (#1267): parsing, inheritance and presentation attributes.</summary>
public sealed class SvgPresentationTests
{
    [Fact]
    public void Paint_and_stroke_properties_compute()
    {
        var style = StyledDocument.Declarations(
            "fill: rgb(1, 2, 3); stroke: url(#grad); stroke-width: 2.5px; stroke-linecap: round; stroke-linejoin: bevel; "
            + "stroke-dasharray: 4 2 1; fill-opacity: 0.5; stroke-opacity: 150%; fill-rule: evenodd");

        Assert.Equal(new SvgPaint(SvgPaintKind.Color, new Color(1, 2, 3, 255)), style.Fill);
        Assert.Equal(new SvgPaint(SvgPaintKind.Reference, default, "grad"), style.Stroke);
        Assert.Equal(2.5f, style.StrokeWidth);
        Assert.Equal(StrokeLinecap.Round, style.StrokeLinecap);
        Assert.Equal(StrokeLinejoin.Bevel, style.StrokeLinejoin);
        Assert.Equal("4 2 1", style.StrokeDasharray);
        Assert.Equal(0.5f, style.FillOpacity);
        Assert.Equal(1f, style.StrokeOpacity);
        Assert.Equal(FillRule.Evenodd, style.FillRule);
    }

    [Fact]
    public void Initial_values_are_black_fill_and_no_stroke()
    {
        var style = StyledDocument.Declarations("");

        Assert.Equal(SvgPaint.Black, style.Fill);
        Assert.Equal(SvgPaint.None, style.Stroke);
        Assert.Equal(1, style.StrokeWidth);
        Assert.Null(style.StrokeDasharray);
    }

    [Fact]
    public void Current_color_inherits_as_the_keyword_and_presentation_attributes_lose_to_author_rules()
    {
        var page = new StyledDocument();
        var svg = page.Document.CreateElementNS(Namespaces.Svg, "svg");
        svg.SetAttribute("class", "icon");
        page.Body.AppendChild(svg);
        var path = page.Document.CreateElementNS(Namespaces.Svg, "path");
        path.SetAttribute("fill", "blue");
        path.SetAttribute("stroke", "green");
        path.SetAttribute("stroke-width", "3");
        svg.AppendChild(path);
        var plain = page.Document.CreateElementNS(Namespaces.Svg, "rect");
        plain.SetAttribute("style", "color: rgb(0, 128, 0)");
        svg.AppendChild(plain);

        page.Style(".icon { fill: currentColor; color: rgb(255, 0, 0) } .icon path { fill: currentColor }");

        Assert.Equal(SvgPaintKind.CurrentColor, StyledDocument.Of(path).Fill.Kind);
        Assert.Equal(new SvgPaint(SvgPaintKind.Color, new Color(0, 128, 0, 255)), StyledDocument.Of(path).Stroke);
        Assert.Equal(3, StyledDocument.Of(path).StrokeWidth);
        // Inherited as the keyword: the rect resolves it against its own color, set by its style attribute.
        Assert.Equal(SvgPaintKind.CurrentColor, StyledDocument.Of(plain).Fill.Kind);
        Assert.Equal(new Color(0, 128, 0, 255), StyledDocument.Of(plain).Color);
    }
}
