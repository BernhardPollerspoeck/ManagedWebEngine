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
    public void Slotted_text_inside_a_shadow_trees_link_is_part_of_that_link_and_selects_in_flat_tree_order()
    {
        // <x-button>light text</x-button> with the shadow tree <b>before</b><a href><slot></slot></a>.
        var document = new Document(Base);
        var host = document.CreateElement("x-button");
        document.AppendChild(host);
        var light = document.CreateTextNode("light text");
        host.AppendChild(light);
        var root = host.AttachShadow(ShadowRootMode.Open);
        var before = document.CreateElement("b");
        before.AppendChild(document.CreateTextNode("before"));
        root.AppendChild(before);
        var link = document.CreateElement("a");
        link.SetAttribute("href", "next.html");
        root.AppendChild(link);
        link.AppendChild(document.CreateElement("slot"));

        Assert.Same(link, Page.LinkElement(light));
        Assert.Equal("https://example.test/docs/next.html", Page.ResolveLink(light, Base));
        // The slotted text is rendered after the shadow tree's "before", although it comes first in the DOM tree.
        Assert.True(ManagedWebEngine.Layout.TextRange.CompareTreeOrder(before.FirstChild!, light) < 0);
        Assert.True(ManagedWebEngine.Layout.TextRange.CompareTreeOrder(light, before.FirstChild!) > 0);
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
