using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class ComputedValueTests
{
    [Theory]
    [InlineData("10px", 10f)]
    [InlineData("2em", 32f)]
    [InlineData("1.5rem", 24f)]
    [InlineData("12pt", 16f)]
    [InlineData("1in", 96f)]
    [InlineData("10vw", 80f)]
    [InlineData("10vh", 60f)]
    [InlineData("calc(1em + 4px)", 20f)]
    [InlineData("calc(2 * (1rem - 6px))", 20f)]
    public void Lengths_compute_to_px(string text, float px)
    {
        Assert.Equal(new LengthPercentageAuto(px, LengthKind.Length), StyledDocument.Declarations("width: " + text).Width);
    }

    [Fact]
    public void Percentages_are_kept_for_layout()
    {
        var style = StyledDocument.Declarations("width: 50%; padding-left: 10%; max-width: 80%; margin-top: auto");

        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Percentage), style.Width);
        Assert.Equal(new LengthPercentage(10, true), style.PaddingLeft);
        Assert.Equal(new MaxSize(80, LengthKind.Percentage), style.MaxWidth);
        Assert.Equal(LengthKind.Auto, style.MarginTop.Kind);
    }

    [Fact]
    public void Em_refers_to_the_element_font_size_and_font_size_em_to_the_parent()
    {
        var style = StyledDocument.Declarations("font-size: 2em; margin-left: 1em; line-height: 150%");

        Assert.Equal(32, style.FontSize);
        Assert.Equal(new LengthPercentageAuto(32, LengthKind.Length), style.MarginLeft);
        Assert.Equal(new LineHeight(LineHeightKind.Length, 48), style.LineHeight);
    }

    [Fact]
    public void Rem_refers_to_the_root_font_size()
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        page.Style("html { font-size: 20px } div { font-size: 3em; width: 2rem }");

        Assert.Equal(60, StyledDocument.Of(div).FontSize);
        Assert.Equal(new LengthPercentageAuto(40, LengthKind.Length), StyledDocument.Of(div).Width);
    }

    [Theory]
    [InlineData("initial", 16f, 32f)]
    [InlineData("inherit", 20f, 40f)]
    [InlineData("unset", 20f, 40f)]
    public void Font_size_css_wide_keywords(string keyword, float fontSize, float margin)
    {
        var page = new StyledDocument();
        var div = page.Add("div");
        var h1 = page.Add(div, "h1");
        page.Style("div { font-size: 20px } h1 { font-size: " + keyword + "; margin-top: 2em }");

        Assert.Equal(fontSize, StyledDocument.Of(h1).FontSize);
        Assert.Equal(new LengthPercentageAuto(margin, LengthKind.Length), StyledDocument.Of(h1).MarginTop);
    }

    [Theory]
    [InlineData("small", 16f * 8 / 9)]
    [InlineData("x-large", 24f)]
    [InlineData("larger", 19.2f)]
    [InlineData("150%", 24f)]
    public void Font_size_keywords_and_percentages(string text, float px)
    {
        Assert.Equal(px, StyledDocument.Declarations("font-size: " + text).FontSize, 3);
    }

    [Theory]
    [InlineData("red", 255, 0, 0, 255)]
    [InlineData("#abc", 0xAA, 0xBB, 0xCC, 255)]
    [InlineData("#11223344", 0x11, 0x22, 0x33, 0x44)]
    [InlineData("rgb(10, 20, 30)", 10, 20, 30, 255)]
    [InlineData("rgba(10, 20, 30, 0)", 10, 20, 30, 0)]
    [InlineData("hsl(0, 100%, 50%)", 255, 0, 0, 255)]
    [InlineData("hsla(120, 100%, 25%, 1)", 0, 128, 0, 255)]
    [InlineData("transparent", 0, 0, 0, 0)]
    public void Colors(string text, int r, int g, int b, int a)
    {
        var color = StyledDocument.Declarations("background-color: " + text).BackgroundColor;

        Assert.Equal((byte)r, color.R);
        Assert.InRange(color.G, g - 1, g + 1);
        Assert.Equal((byte)b, color.B);
        Assert.Equal((byte)a, color.A);
    }

    [Fact]
    public void Currentcolor_and_the_initial_border_color_follow_color()
    {
        var style = StyledDocument.Declarations("color: rgb(1, 2, 3); border-top: 1px solid; border-left: 1px solid currentcolor; background-color: currentcolor");

        var expected = new Color(1, 2, 3, 255);
        Assert.Equal(expected, style.BorderTopColor);
        Assert.Equal(expected, style.BorderLeftColor);
        Assert.Equal(expected, style.BackgroundColor);
        Assert.Equal(expected, style.TextDecorationColor);
    }

    [Fact]
    public void Border_width_is_zero_without_a_style_and_medium_by_default()
    {
        var style = StyledDocument.Declarations("border-top-width: 4px; border-right-style: solid; border-bottom: thick dashed red");

        Assert.Equal(0, style.BorderTopWidth);
        Assert.Equal(3, style.BorderRightWidth);
        Assert.Equal(5, style.BorderBottomWidth);
        Assert.Equal(BorderStyle.Dashed, style.BorderBottomStyle);
        Assert.Equal(new Color(255, 0, 0, 255), style.BorderBottomColor);
    }

    [Fact]
    public void Media_query_for_light_color_scheme()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@media screen and (prefers-color-scheme: light) { p { color: red } } @media print { p { color: blue } }");

        Assert.Equal(new Color(255, 0, 0, 255), StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Box_and_text_properties()
    {
        var style = StyledDocument.Declarations(
            "display: inline-block; box-sizing: border-box; height: 10px; min-height: 5px; max-height: none; border-radius: 4px 50%;" +
            "font-family: Arial, sans-serif; font-weight: 300; font-style: italic; line-height: 1.2; text-align: right;" +
            "text-decoration: underline line-through wavy; text-transform: capitalize; white-space: pre-wrap; vertical-align: -2px;" +
            "overflow: hidden; visibility: hidden; opacity: 0.25; position: relative; top: 1px; left: 10%;" +
            "list-style-type: upper-roman; list-style-position: inside; background-image: url(img/bg.png)");

        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.FlowRoot, false), style.Display);
        Assert.Equal(BoxSizing.BorderBox, style.BoxSizing);
        Assert.Equal(new LengthPercentageAuto(10, LengthKind.Length), style.Height);
        Assert.Equal(new LengthPercentageAuto(5, LengthKind.Length), style.MinHeight);
        Assert.Equal(LengthKind.None, style.MaxHeight.Kind);
        Assert.Equal(new LengthPercentage(4, false), style.BorderTopLeftRadius.Horizontal);
        Assert.Equal(new LengthPercentage(50, true), style.BorderTopRightRadius.Horizontal);
        Assert.Equal(["Arial", "sans-serif"], style.FontFamily);
        Assert.Equal(300, style.FontWeight);
        Assert.Equal(FontStyle.Italic, style.FontStyle);
        Assert.Equal(new LineHeight(LineHeightKind.Number, 1.2f), style.LineHeight);
        Assert.Equal(TextAlign.Right, style.TextAlign);
        Assert.Equal(TextDecorationLine.Underline | TextDecorationLine.LineThrough, style.TextDecorationLine);
        Assert.Equal(TextDecorationStyle.Wavy, style.TextDecorationStyle);
        Assert.Equal(TextTransform.Capitalize, style.TextTransform);
        Assert.Equal(WhiteSpaceCollapse.Preserve, style.WhiteSpaceCollapse);
        Assert.Equal(TextWrapMode.Wrap, style.TextWrapMode);
        Assert.Equal(new VerticalAlign(VerticalAlignKind.Length, -2), style.VerticalAlign);
        Assert.Equal(Overflow.Hidden, style.OverflowX);
        Assert.Equal(Overflow.Hidden, style.OverflowY);
        Assert.Equal(Visibility.Hidden, style.Visibility);
        Assert.Equal(0.25f, style.Opacity);
        Assert.Equal(Position.Relative, style.Position);
        Assert.Equal(new LengthPercentageAuto(1, LengthKind.Length), style.Top);
        Assert.Equal(new LengthPercentageAuto(10, LengthKind.Percentage), style.Left);
        Assert.Equal(ListStyleType.UpperRoman, style.ListStyleType);
        Assert.Equal(ListStylePosition.Inside, style.ListStylePosition);
        Assert.Equal("https://example.test/img/bg.png", Assert.IsType<UrlImage>(Assert.Single(style.BackgroundLayers).Image).Url.Href);
    }

    [Fact]
    public void Flex_properties()
    {
        var style = StyledDocument.Declarations(
            "display: inline-flex; flex-flow: column-reverse wrap; justify-content: space-around; align-items: baseline;" +
            "align-self: center; align-content: flex-end; flex: 2 3 20%; order: 4; gap: 1em 5%");

        Assert.Equal(new Display(DisplayOutside.Inline, DisplayInside.Flex, false), style.Display);
        Assert.Equal(FlexDirection.ColumnReverse, style.FlexDirection);
        Assert.Equal(FlexWrap.Wrap, style.FlexWrap);
        Assert.Equal(JustifyContent.SpaceAround, style.JustifyContent);
        Assert.Equal(AlignItems.Baseline, style.AlignItems);
        Assert.Equal(AlignSelf.Center, style.AlignSelf);
        Assert.Equal(AlignContent.FlexEnd, style.AlignContent);
        Assert.Equal(2, style.FlexGrow);
        Assert.Equal(3, style.FlexShrink);
        Assert.Equal(new LengthPercentageAuto(20, LengthKind.Percentage), style.FlexBasis);
        Assert.Equal(4, style.Order);
        Assert.Equal(new LengthPercentage(16, false), style.RowGap);
        Assert.Equal(new LengthPercentage(5, true), style.ColumnGap);
    }

    [Fact]
    public void Flex_basis_content_is_kept()
    {
        Assert.Equal(LengthKind.Content, StyledDocument.Declarations("flex-basis: content").FlexBasis.Kind);
        Assert.Equal(LengthKind.Auto, StyledDocument.Declarations("flex-basis: auto").FlexBasis.Kind);
    }

    [Fact]
    public void Table_properties()
    {
        var style = StyledDocument.Declarations(
            "display: table; border-collapse: collapse; border-spacing: 3px 4px; table-layout: fixed; caption-side: bottom; empty-cells: hide");

        Assert.Equal(BorderCollapse.Collapse, style.BorderCollapse);
        Assert.Equal(3, style.BorderSpacingHorizontal);
        Assert.Equal(4, style.BorderSpacingVertical);
        Assert.Equal(TableLayout.Fixed, style.TableLayout);
        Assert.Equal(CaptionSide.Bottom, style.CaptionSide);
        Assert.Equal(EmptyCells.Hide, style.EmptyCells);
    }
}
