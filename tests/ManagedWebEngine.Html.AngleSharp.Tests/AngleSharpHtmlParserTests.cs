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

    // The tree as text: names, attributes, text, shadow roots and template content, for comparing two parses (#1621).
    private static string Dump(Node node)
    {
        var builder = new StringBuilder();
        Dump(node, builder);
        return builder.ToString();
    }

    private static void Dump(Node node, StringBuilder builder)
    {
        for (var child = node.FirstChild; child is not null; child = child.NextSibling)
        {
            switch (child)
            {
                case Element element:
                    builder.Append('<').Append(element.NamespaceUri).Append(' ').Append(element.LocalName);
                    foreach (var attribute in element.Attributes)
                    {
                        builder.Append(' ').Append(attribute.NamespaceUri).Append(attribute.Prefix).Append(attribute.LocalName).Append("=\"").Append(attribute.Value).Append('"');
                    }

                    builder.Append('>');
                    if (element.ShadowRoot is { } shadow)
                    {
                        builder.Append("#shadow(");
                        Dump(shadow, builder);
                        builder.Append(')');
                    }

                    if (element is TemplateElement template)
                    {
                        builder.Append("#content(");
                        Dump(template.Content, builder);
                        builder.Append(')');
                    }

                    Dump(element, builder);
                    builder.Append("</>");
                    break;
                default:
                    builder.Append('[').Append(child.NodeName).Append(':').Append(child.TextContent).Append(']');
                    break;
            }
        }
    }

    [Fact]
    public void A_string_parses_to_the_same_tree_as_its_utf8_bytes()
    {
        Url.TryParse("about:blank", null, out var blank);
        var markup = "\uFEFF<!DOCTYPE html><title>Ä €</title><div id=a class=\"x y\"><template shadowrootmode=open shadowrootclonable><b>s</b></template>"
            + "<p>one<i>two</i></p><!-- c --><svg><circle r=1 xlink:href=\"#z\"/></svg><table><td>cell</table><noscript><b>n</b></noscript></div>";
        var parser = new AngleSharpHtmlParser();

        var fromString = parser.ParseDocument(markup, new HtmlParseOptions(blank!));
        var fromBytes = parser.ParseDocument(Encoding.UTF8.GetBytes(markup), new HtmlParseOptions(blank!) { TransportEncoding = "utf-8" });

        Assert.Equal(Dump(fromBytes.Document), Dump(fromString.Document));
        Assert.Equal("UTF-8", fromString.Document.CharacterSet);
        Assert.Equal(fromBytes.Document.Mode, fromString.Document.Mode);
        Assert.Equal("a", fromString.Document.GetElementById("a")?.Id);
        Assert.NotNull(First(fromString.Document.Body!, "div").ShadowRoot);
    }

    [Fact]
    public void A_string_keeps_a_lone_surrogate_as_innerHTML_does()
    {
        // The string is parsed as it is (#1621): a lone surrogate stays in the text, as in browsers and as innerHTML's
        // fragment parse always kept it; the UTF-8 round trip before made it U+FFFD.
        Url.TryParse("about:blank", null, out var blank);
        var parser = new AngleSharpHtmlParser();

        var document = parser.ParseDocument("<p>a\uD800b</p>", new HtmlParseOptions(blank!)).Document;
        var fragment = document.CreateDocumentFragment();
        parser.ParseFragment("<p>a\uD800b</p>", document.Body!, fragment, new HtmlParseOptions(blank!));

        Assert.Equal("a\uD800b", First(document.Body!, "p").TextContent);
        Assert.Equal("a\uD800b", fragment.TextContent);
    }

    [Fact]
    public void Scripts_already_started_marks_html_and_svg_scripts_as_they_are_created()
    {
        Url.TryParse("about:blank", null, out var blank);
        var parser = new AngleSharpHtmlParser();
        const string markup = "<script>a()</script><div><svg><script>b()</script></svg><template><script>c()</script></template></div>";
        // Only the light tree's scripts, as the walk over the children before #1621: not those in template content.

        var started = parser.ParseDocument(markup, new HtmlParseOptions(blank!) { ScriptsAlreadyStarted = true }).Document;
        var plain = parser.ParseDocument(markup, new HtmlParseOptions(blank!)).Document;

        Assert.Equal([true, true, false], Scripts(started).Select(script => script.ScriptStarted));
        Assert.All(Scripts(plain), script => Assert.False(script.ScriptStarted));
    }

    [Fact]
    public void A_fragment_is_built_straight_into_the_target_after_its_children()
    {
        Url.TryParse("about:blank", null, out var blank);
        var parser = new AngleSharpHtmlParser();
        var document = Parse("<body><table></table>");
        var table = First(document.Body!, "table");
        var target = document.CreateDocumentFragment();
        target.AppendChild(document.CreateComment("before"));

        parser.ParseFragment("<tr><td id=c>a<script>x()</script></td></tr>", table, target, new HtmlParseOptions(blank!) { ScriptsAlreadyStarted = true });

        Assert.Equal("#comment,tbody", Names(target));
        Assert.True(Scripts(target).Single().ScriptStarted);
        Assert.Equal(Dump(target).Replace("[#comment:before]", ""), string.Concat(parser.ParseFragment("<tr><td id=c>a<script>x()</script></td></tr>", table, new HtmlParseOptions(blank!)).Select(node =>
        {
            var holder = document.CreateDocumentFragment();
            holder.AppendChild(node);
            return Dump(holder);
        })));
    }

    [Fact]
    public void Parses_on_several_threads_at_once_give_the_same_trees()
    {
        // The parsers are reused per thread (#1621): parses on other threads do not disturb each other.
        Url.TryParse("about:blank", null, out var blank);
        var parser = new AngleSharpHtmlParser();
        var markups = Enumerable.Range(0, 8).Select(i => $"<ul>{string.Concat(Enumerable.Repeat($"<li id=i{i}><b>{i}</b><template shadowrootmode=open>{i}</template></li>", 50))}</ul>").ToArray();
        var expected = markups.Select(m => Dump(parser.ParseDocument(m, new HtmlParseOptions(blank!)).Document)).ToArray();

        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = markups.Select((markup, i) => new Thread(() =>
        {
            try
            {
                for (var round = 0; round < 20; round++)
                {
                    Assert.Equal(expected[i], Dump(parser.ParseDocument(markup, new HtmlParseOptions(blank!)).Document));
                }
            }
            catch (Exception e)
            {
                failures.Enqueue(e);
            }
        })).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        Assert.Empty(failures);
    }

    private static Element First(Node parent, string name) =>
        Children(parent).OfType<Element>().First(e => e.LocalName == name);

    private static List<Element> Scripts(Node root)
    {
        var scripts = new List<Element>();
        Collect(root);
        return scripts;

        void Collect(Node node)
        {
            for (var child = node.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element element)
                {
                    if (element.LocalName == "script")
                    {
                        scripts.Add(element);
                    }

                    if (element is TemplateElement template)
                    {
                        Collect(template.Content);
                    }
                }

                Collect(child);
            }
        }
    }
}
