using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

public sealed class PresentationalHintsTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);
    private static readonly Color Green = new(0, 128, 0, 255);

    [Theory]
    [InlineData("red", 255, 0, 0)]
    [InlineData("  Navy ", 0, 0, 128)]
    [InlineData("#f0a", 255, 0, 170)]
    [InlineData("#ff8800", 255, 136, 0)]
    [InlineData("ff8800", 255, 136, 0)]
    [InlineData("chucknorris", 192, 0, 0)]
    [InlineData("ninjaturtle", 0, 160, 0)]
    [InlineData("crap", 192, 160, 0)]
    [InlineData("#1234567890ab", 18, 86, 144)]
    [InlineData("#abc0", 171, 192, 0)]
    [InlineData("#0000000ff0000000ff", 0, 255, 0)]
    public void Legacy_colour_parsing(string value, int r, int g, int b)
    {
        Assert.Equal(new Color((byte)r, (byte)g, (byte)b, 255), PresentationalHints.ParseLegacyColor(value, new AngleSharpCssParser()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("transparent")]
    public void Legacy_colour_errors(string value)
    {
        Assert.Null(PresentationalHints.ParseLegacyColor(value, new AngleSharpCssParser()));
    }

    [Fact]
    public void Bgcolor_on_body_table_rows_and_cells()
    {
        var page = new StyledDocument();
        page.Body.SetAttribute("bgcolor", "chucknorris");
        var table = page.Add("table", ("bgcolor", "#00f"));
        var tbody = page.Add(table, "tbody");
        var tr = page.Add(tbody, "tr", ("bgcolor", "green"));
        var td = page.Add(tr, "td", ("bgcolor", "red"));
        var th = page.Add(tr, "th", ("bgcolor", "ff0000"));
        page.Style();

        Assert.Equal(new Color(192, 0, 0, 255), StyledDocument.Of(page.Body).BackgroundColor);
        Assert.Equal(Blue, StyledDocument.Of(table).BackgroundColor);
        Assert.Equal(Green, StyledDocument.Of(tr).BackgroundColor);
        Assert.Equal(Red, StyledDocument.Of(td).BackgroundColor);
        Assert.Equal(Red, StyledDocument.Of(th).BackgroundColor);
    }

    [Fact]
    public void Body_text_and_link_colours()
    {
        var page = new StyledDocument();
        page.Body.SetAttribute("text", "blue");
        page.Body.SetAttribute("link", "red");
        var p = page.Add("p");
        var link = page.Add(p, "a", ("href", "https://example.test/"));
        var anchor = page.Add(p, "a");
        page.Style();

        Assert.Equal(Blue, StyledDocument.Of(p).Color);
        Assert.Equal(Red, StyledDocument.Of(link).Color);
        Assert.Equal(Blue, StyledDocument.Of(anchor).Color);
    }

    [Fact]
    public void Body_margins_and_background()
    {
        var page = new StyledDocument();
        page.Body.SetAttribute("marginheight", "4");
        page.Body.SetAttribute("topmargin", "20");
        page.Body.SetAttribute("leftmargin", "10");
        page.Body.SetAttribute("background", "tile.png");
        page.Style();

        var body = StyledDocument.Of(page.Body);
        Assert.Equal(new LengthPercentageAuto(4, LengthKind.Length), body.MarginTop);
        Assert.Equal(new LengthPercentageAuto(4, LengthKind.Length), body.MarginBottom);
        Assert.Equal(new LengthPercentageAuto(10, LengthKind.Length), body.MarginLeft);
        Assert.Equal(new LengthPercentageAuto(8, LengthKind.Length), body.MarginRight);
        Assert.Equal("https://example.test/tile.png", (body.BackgroundLayers[0].Image as UrlImage)?.Url.ToString());
    }

    [Theory]
    [InlineData("div", "center", TextAlign.Center)]
    [InlineData("div", "middle", TextAlign.Center)]
    [InlineData("div", "RIGHT", TextAlign.Right)]
    [InlineData("p", "justify", TextAlign.Justify)]
    [InlineData("h1", "right", TextAlign.Right)]
    [InlineData("h6", "center", TextAlign.Center)]
    [InlineData("p", "middle", TextAlign.Start)]
    [InlineData("div", "bogus", TextAlign.Start)]
    public void Align_on_blocks(string element, string align, TextAlign expected)
    {
        var page = new StyledDocument();
        var block = page.Add(element, ("align", align));
        page.Style();

        Assert.Equal(expected, StyledDocument.Of(block).TextAlign);
    }

    [Fact]
    public void Center_element_centres_text()
    {
        var page = new StyledDocument();
        var center = page.Add("center");
        var p = page.Add(center, "p");
        page.Style();

        Assert.Equal(TextAlign.Center, StyledDocument.Of(p).TextAlign);
    }

    [Fact]
    public void Table_align_floats_or_centres()
    {
        var page = new StyledDocument();
        var left = page.Add("table", ("align", "left"));
        var right = page.Add("table", ("align", "Right"));
        var center = page.Add("table", ("align", "center"));
        page.Style();

        Assert.Equal(Float.Left, StyledDocument.Of(left).Float);
        Assert.Equal(Float.Right, StyledDocument.Of(right).Float);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(center).MarginLeft.Kind);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(center).MarginRight.Kind);
    }

    [Fact]
    public void Cell_and_row_alignment_valign_and_nowrap()
    {
        var page = new StyledDocument();
        var table = page.Add("table");
        var tbody = page.Add(table, "tbody", ("valign", "top"));
        var tr = page.Add(tbody, "tr", ("align", "right"));
        var inherits = page.Add(tr, "td");
        var td = page.Add(tr, "td", ("align", "center"), ("valign", "bottom"), ("nowrap", ""));
        var th = page.Add(tr, "th", ("align", "left"), ("nowrap", ""), ("width", "50"));
        var caption = page.Add(table, "caption", ("align", "bottom"));
        page.Style();

        Assert.Equal(TextAlign.Right, StyledDocument.Of(inherits).TextAlign);
        Assert.Equal(VerticalAlignKind.Top, StyledDocument.Of(inherits).VerticalAlign.Kind);
        Assert.Equal(TextAlign.Center, StyledDocument.Of(td).TextAlign);
        Assert.Equal(VerticalAlignKind.Bottom, StyledDocument.Of(td).VerticalAlign.Kind);
        Assert.Equal(TextWrapMode.NoWrap, StyledDocument.Of(td).TextWrapMode);
        Assert.Equal(TextAlign.Left, StyledDocument.Of(th).TextAlign);
        Assert.Equal(TextWrapMode.Wrap, StyledDocument.Of(th).TextWrapMode);
        Assert.Equal(CaptionSide.Bottom, StyledDocument.Of(caption).CaptionSide);
    }

    [Fact]
    public void Table_border_cellspacing_cellpadding()
    {
        var page = new StyledDocument();
        var table = page.Add("table", ("border", "3"), ("cellspacing", "0"), ("cellpadding", "6"));
        var tbody = page.Add(table, "tbody");
        var tr = page.Add(tbody, "tr");
        var td = page.Add(tr, "td");
        var plain = page.Add("table", ("border", "0"));
        var plainCell = page.Add(page.Add(page.Add(plain, "tbody"), "tr"), "td");
        page.Style();

        var tableStyle = StyledDocument.Of(table);
        Assert.Equal(3, tableStyle.BorderTopWidth);
        Assert.Equal(BorderStyle.Outset, tableStyle.BorderLeftStyle);
        Assert.Equal(0, tableStyle.BorderSpacingHorizontal);
        var cell = StyledDocument.Of(td);
        Assert.Equal(1, cell.BorderBottomWidth);
        Assert.Equal(BorderStyle.Inset, cell.BorderBottomStyle);
        Assert.Equal(new LengthPercentage(6, false), cell.PaddingLeft);
        Assert.Equal(new LengthPercentage(6, false), cell.PaddingTop);

        Assert.Equal(0, StyledDocument.Of(plain).BorderTopWidth);
        Assert.Equal(0, StyledDocument.Of(plainCell).BorderTopWidth);
        Assert.Equal(new LengthPercentage(1, false), StyledDocument.Of(plainCell).PaddingLeft);
    }

    [Fact]
    public void Border_attribute_without_a_number_is_one_pixel()
    {
        var page = new StyledDocument();
        var table = page.Add("table", ("border", ""));
        page.Style();

        Assert.Equal(1, StyledDocument.Of(table).BorderTopWidth);
    }

    [Fact]
    public void Width_and_height_on_tables_cells_and_columns()
    {
        var page = new StyledDocument();
        var table = page.Add("table", ("width", "80%"), ("height", "200"));
        var col = page.Add(page.Add(table, "colgroup"), "col", ("width", "120"));
        var tr = page.Add(page.Add(table, "tbody"), "tr");
        var td = page.Add(tr, "td", ("width", "33.5%"), ("height", "40px"));
        var zero = page.Add(tr, "td", ("width", "0"));
        page.Style();

        Assert.Equal(new LengthPercentageAuto(80, LengthKind.Percentage), StyledDocument.Of(table).Width);
        Assert.Equal(new LengthPercentageAuto(200, LengthKind.Length), StyledDocument.Of(table).Height);
        Assert.Equal(new LengthPercentageAuto(120, LengthKind.Length), StyledDocument.Of(col).Width);
        Assert.Equal(new LengthPercentageAuto(33.5f, LengthKind.Percentage), StyledDocument.Of(td).Width);
        Assert.Equal(new LengthPercentageAuto(40, LengthKind.Length), StyledDocument.Of(td).Height);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(zero).Width.Kind);
    }

    [Fact]
    public void Width_and_height_on_iframes_map_to_the_dimension_properties_below_author_styles()
    {
        var page = new StyledDocument();
        var embed = page.Add("iframe", ("width", "560"), ("height", "315"));
        var percent = page.Add("iframe", ("width", "50%"), ("height", "0"));
        var styled = page.Add("iframe", ("width", "560"), ("id", "s"));
        page.Style("#s { width: 100px }");

        Assert.Equal(new LengthPercentageAuto(560, LengthKind.Length), StyledDocument.Of(embed).Width);
        Assert.Equal(new LengthPercentageAuto(315, LengthKind.Length), StyledDocument.Of(embed).Height);
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Percentage), StyledDocument.Of(percent).Width);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), StyledDocument.Of(percent).Height);
        Assert.Equal(new LengthPercentageAuto(100, LengthKind.Length), StyledDocument.Of(styled).Width);
    }

    [Fact]
    public void Width_and_height_on_embedded_content_map_to_the_dimension_properties_and_the_aspect_ratio()
    {
        var page = new StyledDocument();
        var img = page.Add("img", ("width", "512"), ("height", "512"));
        var percent = page.Add("img", ("width", "50%"), ("height", "100"));
        var widthOnly = page.Add("img", ("width", "40"));
        var zero = page.Add("img", ("width", "0"), ("height", "10"));
        var video = page.Add("video", ("width", "320"), ("height", "180"));
        var input = page.Add("input", ("type", "IMAGE"), ("width", "30"), ("height", "20"));
        var text = page.Add("input", ("width", "30"), ("height", "20"));
        var embed = page.Add("embed", ("width", "200"), ("height", "100"));
        var obj = page.Add("object", ("width", "25%"), ("height", "60"));
        var canvas = page.Add("canvas", ("width", "120"), ("height", "40"));
        page.Style();

        Assert.Equal(new LengthPercentageAuto(512, LengthKind.Length), StyledDocument.Of(img).Width);
        Assert.Equal(new LengthPercentageAuto(512, LengthKind.Length), StyledDocument.Of(img).Height);
        Assert.Equal(new AspectRatio(1, true), StyledDocument.Of(img).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Percentage), StyledDocument.Of(percent).Width);
        Assert.Equal(new LengthPercentageAuto(100, LengthKind.Length), StyledDocument.Of(percent).Height);
        Assert.Equal(default, StyledDocument.Of(percent).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(40, LengthKind.Length), StyledDocument.Of(widthOnly).Width);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(widthOnly).Height.Kind);
        Assert.Equal(default, StyledDocument.Of(widthOnly).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), StyledDocument.Of(zero).Width);
        Assert.Equal(default, StyledDocument.Of(zero).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(320, LengthKind.Length), StyledDocument.Of(video).Width);
        Assert.Equal(new AspectRatio(320f / 180f, true), StyledDocument.Of(video).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(30, LengthKind.Length), StyledDocument.Of(input).Width);
        Assert.Equal(new AspectRatio(1.5f, true), StyledDocument.Of(input).AspectRatio);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(text).Width.Kind);
        Assert.Equal(new LengthPercentageAuto(200, LengthKind.Length), StyledDocument.Of(embed).Width);
        Assert.Equal(new LengthPercentageAuto(100, LengthKind.Length), StyledDocument.Of(embed).Height);
        Assert.Equal(default, StyledDocument.Of(embed).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(25, LengthKind.Percentage), StyledDocument.Of(obj).Width);
        Assert.Equal(new LengthPercentageAuto(60, LengthKind.Length), StyledDocument.Of(obj).Height);
        // A canvas's attributes are its bitmap size, its natural size, not a hint.
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(canvas).Width.Kind);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(canvas).Height.Kind);
    }

    [Fact]
    public void An_authors_height_auto_wins_over_the_height_attribute_of_an_img()
    {
        var page = new StyledDocument();
        var sheet = page.Add("img", ("width", "512"), ("height", "512"), ("class", "qr"));
        var inline = page.Add("img", ("width", "512"), ("height", "512"), ("style", "width: 176px; height: auto"));
        var ratio = page.Add("img", ("width", "512"), ("height", "512"), ("class", "square"));
        page.Style("img { max-width: 100%; height: auto } .qr { width: 100%; max-width: 11rem } .square { aspect-ratio: 2 }");

        Assert.Equal(new LengthPercentageAuto(100, LengthKind.Percentage), StyledDocument.Of(sheet).Width);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(sheet).Height.Kind);
        Assert.Equal(new AspectRatio(1, true), StyledDocument.Of(sheet).AspectRatio);
        Assert.Equal(new LengthPercentageAuto(176, LengthKind.Length), StyledDocument.Of(inline).Width);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(inline).Height.Kind);
        Assert.Equal(new AspectRatio(2, false), StyledDocument.Of(ratio).AspectRatio);
    }

    [Fact]
    public void Width_and_height_of_an_outer_svg_are_presentation_attributes_below_author_styles()
    {
        var page = new StyledDocument();
        var svg = page.Document.CreateElementNS(Namespaces.Svg, "svg");
        svg.SetAttribute("width", "24");
        svg.SetAttribute("height", "24");
        svg.SetAttribute("style", "width: 48px");
        page.Body.AppendChild(svg);
        var inner = page.Document.CreateElementNS(Namespaces.Svg, "svg");
        inner.SetAttribute("width", "10");
        svg.AppendChild(inner);
        var units = page.Document.CreateElementNS(Namespaces.Svg, "svg");
        units.SetAttribute("width", "2em");
        units.SetAttribute("height", "50%");
        page.Body.AppendChild(units);
        page.Style();

        Assert.Equal(new LengthPercentageAuto(48, LengthKind.Length), StyledDocument.Of(svg).Width);
        Assert.Equal(new LengthPercentageAuto(24, LengthKind.Length), StyledDocument.Of(svg).Height);
        Assert.Equal(LengthKind.Auto, StyledDocument.Of(inner).Width.Kind);
        Assert.Equal(new LengthPercentageAuto(32, LengthKind.Length), StyledDocument.Of(units).Width);
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Percentage), StyledDocument.Of(units).Height);
    }

    [Theory]
    [InlineData("1", 12)]
    [InlineData("2", 14.222222f)]
    [InlineData("3", 16)]
    [InlineData("+1", 19.2f)]
    [InlineData("-1", 14.222222f)]
    [InlineData("5", 24)]
    [InlineData("6", 32)]
    [InlineData("7", 48)]
    [InlineData("+10", 48)]
    [InlineData("0", 12)]
    public void Font_size(string size, float px)
    {
        var page = new StyledDocument();
        var font = page.Add("font", ("size", size));
        page.Style();

        Assert.Equal(px, StyledDocument.Of(font).FontSize, 3);
    }

    [Fact]
    public void Font_face_and_colour()
    {
        var page = new StyledDocument();
        var font = page.Add("font", ("face", "Verdana, Arial Black, sans-serif"), ("color", "#008000"));
        var invalidSize = page.Add("font", ("size", "big"));
        page.Style();

        Assert.Equal(Green, StyledDocument.Of(font).Color);
        Assert.Equal(["verdana", "arial black", "sans-serif"], StyledDocument.Of(font).FontFamily.Select(f => f.ToLowerInvariant()));
        Assert.Equal(16, StyledDocument.Of(invalidSize).FontSize);
    }

    [Fact]
    public void Hr_size_noshade_width_align()
    {
        var page = new StyledDocument();
        var thick = page.Add("hr", ("size", "6"), ("width", "50%"), ("align", "left"));
        var thin = page.Add("hr", ("size", "1"));
        var solid = page.Add("hr", ("noshade", ""), ("size", "4"), ("align", "right"));
        page.Style();

        var thickStyle = StyledDocument.Of(thick);
        Assert.Equal(new LengthPercentageAuto(4, LengthKind.Length), thickStyle.Height);
        Assert.Equal(new LengthPercentageAuto(50, LengthKind.Percentage), thickStyle.Width);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), thickStyle.MarginLeft);
        Assert.Equal(LengthKind.Auto, thickStyle.MarginRight.Kind);
        Assert.Equal(BorderStyle.Inset, thickStyle.BorderTopStyle);
        Assert.Equal(0, StyledDocument.Of(thin).BorderBottomWidth);
        Assert.Equal(1, StyledDocument.Of(thin).BorderTopWidth);
        var solidStyle = StyledDocument.Of(solid);
        Assert.Equal(BorderStyle.Solid, solidStyle.BorderTopStyle);
        Assert.Equal(2, solidStyle.BorderTopWidth);
        Assert.Equal(LengthKind.Auto, solidStyle.MarginLeft.Kind);
        Assert.Equal(new LengthPercentageAuto(0, LengthKind.Length), solidStyle.MarginRight);
    }

    [Fact]
    public void Img_align_border_hspace_vspace()
    {
        var page = new StyledDocument();
        var floated = page.Add("img", ("align", "right"), ("border", "2"), ("hspace", "10"), ("vspace", "5"));
        var middle = page.Add("img", ("align", "absmiddle"));
        page.Style();

        var style = StyledDocument.Of(floated);
        Assert.Equal(Float.Right, style.Float);
        Assert.Equal(2, style.BorderLeftWidth);
        Assert.Equal(BorderStyle.Solid, style.BorderLeftStyle);
        Assert.Equal(new LengthPercentageAuto(10, LengthKind.Length), style.MarginLeft);
        Assert.Equal(new LengthPercentageAuto(10, LengthKind.Length), style.MarginRight);
        Assert.Equal(new LengthPercentageAuto(5, LengthKind.Length), style.MarginTop);
        Assert.Equal(VerticalAlignKind.Middle, StyledDocument.Of(middle).VerticalAlign.Kind);
    }

    [Theory]
    [InlineData("ol", "a", ListStyleType.LowerAlpha)]
    [InlineData("ol", "A", ListStyleType.UpperAlpha)]
    [InlineData("ol", "i", ListStyleType.LowerRoman)]
    [InlineData("ol", "I", ListStyleType.UpperRoman)]
    [InlineData("ol", "1", ListStyleType.Decimal)]
    [InlineData("ol", "square", ListStyleType.Decimal)]
    [InlineData("ul", "Square", ListStyleType.Square)]
    [InlineData("ul", "circle", ListStyleType.Circle)]
    [InlineData("ul", "none", ListStyleType.None)]
    [InlineData("ul", "a", ListStyleType.Disc)]
    public void List_type(string list, string type, ListStyleType expected)
    {
        var page = new StyledDocument();
        var element = page.Add(list, ("type", type));
        page.Style();

        Assert.Equal(expected, StyledDocument.Of(element).ListStyleType);
    }

    [Fact]
    public void Li_type()
    {
        var page = new StyledDocument();
        var ul = page.Add("ul");
        var roman = page.Add(ul, "li", ("type", "I"));
        var square = page.Add(ul, "li", ("type", "SQUARE"));
        page.Style();

        Assert.Equal(ListStyleType.UpperRoman, StyledDocument.Of(roman).ListStyleType);
        Assert.Equal(ListStyleType.Square, StyledDocument.Of(square).ListStyleType);
    }

    [Fact]
    public void Author_css_overrides_the_hints()
    {
        var page = new StyledDocument();
        var table = page.Add("table", ("bgcolor", "red"), ("width", "500"), ("border", "4"));
        var td = page.Add(page.Add(page.Add(table, "tbody"), "tr"), "td", ("align", "right"));
        var font = page.Add("font", ("color", "red"));
        page.Style("* { background-color: blue } td { text-align: left } font { color: green } table { border-width: 1px }");

        Assert.Equal(Blue, StyledDocument.Of(table).BackgroundColor);
        Assert.Equal(new LengthPercentageAuto(500, LengthKind.Length), StyledDocument.Of(table).Width);
        Assert.Equal(1, StyledDocument.Of(table).BorderTopWidth);
        Assert.Equal(TextAlign.Left, StyledDocument.Of(td).TextAlign);
        Assert.Equal(Green, StyledDocument.Of(font).Color);
    }

    [Fact]
    public void Hints_override_the_user_agent_sheet_and_lose_to_the_style_attribute()
    {
        var page = new StyledDocument();
        var th = page.Add(page.Add(page.Add("table"), "tr"), "th", ("align", "left"));
        var div = page.Add("div", ("align", "right"), ("style", "text-align: center"));
        page.Style();

        Assert.Equal(TextAlign.Left, StyledDocument.Of(th).TextAlign);
        Assert.Equal(TextAlign.Center, StyledDocument.Of(div).TextAlign);
    }
}
