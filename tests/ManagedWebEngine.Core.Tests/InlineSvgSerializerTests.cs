using System.Text;
using ManagedWebEngine.Css;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class InlineSvgSerializerTests
{
    private static readonly Url PageUrl = Url.TryParse("https://example.test/page.html", null, out var url) ? url! : throw new InvalidOperationException();

    [Fact]
    public void Page_css_and_current_color_become_attributes_of_each_element()
    {
        var document = Styled("""
            <style id="css">.icon path { fill: currentColor; stroke-width: 2px } a { color: rgb(255, 0, 0) }</style>
            <a href="#"><svg id="s" class="icon" viewBox="0 0 16 16" width="99"><path d="M0 0h16v16z" fill="blue" stroke="green"/></svg></a>
            """);
        var svg = document.GetElementById("s")!;

        var markup = InlineSvgSerializer.Serialize(svg, 16, 16);

        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"16\" height=\"16\"", markup);
        Assert.Contains("viewBox=\"0 0 16 16\"", markup);
        Assert.DoesNotContain("width=\"99\"", markup);
        var path = markup[markup.IndexOf("<path", StringComparison.Ordinal)..];
        // The author rule wins over the fill attribute; the stroke attribute (a presentation attribute) is kept as computed.
        Assert.Contains("fill=\"#ff0000\"", path);
        Assert.DoesNotContain("fill=\"blue\"", path);
        Assert.Contains("stroke=\"#008000\"", path);
        Assert.Contains("stroke-width=\"2\"", path);
        Assert.Contains("color=\"#ff0000\"", path);
    }

    [Fact]
    public void The_outer_svg_leaves_its_opacity_to_the_box_and_inner_elements_keep_theirs()
    {
        var document = Styled("""
            <style id="css">.icon { opacity: 0.5 } .icon rect { opacity: 0.25 }</style>
            <svg id="s" class="icon" opacity="0.8"><rect width="1" height="1"/></svg>
            """);

        var markup = InlineSvgSerializer.Serialize(document.GetElementById("s")!, 10, 10);

        var root = markup[..markup.IndexOf('>', StringComparison.Ordinal)];
        Assert.Contains(" opacity=\"1\"", root);
        Assert.DoesNotContain("0.5", root);
        Assert.DoesNotContain("0.8", root);
        Assert.Contains(" opacity=\"0.25\"", markup[markup.IndexOf("<rect", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Use_targets_outside_the_svg_are_copied_into_defs()
    {
        var document = Styled("""
            <svg style="display: none">
              <symbol id="a" viewBox="0 0 24 24"><path d="M0 0h24v24z"/></symbol>
              <symbol id="b" viewBox="0 0 24 24"><use href="#c"/></symbol>
              <circle id="c" r="4"/>
            </svg>
            <svg id="icon"><use href="#a"/><use xlink:href="#b"/><use href="#missing"/></svg>
            """);
        var svg = document.GetElementById("icon")!;

        var markup = InlineSvgSerializer.Serialize(svg, 24, 24);

        Assert.Contains("<use xlink:href=\"#a\"", markup);
        Assert.Contains("<use xlink:href=\"#b\"", markup);
        var defs = markup[markup.IndexOf("<defs>", StringComparison.Ordinal)..];
        Assert.Contains("<symbol id=\"a\" viewBox=\"0 0 24 24\"><path d=\"M0 0h24v24z\"></path></symbol>", defs);
        Assert.Contains("<symbol id=\"b\"", defs);
        // A target's own references are followed; copied elements keep only their own attributes.
        Assert.Contains("<circle id=\"c\" r=\"4\"></circle>", defs);
        Assert.EndsWith("</defs></svg>", markup);
    }

    [Fact]
    public void Style_elements_are_kept_and_scripts_dropped()
    {
        var document = Styled("""<svg id="s"><style>rect > x { fill: red }</style><script>alert(1)</script><rect width="1" height="1"/></svg>""");

        var markup = InlineSvgSerializer.Serialize(document.GetElementById("s")!, 10, 10);

        Assert.Contains("<style>rect &gt; x { fill: red }</style>", markup);
        Assert.DoesNotContain("script", markup);
    }

    private static Document Styled(string body)
    {
        var html = "<!DOCTYPE html><html><head></head><body>" + body + "</body></html>";
        var document = new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(html), new HtmlParseOptions(PageUrl)).Document;
        var parser = new AngleSharpCssParser();
        var engine = new AngleSharpStyleEngine(parser);
        // The page's style sheet is the HTML <style id=css>, if any.
        var css = document.GetElementById("css")?.TextContent ?? string.Empty;
        engine.SetStyleSheets(document, [parser.ParseStyleSheet(css, new CssParseOptions(PageUrl, CssOrigin.Author))]);
        engine.UpdateStyles(document, new StyleEnvironment(new Size(800, 600), 1));
        return document;
    }
}
