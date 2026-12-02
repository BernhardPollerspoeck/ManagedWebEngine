using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Html;

/// <summary>The contract of <see cref="IHtmlParser"/> (design section 4.2).</summary>
public abstract class HtmlParserContract
{
    protected abstract IHtmlParser CreateParser();

    private static HtmlParseOptions Options(string? transportEncoding = null)
    {
        Url.TryParse("https://example.test/page.html", null, out var url);
        return new HtmlParseOptions(url!) { TransportEncoding = transportEncoding };
    }

    private HtmlParseResult Parse(byte[] bytes, string? transportEncoding = null) =>
        CreateParser().ParseDocument(bytes, Options(transportEncoding));

    private HtmlParseResult Parse(string markup) => Parse(Encoding.ASCII.GetBytes(markup));

    [Fact]
    public void Parses_minimal_document_into_html_head_body()
    {
        var document = Parse("<!DOCTYPE html><title>T</title><p>Hello").Document;

        Assert.Equal("html", document.Doctype?.Name);
        Assert.Equal("html", document.DocumentElement?.LocalName);
        Assert.Equal(Namespaces.Html, document.DocumentElement?.NamespaceUri);
        Assert.NotNull(document.Head);
        Assert.Equal("T", document.Title);
        Assert.Equal("P", document.Body?.FirstElementChild?.TagName);
        Assert.Equal("Hello", document.Body?.TextContent);
    }

    [Fact]
    public void Elements_know_the_source_line_of_their_start_tag()
    {
        var document = Parse("<!DOCTYPE html>\n<html><head>\n<title>T</title>\n\n<style>p { color: red }</style>\n</head><body><p>x").Document;

        var style = document.Head!.FirstElementChild!.NextElementSibling!;
        Assert.Equal("style", style.LocalName);
        Assert.Equal(5, style.SourceLine);
        Assert.Equal(6, document.Body!.FirstElementChild!.SourceLine);
        Assert.Equal(0, document.CreateElement("p").SourceLine);
    }

    [Fact]
    public void Document_has_the_url_of_the_options()
    {
        var document = Parse("<p>x").Document;

        Assert.Equal("https://example.test/page.html", document.Url.Href);
    }

    [Fact]
    public void Utf8_bom_wins_over_transport_encoding()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<p>ä")];

        var result = Parse(bytes, "iso-8859-1");

        Assert.Equal("UTF-8", result.Encoding);
        Assert.Equal(EncodingConfidence.Certain, result.Confidence);
        Assert.Equal("ä", result.Document.Body?.TextContent);
    }

    [Fact]
    public void Transport_encoding_wins_over_meta_charset()
    {
        var bytes = Encoding.UTF8.GetBytes("<meta charset=windows-1252><p>ä");

        var result = Parse(bytes, "utf-8");

        Assert.Equal("UTF-8", result.Encoding);
        Assert.Equal(EncodingConfidence.Certain, result.Confidence);
        Assert.Equal("ä", result.Document.Body?.TextContent);
    }

    [Fact]
    public void Meta_charset_is_used_without_bom_and_transport_encoding()
    {
        var bytes = Encoding.UTF8.GetBytes("<meta charset=\"utf-8\"><p>ä");

        var result = Parse(bytes);

        Assert.Equal("UTF-8", result.Encoding);
        Assert.Equal(EncodingConfidence.Tentative, result.Confidence);
        Assert.Equal("ä", result.Document.Body?.TextContent);
        Assert.Equal("UTF-8", result.Document.CharacterSet);
    }

    [Fact]
    public void Default_encoding_is_windows_1252()
    {
        byte[] bytes = [.. "<p>"u8, 0xE4, 0x80];

        var result = Parse(bytes);

        Assert.Equal("windows-1252", result.Encoding);
        Assert.Equal(EncodingConfidence.Tentative, result.Confidence);
        Assert.Equal("ä€", result.Document.Body?.TextContent);
    }

    [Fact]
    public void Missing_doctype_sets_quirks_mode()
    {
        Assert.Equal(DocumentMode.Quirks, Parse("<p>x").Document.Mode);
        Assert.Equal(DocumentMode.NoQuirks, Parse("<!DOCTYPE html><p>x").Document.Mode);
    }

    [Fact]
    public void Template_contents_are_in_the_template_content_fragment()
    {
        var head = Parse("<!DOCTYPE html><template><p>inside</p></template>").Document.Head;

        var template = Assert.IsType<TemplateElement>(head?.FirstElementChild);
        Assert.False(template.HasChildNodes);
        Assert.Equal("p", Assert.IsType<Element>(template.Content.FirstChild).LocalName);
    }

    [Fact]
    public void Svg_and_mathml_get_their_namespaces_and_adjusted_names()
    {
        var body = Parse("<!DOCTYPE html><svg viewbox=\"0 0 1 1\" xlink:href=\"#a\"><foreignobject/></svg><math><mi/></math>").Document.Body!;

        var svg = body.FirstElementChild!;
        Assert.Equal(Namespaces.Svg, svg.NamespaceUri);
        Assert.Equal("0 0 1 1", svg.GetAttribute("viewBox"));
        Assert.Equal("#a", svg.GetAttributeNS(Namespaces.XLink, "href"));
        Assert.Equal("foreignObject", svg.FirstElementChild?.LocalName);
        var math = svg.NextElementSibling!;
        Assert.Equal(Namespaces.MathML, math.NamespaceUri);
        Assert.Equal(Namespaces.MathML, math.FirstElementChild?.NamespaceUri);
    }

    [Fact]
    public void Malformed_markup_never_throws_and_recovers()
    {
        var document = Parse("<div><b><i>x</b>y</i><p>z<table><td>c</div></html></html>").Document;

        Assert.NotNull(document.Body);
        Assert.Contains("x", document.Body!.TextContent);
    }

    [Fact]
    public void Errors_are_collected_only_when_asked_for()
    {
        var parser = CreateParser();
        var bytes = Encoding.ASCII.GetBytes("<p></b>");

        var without = parser.ParseDocument(bytes, Options());
        var with = parser.ParseDocument(bytes, Options() with { CollectErrors = true });

        Assert.Empty(without.Errors);
        Assert.NotEmpty(with.Errors);
        Assert.All(with.Errors, error => Assert.False(string.IsNullOrEmpty(error.Code)));
    }

    [Fact]
    public void Fragment_is_parsed_in_the_context_element()
    {
        var document = Parse("<!DOCTYPE html><table></table>").Document;
        var context = document.CreateElement("tr");

        var nodes = CreateParser().ParseFragment("<td>a<td>b", context, Options());

        Assert.Equal(["td", "td"], nodes.Select(n => Assert.IsType<Element>(n).LocalName));
        Assert.All(nodes, n => Assert.Null(n.ParentNode));
        Assert.All(nodes, n => Assert.Same(document, n.NodeDocument));
    }
}

public sealed class AngleSharpHtmlParserContract : HtmlParserContract
{
    protected override IHtmlParser CreateParser() => new AngleSharpHtmlParser();
}
