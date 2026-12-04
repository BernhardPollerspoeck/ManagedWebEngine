using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Html.AngleSharp.Tests;

public sealed class AngleSharpHtmlParserTests
{
    private static Document Parse(string markup)
    {
        Url.TryParse("https://example.test/", null, out var url);
        return new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(markup), new HtmlParseOptions(url!) { TransportEncoding = "utf-8" }).Document;
    }

    private static List<Node> Children(Node parent)
    {
        var children = new List<Node>();
        foreach (var child in parent.ChildNodes)
        {
            children.Add(child);
        }

        return children;
    }

    private static string Names(Node parent) =>
        string.Join(",", Children(parent).Select(n => n is Element e ? e.LocalName : n.NodeName));

    [Fact]
    public void Custom_element_names_and_is_values_make_undefined_elements()
    {
        var document = Parse("<!DOCTYPE html><body><x-item></x-item><button is=\"fancy-button\"></button><p></p></body>");
        var body = document.Body!;
        var (item, button, p) = ((Element)body.FirstChild!, (Element)body.FirstChild!.NextSibling!, (Element)body.LastChild!);

        Assert.Equal(CustomElementState.Undefined, item.CustomElementState);
        Assert.Equal(CustomElementState.Undefined, button.CustomElementState);
        Assert.Equal("fancy-button", button.IsValue);
        Assert.Equal(CustomElementState.Uncustomized, p.CustomElementState);
        Assert.Null(p.IsValue);
    }

    [Fact]
    public void Typical_document_keeps_doctype_comments_attributes_and_text()
    {
        var document = Parse("""
            <!DOCTYPE html>
            <!-- top -->
            <html lang="de">
            <head><meta charset="utf-8"><title>Seite</title><link rel=stylesheet href=a.css></head>
            <body class="main dark" id=start><h1>Titel</h1><p>Hallo <a href="/x">Welt</a>!</p></body>
            </html>
            """);

        Assert.Equal("#document:html,#comment,html", "#document:" + Names(document));
        Assert.Equal(" top ", ((Comment)Children(document)[1]).Data);
        Assert.Equal("de", document.DocumentElement!.GetAttribute("lang"));
        Assert.Equal("meta,title,link", string.Join(",", Children(document.Head!).OfType<Element>().Select(e => e.LocalName)));
        Assert.Equal("Seite", document.Title);
        var body = document.Body!;
        Assert.Same(body, document.GetElementById("start"));
        Assert.True(body.ClassList.Contains("dark"));
        Assert.Equal("TitelHallo Welt!", body.TextContent?.Trim());
        Assert.Equal(DocumentMode.NoQuirks, document.Mode);
    }

    [Fact]
    public void Unclosed_tags_are_closed_by_the_tree_builder()
    {
        var body = Parse("<!DOCTYPE html><ul><li>one<li>two</ul><p>a<p>b").Body!;

        Assert.Equal("ul,p,p", Names(body));
        Assert.Equal("li,li", Names(body.FirstElementChild!));
    }

    [Fact]
    public void Misnested_formatting_is_repaired_by_the_adoption_agency()
    {
        // <b>1<p>2</b>3</p> becomes <b>1</b><p><b>2</b>3</p>.
        var body = Parse("<!DOCTYPE html><b>1<p>2</b>3</p>").Body!;

        Assert.Equal("b,p", Names(body));
        var p = (Element)Children(body)[1];
        Assert.Equal("b,#text", Names(p));
        Assert.Equal("2", p.FirstElementChild!.TextContent);
    }

    [Fact]
    public void Table_content_outside_cells_is_foster_parented()
    {
        var body = Parse("<!DOCTYPE html><table>x<tr><td>c</table>").Body!;

        Assert.Equal("#text,table", Names(body));
        Assert.Equal("x", body.FirstChild!.TextContent);
    }

    [Fact]
    public void Template_content_is_copied_into_the_content_fragment_with_nested_templates()
    {
        var head = Parse("<!DOCTYPE html><template id=t><td>cell</td><template><b>in</b></template></template>").Head!;

        var template = Assert.IsType<TemplateElement>(head.FirstElementChild);
        Assert.Equal("t", template.GetAttribute("id"));
        Assert.Equal("td,template", Names(template.Content));
        var inner = Assert.IsType<TemplateElement>(Children(template.Content)[1]);
        Assert.Equal("b", Names(inner.Content));
        Assert.NotSame(head.NodeDocument, template.Content.NodeDocument);
    }

    [Fact]
    public void Svg_content_keeps_namespaces_case_and_namespaced_attributes()
    {
        var body = Parse("""<!DOCTYPE html><svg xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 10 10"><linearGradient/><use xlink:href="#g" xml:lang="en"/><foreignObject><p>html</p></foreignObject></svg>""").Body!;

        var svg = body.FirstElementChild!;
        Assert.Equal(Namespaces.Svg, svg.NamespaceUri);
        Assert.Equal("svg", svg.TagName);
        Assert.Equal("http://www.w3.org/1999/xlink", svg.GetAttributeNS(Namespaces.Xmlns, "xlink"));
        Assert.Equal("linearGradient,use,foreignObject", Names(svg));
        var use = (Element)Children(svg)[1];
        Assert.Equal("#g", use.GetAttributeNS(Namespaces.XLink, "href"));
        Assert.Equal("en", use.GetAttributeNS(Namespaces.Xml, "lang"));
        var p = ((Element)Children(svg)[2]).FirstElementChild!;
        Assert.Equal(Namespaces.Html, p.NamespaceUri);
    }

    [Fact]
    public void Odd_names_from_the_tokenizer_never_throw()
    {
        var body = Parse("<!DOCTYPE html><a:b c:d=1 =x>t</a:b><svg><x:y/></svg>").Body!;

        var element = body.FirstElementChild!;
        Assert.Equal("a:b", element.LocalName);
        Assert.Equal("1", element.GetAttribute("c:d"));
    }

    [Theory]
    [InlineData((int)global::AngleSharp.Html.Parser.HtmlParseError.EOF, "eof")]
    [InlineData((int)global::AngleSharp.Html.Parser.HtmlParseError.TagClosedWrong, "tag-closed-wrong")]
    public void Error_codes_are_angle_sharp_names_in_kebab_case(int code, string expected)
    {
        Assert.Equal(expected, AngleSharpHtmlParser.ErrorCode(code));
    }
}
