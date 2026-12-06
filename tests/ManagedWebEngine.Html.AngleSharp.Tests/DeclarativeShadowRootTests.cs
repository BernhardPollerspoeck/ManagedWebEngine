using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Html.AngleSharp.Tests;

public sealed class DeclarativeShadowRootTests
{
    private static Document Parse(string markup)
    {
        Url.TryParse("https://example.test/", null, out var url);
        return new AngleSharpHtmlParser().ParseDocument(Encoding.UTF8.GetBytes(markup), new HtmlParseOptions(url!) { TransportEncoding = "utf-8" }).Document;
    }

    private static List<Node> Kids(Node parent)
    {
        var children = new List<Node>();
        foreach (var child in parent.ChildNodes)
        {
            children.Add(child);
        }

        return children;
    }

    private static Element First(Node parent, string name) =>
        Kids(parent).OfType<Element>().First(e => e.LocalName == name);

    [Fact]
    public void Open_and_closed_templates_attach_shadow_roots_with_their_content()
    {
        var body = Parse("<body><div><template shadowrootmode=open><b>x</b><slot></slot></template><i>light</i></div>"
            + "<span><template shadowrootmode=CLOSED>closed</template></span>").Body!;
        var div = First(body, "div");
        var span = First(body, "span");

        Assert.Equal(ShadowRootMode.Open, div.ShadowRoot!.Mode);
        Assert.True(div.ShadowRoot.IsDeclarative);
        Assert.Equal(["b", "slot"], Kids(div.ShadowRoot).OfType<Element>().Select(e => e.LocalName));
        Assert.Equal(["i"], Kids(div).OfType<Element>().Select(e => e.LocalName));
        Assert.Equal(ShadowRootMode.Closed, span.ShadowRoot!.Mode);
        Assert.Equal("closed", span.ShadowRoot.TextContent);
        Assert.Empty(Kids(span));
    }

    [Fact]
    public void Invalid_mode_unhostable_parent_and_second_root_stay_templates()
    {
        var body = Parse("<body><div id=a><template shadowrootmode=bogus>t</template></div>"
            + "<div id=b><template shadowrootmode=open>1</template><template shadowrootmode=open>2</template></div>"
            + "<ul><template shadowrootmode=open>u</template></ul>"
            + "<template id=t><template shadowrootmode=open>inner</template></template>").Body!;
        var a = (Element)Kids(body)[0];
        var b = (Element)Kids(body)[1];
        var ul = (Element)Kids(body)[2];

        Assert.Null(a.ShadowRoot);
        Assert.Equal("t", ((TemplateElement)First(a, "template")).Content.TextContent);
        Assert.Equal("1", b.ShadowRoot!.TextContent);
        var second = (TemplateElement)First(b, "template");
        Assert.Equal("open", second.GetAttribute("shadowrootmode"));
        Assert.Equal("2", second.Content.TextContent);
        Assert.Null(ul.ShadowRoot);
        Assert.Equal("u", ((TemplateElement)First(ul, "template")).Content.TextContent);
        var outer = (TemplateElement)Kids(body)[3];
        Assert.Empty(Kids(outer));
        var nested = (TemplateElement)Kids(outer.Content).Single();
        Assert.Equal("open", nested.GetAttribute("shadowrootmode"));
        Assert.Equal("inner", nested.Content.TextContent);
    }

    [Fact]
    public void Nested_declarative_roots_and_hosts_before_their_templates_keep_their_own_flags()
    {
        var body = Parse("<body><x-outer><x-inner><template shadowrootmode=open shadowrootclonable>inner</template></x-inner>"
            + "<template shadowrootmode=closed shadowrootdelegatesfocus shadowrootserializable>"
            + "<p><template shadowrootmode=open>deep</template></p></template></x-outer>").Body!;
        var outer = First(body, "x-outer");
        var inner = First(outer, "x-inner");

        Assert.Equal(ShadowRootMode.Closed, outer.ShadowRoot!.Mode);
        Assert.True(outer.ShadowRoot.DelegatesFocus);
        Assert.True(outer.ShadowRoot.Serializable);
        Assert.False(outer.ShadowRoot.Clonable);
        Assert.Equal("inner", inner.ShadowRoot!.TextContent);
        Assert.True(inner.ShadowRoot.Clonable);
        Assert.False(inner.ShadowRoot.DelegatesFocus);
        Assert.False(inner.ShadowRoot.Serializable);
        var p = First(outer.ShadowRoot, "p");
        Assert.Equal("deep", p.ShadowRoot!.TextContent);
        Assert.Empty(Kids(p));
    }

    [Fact]
    public void Fragment_parsing_attaches_only_when_declarative_roots_are_allowed()
    {
        var document = Parse("<body>");
        Url.TryParse("https://example.test/", null, out var url);
        const string markup = "<div><template shadowrootmode=open shadowrootserializable>s</template></div>";

        var plain = new AngleSharpHtmlParser().ParseFragment(markup, document.Body!, new HtmlParseOptions(url!));
        var allowed = new AngleSharpHtmlParser().ParseFragment(markup, document.Body!, new HtmlParseOptions(url!) { AllowDeclarativeShadowRoots = true });

        var plainDiv = (Element)plain.Single();
        Assert.Null(plainDiv.ShadowRoot);
        Assert.Equal("template", ((Element)plainDiv.FirstChild!).LocalName);
        var allowedDiv = (Element)allowed.Single();
        Assert.Equal("s", allowedDiv.ShadowRoot!.TextContent);
        Assert.True(allowedDiv.ShadowRoot.Serializable);
        Assert.True(allowedDiv.ShadowRoot.IsDeclarative);
        Assert.Empty(Kids(allowedDiv));
    }
}
