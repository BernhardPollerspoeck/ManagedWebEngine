using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp.Tests;

/// <summary>@media print and @page (#1301).</summary>
public sealed class PrintStyleTests
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Green = new(0, 128, 0, 255);
    private static readonly Size A4 = new(793.7f, 1122.5f);
    private static readonly StyleEnvironment Print = StyledDocument.Environment with { MediaType = CssMediaType.Print };

    [Fact]
    public void Print_rules_apply_only_for_print_and_screen_rules_only_for_screen()
    {
        const string Css = "p { color: black } @media screen { p { color: red } } @media print { p { color: green } } @media all { p { background-color: green } }";
        var page = new StyledDocument();
        var p = page.Add("p");

        page.Style(Css, Print);
        Assert.Equal(Green, StyledDocument.Of(p).Color);
        Assert.Equal(Green, StyledDocument.Of(p).BackgroundColor);

        page.Style(Css);
        Assert.Equal(Red, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Not_print_matches_on_screen_only()
    {
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        var media = ((MediaRule)parser.ParseStyleSheet("@media not print {}", default).Rules[0]).Media;

        Assert.True(engine.MatchesMedia(media, StyledDocument.Environment));
        Assert.False(engine.MatchesMedia(media, Print));
    }

    [Fact]
    public void Page_size_and_margins_are_read_in_css_px()
    {
        var (engine, document) = Styled("@page { size: 100mm 50mm; margin: 1in 10mm 2cm 5% }");

        var style = engine.GetPageStyle(document, Print, 0, A4);

        Assert.Equal(100 * 96 / 25.4f, style.Size!.Value.Width, 0.1f);
        Assert.Equal(50 * 96 / 25.4f, style.Size!.Value.Height, 0.1f);
        Assert.Equal(96, style.MarginTop!.Value, 0.1f);
        Assert.Equal(10 * 96 / 25.4f, style.MarginRight!.Value, 0.1f);
        Assert.Equal(2 * 96 / 2.54f, style.MarginBottom!.Value, 0.1f);
        Assert.Equal(0.05f * 100 * 96 / 25.4f, style.MarginLeft!.Value, 0.1f);
    }

    [Theory]
    [InlineData("A5", 559.4f, 793.7f)]
    [InlineData("letter", 816, 1056)]
    [InlineData("A4 landscape", 1122.5f, 793.7f)]
    [InlineData("landscape", 1122.5f, 793.7f)]
    [InlineData("legal portrait", 816, 1344)]
    public void Page_size_keywords(string value, float width, float height)
    {
        var (engine, document) = Styled("@page { size: " + value + " }");

        var size = engine.GetPageStyle(document, Print, 0, A4).Size!.Value;

        Assert.Equal(width, size.Width, 0.5f);
        Assert.Equal(height, size.Height, 0.5f);
    }

    [Fact]
    public void Without_page_rules_nothing_is_set()
    {
        var (engine, document) = Styled("p { color: red } @page { size: frob }");

        Assert.Equal(PageStyle.None, engine.GetPageStyle(document, Print, 0, A4));
    }

    [Fact]
    public void First_left_and_right_pages_take_their_own_margins()
    {
        var (engine, document) = Styled(
            "@page :first { margin-top: 30px } @page { margin: 10px } @page :left { margin-left: 40px } @page :right { margin-left: 20px }");

        var first = engine.GetPageStyle(document, Print, 0, A4);
        var left = engine.GetPageStyle(document, Print, 1, A4);
        var right = engine.GetPageStyle(document, Print, 2, A4);

        Assert.Equal((30f, 20f), (first.MarginTop!.Value, first.MarginLeft!.Value));
        Assert.Equal((10f, 40f), (left.MarginTop!.Value, left.MarginLeft!.Value));
        Assert.Equal((10f, 20f), (right.MarginTop!.Value, right.MarginLeft!.Value));
        Assert.Equal(10f, right.MarginBottom!.Value);
    }

    [Fact]
    public void Page_rules_inside_media_rules_follow_the_media()
    {
        var (engine, document) = Styled("@media print { @page { margin: 12px } } @media screen { @page { margin: 99px } }");

        Assert.Equal(12f, engine.GetPageStyle(document, Print, 0, A4).MarginTop);
        Assert.Equal(99f, engine.GetPageStyle(document, StyledDocument.Environment, 0, A4).MarginTop);
    }

    [Fact]
    public void Page_rules_leave_the_rest_of_the_sheet_alone()
    {
        var page = new StyledDocument();
        var p = page.Add("p");
        page.Style("@page :first { margin: 1cm; @top-center { content: 'x' } } p { color: green }");

        Assert.Equal(Green, StyledDocument.Of(p).Color);
    }

    [Fact]
    public void Margin_boxes_get_their_content_counters_font_colour_and_alignment_and_later_rules_win()
    {
        var (engine, document) = Styled("""
            @page {
              margin: 2cm;
              @top-left { content: "Gazette"; color: green; font-size: 10pt; font-weight: bold }
              @bottom-right { content: "Page " counter(page) " of " counter(pages); text-align: left; vertical-align: top }
              @bottom-center { content: none }
              @top-middle { content: "unknown box" }
            }
            @page :first { @top-left { content: "First" } }
            html { text-align: center }
            """);

        var first = engine.GetPageStyle(document, Print, 0, A4);
        var second = engine.GetPageStyle(document, Print, 1, A4);

        Assert.Equal(2 * 96 / 2.54f, first.MarginTop!.Value, 0.1f);
        Assert.Equal([PageMarginBoxName.TopLeft, PageMarginBoxName.BottomRight], second.MarginBoxes.Select(box => box.Name));
        var topLeft = second.MarginBoxes[0].Style;
        Assert.Equal([new ContentString("Gazette")], topLeft.Content!);
        Assert.Equal(Green, topLeft.Color);
        Assert.Equal(10 * 96 / 72f, topLeft.FontSize, 0.1f);
        Assert.Equal(700, topLeft.FontWeight);
        // The box's own default alignment (Paged Media 3, §5.3), not the root's text-align.
        Assert.Equal(TextAlign.Left, topLeft.TextAlign);
        Assert.Equal(VerticalAlignKind.Middle, topLeft.VerticalAlign.Kind);
        var bottomRight = second.MarginBoxes[1].Style;
        Assert.Equal(4, bottomRight.Content!.Count);
        Assert.Equal(new CounterContent("page", null, ListStyleType.Decimal), bottomRight.Content[1]);
        Assert.Equal(new CounterContent("pages", null, ListStyleType.Decimal), bottomRight.Content[3]);
        Assert.Equal(TextAlign.Left, bottomRight.TextAlign);
        Assert.Equal(VerticalAlignKind.Top, bottomRight.VerticalAlign.Kind);
        Assert.Equal([new ContentString("First")], first.MarginBoxes[0].Style.Content!);
    }

    private static (AngleSharpStyleEngine Engine, Dom.Document Document) Styled(string css)
    {
        var page = new StyledDocument();
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        engine.SetStyleSheets(page.Document, [parser.ParseStyleSheet(css, new CssParseOptions(page.Document.Url, CssOrigin.Author))]);
        engine.UpdateStyles(page.Document, Print);
        return (engine, page.Document);
    }
}
