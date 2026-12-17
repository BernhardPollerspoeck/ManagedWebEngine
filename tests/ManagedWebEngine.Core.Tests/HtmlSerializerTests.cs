using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class HtmlSerializerTests
{
    [Fact]
    public void A_document_serializes_to_its_doctype_and_root_element()
    {
        var document = NewDocument();
        document.AppendChild(document.CreateDocumentType("html", "", ""));
        var html = document.CreateElement("html");
        document.AppendChild(html);
        var body = document.CreateElement("body");
        html.AppendChild(body);
        var link = document.CreateElement("a");
        link.SetAttribute("href", "next.html?a=1&b=\"2\"");
        link.AppendChild(document.CreateTextNode("Next <page> & more"));
        body.AppendChild(link);
        body.AppendChild(document.CreateElement("br"));
        body.AppendChild(document.CreateComment(" note "));

        Assert.Equal(
            "<!DOCTYPE html><html><body><a href=\"next.html?a=1&amp;b=&quot;2&quot;\">Next &lt;page&gt; &amp; more</a><br><!-- note --></body></html>",
            HtmlSerializer.Serialize(document));
    }

    [Fact]
    public void Text_in_raw_text_elements_is_not_escaped()
    {
        var document = NewDocument();
        var style = document.CreateElement("style");
        style.AppendChild(document.CreateTextNode("a > b { content: \"&\"; }"));

        Assert.Equal("<style>a > b { content: \"&\"; }</style>", HtmlSerializer.Serialize(style));
    }

    [Fact]
    public void Text_in_noscript_is_escaped_because_scripting_is_off()
    {
        var document = NewDocument();
        var noscript = document.CreateElement("noscript");
        noscript.AppendChild(document.CreateTextNode("<b>a & b</b>"));

        Assert.Equal("<noscript>&lt;b&gt;a &amp; b&lt;/b&gt;</noscript>", HtmlSerializer.Serialize(noscript));
    }

    [Fact]
    public void Text_in_noscript_is_not_escaped_when_scripting_is_enabled()
    {
        var document = NewDocument();
        document.ScriptingEnabled = true;
        var noscript = document.CreateElement("noscript");
        noscript.AppendChild(document.CreateTextNode("<b>a & b</b>"));

        Assert.Equal("<noscript><b>a & b</b></noscript>", HtmlSerializer.Serialize(noscript));
    }

    private static Document NewDocument()
    {
        Url.TryParse("https://example.test/", null, out var url);
        return new Document(url!);
    }
}
