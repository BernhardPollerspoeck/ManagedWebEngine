using System.Text;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Html;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The contract of the script host additions for innerHTML and element.style (IScriptHost.ParseFragment, SerializeNode,
/// ParseStyleDeclarations) on Core's script runner, with the real HTML and CSS parsers.
/// </summary>
public sealed class ScriptHostTests
{
    [Fact]
    public void ParseFragment_parses_in_the_context_element_into_a_detached_fragment_of_the_document()
    {
        var (host, document) = Create();
        var table = document.CreateElement("table");

        var fragment = host.ParseFragment("<tr><td>a</td></tr>", table);

        Assert.Null(fragment.ParentNode);
        Assert.Same(document, fragment.NodeDocument);
        var body = Assert.IsType<Element>(fragment.FirstChild);
        Assert.Equal("tbody", body.LocalName);
        Assert.Same(document, body.NodeDocument);
        Assert.Same(body, fragment.LastChild);

        // In a div the table parts are dropped, their text stays: the context decides.
        var inDiv = host.ParseFragment("<tr><td>a</td></tr>", document.CreateElement("div"));
        Assert.IsType<Dom.Text>(inDiv.FirstChild);
        Assert.Same(inDiv.FirstChild, inDiv.LastChild);
    }

    [Fact]
    public void ParseFragment_never_throws_on_markup()
    {
        var (host, document) = Create();

        var fragment = host.ParseFragment("<p <b>unclosed &bogus; </div></span>", document.Body!);

        Assert.NotNull(fragment.FirstChild);
    }

    [Fact]
    public void SerializeNode_gives_the_children_or_the_node_itself()
    {
        var (host, document) = Create();
        var main = document.GetElementById("main")!;

        Assert.Equal("<b>x</b> &amp; y", host.SerializeNode(main, includeNode: false));
        Assert.Equal("<div id=\"main\"><b>x</b> &amp; y</div>", host.SerializeNode(main, includeNode: true));

        var template = (TemplateElement)document.CreateElement("template");
        template.Content.AppendChild(document.CreateElement("li"));
        Assert.Equal("<li></li>", host.SerializeNode(template, includeNode: false));
    }

    [Fact]
    public void ParseFragment_attaches_declarative_shadow_roots_only_when_allowed_as_for_setHTMLUnsafe_but_not_innerHTML()
    {
        var (host, document) = Create();
        const string markup = "<x-card><template shadowrootmode=open shadowrootclonable><slot></slot></template>light</x-card>";

        var inner = host.ParseFragment(markup, document.Body!);
        var unsafeFragment = host.ParseFragment(markup, document.Body!, allowDeclarativeShadowRoots: true);

        var plain = Assert.IsType<Element>(inner.FirstChild);
        Assert.Null(plain.ShadowRoot);
        Assert.Equal("template", Assert.IsType<TemplateElement>(plain.FirstChild).LocalName);
        var card = Assert.IsType<Element>(unsafeFragment.FirstChild);
        Assert.True(card.ShadowRoot!.IsDeclarative);
        Assert.True(card.ShadowRoot.Clonable);
        Assert.Equal("slot", Assert.IsType<SlotElement>(card.ShadowRoot.FirstChild).LocalName);
        Assert.Equal("light", card.TextContent);
    }

    [Fact]
    public void ParseHtmlUnsafe_parses_a_new_document_with_declarative_shadow_roots()
    {
        var (host, document) = Create();

        var parsed = host.ParseHtmlUnsafe("<div id=a><template shadowrootmode=closed>shadow</template></div>");

        Assert.NotSame(document, parsed);
        Assert.Equal("about:blank", parsed.Url.ToString());
        var div = parsed.GetElementById("a")!;
        Assert.Equal(ShadowRootMode.Closed, div.ShadowRoot!.Mode);
        Assert.Equal("shadow", div.ShadowRoot.TextContent);
    }

    [Fact]
    public void GetHtml_serializes_serializable_and_named_shadow_roots_as_declarative_templates()
    {
        var (host, document) = Create();
        var main = document.GetElementById("main")!;
        var serializable = main.AttachShadow(ShadowRootMode.Open, delegatesFocus: true, serializable: true, clonable: true);
        serializable.AppendChild(document.CreateElement("slot"));
        var other = document.CreateElement("span");
        main.AppendChild(other);
        var named = other.AttachShadow(ShadowRootMode.Closed);
        named.AppendChild(document.CreateTextNode("n"));

        Assert.Equal("<b>x</b> &amp; y<span></span>", host.GetHtml(main, false, []));
        Assert.Equal("<div id=\"main\"><template shadowrootmode=\"open\" shadowrootdelegatesfocus=\"\" shadowrootserializable=\"\""
            + " shadowrootclonable=\"\"><slot></slot></template><b>x</b> &amp; y<span></span></div>",
            host.GetHtml(main.ParentNode!, serializableShadowRoots: true, []));
        Assert.Equal("<b>x</b> &amp; y<span><template shadowrootmode=\"closed\">n</template></span>", host.GetHtml(main, false, [named]));
        // The node's own shadow root comes first, when serializable or named.
        Assert.Equal("<template shadowrootmode=\"open\" shadowrootdelegatesfocus=\"\" shadowrootserializable=\"\" shadowrootclonable=\"\">"
            + "<slot></slot></template><b>x</b> &amp; y<span></span>", host.GetHtml(main, serializableShadowRoots: true, []));
        Assert.Equal("<template shadowrootmode=\"closed\">n</template>", host.GetHtml(other, false, [named]));
        Assert.Equal(string.Empty, host.GetHtml(other, serializableShadowRoots: true, []));
        Assert.Equal("<slot></slot>", host.GetHtml(serializable, true, []));
        // innerHTML never serializes shadow roots.
        Assert.Equal("<b>x</b> &amp; y<span></span>", host.SerializeNode(main, includeNode: false));
    }

    [Fact]
    public void ParseStyleDeclarations_keeps_the_valid_declarations_in_order_and_the_last_of_a_name()
    {
        var (host, _) = Create();

        var declarations = host.ParseStyleDeclarations(
            "COLOR: red; bogus: 1; width: nonsense; background: url('a;b.png') /* ; */ no-repeat; --Brand: #00f;"
            + " margin: 0 !important; color: blue; ;");

        Assert.Equal(
        [
            new StyleDeclaration("background", "url('a;b.png')  no-repeat", false),
            new StyleDeclaration("--Brand", "#00f", false),
            new StyleDeclaration("margin", "0", true),
            new StyleDeclaration("color", "blue", false),
        ], declarations);
        Assert.Empty(host.ParseStyleDeclarations(string.Empty));
        Assert.Empty(host.ParseStyleDeclarations("color"));
    }

    private static (IScriptHost Host, Document Document) Create()
    {
        var url = Url.TryParse("https://host.test/page.html", null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var document = new AngleSharpHtmlParser().ParseDocument(
            Encoding.UTF8.GetBytes("<!DOCTYPE html><body><div id=\"main\"><b>x</b> &amp; y</div></body>"), new HtmlParseOptions(url)).Document;
        var cssParser = new AngleSharpCssParser();
        var runner = new ScriptRunner(new JintScriptEngine(), document, new AngleSharpHtmlParser(), cssParser,
            new AngleSharpStyleEngine(cssParser), ScriptLimits.Default, (_, _, _, _) => { }, (_, _) => null, (_, _) => null,
            (_, _) => Task.FromException<ScriptResponse>(new InvalidOperationException("No network in this test.")),
            _ => Task.FromResult<ScriptSource?>(null));
        return (runner, document);
    }
}
