using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class LinkAndScrollTests
{
    private static readonly Url Base = Fakes.Url("https://example.test/docs/index.html");

    [Theory]
    [InlineData("other.html", "https://example.test/docs/other.html")]
    [InlineData("/top.html", "https://example.test/top.html")]
    [InlineData("../up.html?q=1#part", "https://example.test/up.html?q=1#part")]
    [InlineData("  spaced.html  ", "https://example.test/docs/spaced.html")]
    [InlineData("http://info.cern.ch/", "http://info.cern.ch/")]
    public void Link_href_is_resolved_against_the_base_url(string href, string expected)
    {
        var (_, text) = LinkWithText(href);

        Assert.Equal(expected, Page.ResolveLink(text, Base));
    }

    [Fact]
    public void Text_outside_a_link_is_no_link()
    {
        var document = new Document(Base);
        var p = document.CreateElement("p");
        document.AppendChild(p);
        var text = document.CreateTextNode("plain");
        p.AppendChild(text);

        Assert.Null(Page.ResolveLink(text, Base));
        Assert.Null(Page.ResolveLink(null, Base));
    }

    [Fact]
    public void Anchor_without_href_is_no_link()
    {
        var document = new Document(Base);
        var a = document.CreateElement("a");
        document.AppendChild(a);

        Assert.Null(Page.ResolveLink(a, Base));
    }

    [Fact]
    public void Scroll_position_stays_inside_the_document()
    {
        var document = new Size(800, 3000);
        var viewport = new Size(800, 600);

        Assert.Equal(new Point(0, 0), RenderingPipeline.ClampScroll(new Point(-10, -50), document, viewport));
        Assert.Equal(new Point(0, 2400), RenderingPipeline.ClampScroll(new Point(100, 9999), document, viewport));
        Assert.Equal(new Point(0, 1200), RenderingPipeline.ClampScroll(new Point(0, 1200), document, viewport));
        Assert.Equal(new Point(0, 0), RenderingPipeline.ClampScroll(new Point(0, 300), new Size(800, 400), viewport));
    }

    private static (Element Link, Dom.Text Text) LinkWithText(string href)
    {
        var document = new Document(Base);
        var body = document.CreateElement("body");
        document.AppendChild(body);
        var a = document.CreateElement("a");
        a.SetAttribute("href", href);
        body.AppendChild(a);
        var span = document.CreateElement("span");
        a.AppendChild(span);
        var text = document.CreateTextNode("link");
        span.AppendChild(text);
        return (a, text);
    }
}
